using GymLocker.Core.Browser;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.Core.Downloads;

public sealed partial class Scheduler
{
    private async Task<Engine> StartEngineAsync()
    {
        var browser = BrowserExecutable
            ?? throw new InvalidOperationException("CamouBrowser isn't set up yet.");
        Directory.CreateDirectory(AppInfo.LogDir);
        var aria2 = new Aria2(
            _settings.ConnectionsPerFile,
            _settings.ConcurrentFiles,
            Path.Combine(AppInfo.LogDir, "aria2.log")
        );
        // Not capped by the job count: more files may be queued, and a browser only launches once it gets work.
        var (workers, note) = SysInfo.SafeResolverWorkers(
            _settings.ResolverWorkers,
            SysInfo.AvailableRamMb()
        );
        if (note is not null)
        {
            Log.Warn($"Resolver pool reduced: {note}");
            Notice?.Invoke(new Notice(NoticeKind.Info, note));
        }
        try
        {
            await aria2.StartAsync(_life.Token);
            if (_settings.SpeedLimitMbps > 0)
                await aria2.SetSpeedLimitAsync(_settings.SpeedLimitMbps);
        }
        catch
        {
            await aria2.DisposeAsync();
            throw;
        }
        _paused = false;
        _lastSwapAt = double.NegativeInfinity;
        Log.Info($"Engine up: aria2 + {workers} resolver(s)");
        return new(
            aria2,
            [.. Enumerable.Range(0, workers).Select(_ => new Resolver(browser))],
            _settings.ConcurrentFiles + workers
        );
    }

    private async Task StopEngineAsync()
    {
        if (_engine is not { } e)
            return;
        _engine = null;
        _paused = false;
        // Resolvers stop first so nothing new reaches aria2; its graceful shutdown writes the .aria2 resume files.
        await e.Stop.CancelAsync();
        await Task.WhenAll([
            Task.WhenAll(e.Resolves).ContinueWith(_ => { }, TaskScheduler.Default),
            .. e.Resolvers.Select(r => r.DisposeAsync().AsTask()),
            e.Aria2.DisposeAsync().AsTask(),
        ]);
        e.Dispose();
        Log.Info("Engine stopped");
    }

    /// <summary>
    /// Re-resolves first (they already hold a slot), then fresh files while a slot is free, which
    /// paces resolving to just ahead of the downloads.
    /// </summary>
    private void Dispatch()
    {
        if (_engine is not { } e)
            return;
        e.Resolves.RemoveAll(t => t.IsCompleted);
        var free = e.Slots - Jobs.Count(j => j.State is Resolving or InAria2);
        var waiting = Jobs.Where(j => j.State is Resolving { Busy: false })
            .Concat(Jobs.Where(j => j.State is Queued).Take(Math.Max(0, free)))
            .ToList();
        foreach (var job in waiting)
        {
            if (!e.Idle.TryPop(out var resolver))
                return;
            job.State = job.State is Resolving r
                ? r with
                {
                    Busy = true,
                }
                : new Resolving("Resolving…", Again: false, Busy: true);
            e.Resolves.Add(Task.Run(() => ResolveAsync(e, resolver, job.Url, job)));
        }
    }

    private async Task ResolveAsync(Engine e, Resolver resolver, string url, Job job)
    {
        ResolveOutcome outcome;
        try
        {
            outcome = await resolver.ResolveAsync(url, e.Stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Post(() => OnResolvedAsync(e, resolver, job, outcome));
    }

    private async Task OnResolvedAsync(Engine e, Resolver resolver, Job job, ResolveOutcome outcome)
    {
        if (_engine != e)
            return;
        e.Idle.Push(resolver);
        if (job.State is not Resolving { Busy: true } r)
            return; // stopped or removed meanwhile
        switch (outcome)
        {
            case Failed failed:
                Fail(job, failed);
                break;
            case Resolved ok:
                if (!r.Again)
                    job.FileName = ok.FileName;
                try
                {
                    var gid = await e.Aria2.AddAsync(
                        ok.SignedUrl,
                        job.Game.Batch.Folder,
                        job.FileName,
                        paused: _paused
                    );
                    job.State = _paused
                        ? new Paused(gid)
                        : new Downloading(gid, r.Again ? "Resuming…" : "Starting…");
                }
                catch (Exception ex) when (Aria2.IsRpcFailure(ex))
                {
                    Fail(job, new($"aria2 add failed: {ex.Message}"));
                }
                break;
        }
    }

    private static void Fail(Job job, Failed failed)
    {
        job.State = failed;
        job.Speed = 0;
        Log.Warn($"{job.FileName}: {failed.Error}");
    }

    // Keeps the partial file and its .aria2 so a fresh link resumes it.
    private static async Task DropAsync(Engine e, Job job, string gid)
    {
        e.Stall.Forget(gid);
        job.Speed = 0;
        await e.Aria2.RemoveAsync(gid);
    }

    private static async Task SwapAsync(Engine e, Job job, string gid, string note)
    {
        await DropAsync(e, job, gid);
        job.State = new Resolving(note, Again: true, Busy: false);
    }
}
