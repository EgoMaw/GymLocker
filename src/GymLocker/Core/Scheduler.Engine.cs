namespace GymLocker.Core;

// Engine lifetime (aria2 + Camoufox pool), resolver workers, and handing resolved links to aria2.
public sealed partial class Scheduler
{
    private async Task<Engine> StartEngineAsync(int jobCount)
    {
        var browser = BrowserExecutable
            ?? throw new InvalidOperationException("The hidden browser isn't set up yet.");
        string? logPath = null;
        try
        {
            Directory.CreateDirectory(AppInfo.LogDir);
            logPath = Path.Combine(AppInfo.LogDir, "aria2.log");
        }
        catch (IOException) { }
        var aria2 = new Aria2(_settings.ConnectionsPerFile, _settings.ConcurrentFiles, logPath);

        var (workers, note) = SysInfo.SafeResolverWorkers(
            _settings.ResolverWorkers,
            jobCount,
            SysInfo.AvailableRamMb()
        );
        if (note is not null)
        {
            Log.Warn($"Resolver pool reduced: {note}");
            Notice?.Invoke(NoticeKind.Info, note);
        }
        // aria2 and the browsers each clean up after themselves; the engine only needs both,
        // so if either fails to start, stop the other.
        ResolverPool pool;
        try
        {
            await aria2.StartAsync(_life.Token);
            pool = await ResolverPool.StartAsync(browser, workers);
        }
        catch
        {
            await aria2.DisposeAsync();
            throw;
        }
        // A little prefetch past the download slots, but few enough that signed links don't expire unused.
        var engine = new Engine(aria2, pool, _settings.ConcurrentFiles + workers);
        foreach (var r in pool.Resolvers)
            engine.Workers.Add(Task.Run(() => WorkerAsync(engine, r)));
        _paused = false;
        _lastSwapAt = double.NegativeInfinity;
        Log.Info($"Engine up: aria2 + {workers} resolver(s)");
        return _engine = engine;
    }

    private async Task StopEngineAsync()
    {
        await _engineLock.WaitAsync();
        try
        {
            if (_engine is not { } e)
                return;
            await _gate.WaitAsync();
            try
            {
                if (_jobs.Any(j => !j.Terminal))
                    return; // a batch arrived meanwhile
                _engine = null;
            }
            finally
            {
                _gate.Release();
            }
            // Stop the resolvers first so nothing new reaches aria2; their browsers close at once
            // (Resolver ties its page calls to this token). Then close everything side by side:
            // aria2's graceful shutdown stops the downloads and writes the .aria2 resume files.
            await e.Stop.CancelAsync();
            await Task.WhenAll(
                Task.WhenAll(e.Workers).ContinueWith(_ => { }),
                e.Pool.DisposeAsync().AsTask(),
                e.Aria2.DisposeAsync().AsTask()
            );
            e.Dispose();
            _paused = false;
            Log.Info("Engine stopped");
        }
        finally
        {
            _engineLock.Release();
        }
    }

    /// <summary>
    /// One browser. Re-resolves (which already hold a permit) go first; a fresh file only starts
    /// once a permit is free, which paces resolving to just ahead of the downloads.
    /// </summary>
    private async Task WorkerAsync(Engine e, Resolver resolver)
    {
        var ct = e.Stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (e.Reresolve.Reader.TryRead(out var again))
                {
                    await HandleAsync(e, resolver, again, true);
                    continue;
                }
                if (!await e.Permits.WaitAsync(300, ct))
                    continue;
                if (!e.Fresh.Reader.TryRead(out var job))
                {
                    e.Permits.Release();
                    await Task.Delay(300, ct);
                    continue;
                }
                await _gate.WaitAsync(ct);
                try
                {
                    if (job.State != JobState.Queued)
                    {
                        e.Permits.Release();
                        continue;
                    }
                    job.PermitHeld = true;
                }
                finally
                {
                    _gate.Release();
                }
                await HandleAsync(e, resolver, job, false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task HandleAsync(Engine e, Resolver resolver, Job job, bool again)
    {
        await _gate.WaitAsync(e.Stop.Token);
        try
        {
            if (job.Terminal)
                return;
            job.State = JobState.Resolving;
            if (!again)
                job.Status = "Resolving…";
        }
        finally
        {
            _gate.Release();
        }
        await PublishAsync();

        (string SignedUrl, string FileName)? resolved = null;
        var error = "";
        try
        {
            resolved = await resolver.ResolveAsync(job.Url, e.Stop.Token);
        }
        catch (ResolveException ex)
        {
            error = ex.Message;
        }

        await _gate.WaitAsync(e.Stop.Token);
        try
        {
            if (job.State == JobState.Cancelled)
            {
                ReleasePermit(job);
                return;
            }
            if (resolved is not { } r)
            {
                Fail(job, error);
                return;
            }
            // A re-resolve keeps the old name so aria2 finds its .aria2 control file and resumes.
            if (!again)
                job.FileName = r.FileName;
            try
            {
                job.Gid = await e.Aria2.AddAsync(r.SignedUrl, job.Batch.Folder, job.FileName);
                job.State = JobState.Downloading;
                job.Status = again ? "Resuming…" : "Starting…";
            }
            catch (Exception ex) when (Aria2.IsRpcFailure(ex))
            {
                Fail(job, $"aria2 add failed: {ex.Message}");
            }
        }
        finally
        {
            _gate.Release();
        }
        await PublishAsync();
    }

    private void Fail(Job job, string error)
    {
        job.State = JobState.Error;
        job.Status = "Error";
        job.Error = error;
        Log.Warn($"{job.FileName}: {error}");
        ReleasePermit(job);
    }

    private void ReleasePermit(Job job)
    {
        if (!job.PermitHeld)
            return;
        job.PermitHeld = false;
        _engine?.Permits.Release();
    }
}
