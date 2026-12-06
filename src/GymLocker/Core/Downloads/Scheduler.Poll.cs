using GymLocker.Core.Unpack;

namespace GymLocker.Core.Downloads;

// The 500 ms loop: poll aria2, retry failures, swap stalled files, settle and extract finished games, publish.
public sealed partial class Scheduler
{
    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(_life.Token))
            {
                bool idle;
                Engine? engine = null;
                List<Detached> detached = [];
                await _gate.WaitAsync(_life.Token);
                try
                {
                    engine = _engine;
                    if (engine is not null)
                        await PollAsync(engine, detached);
                    SettleBatches();
                    if (Signature() is var sig && sig != _savedSignature)
                    {
                        _savedSignature = sig;
                        Save();
                    }
                    idle = _engine is not null && _jobs.All(j => j.Terminal);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Error("Poll failed", ex);
                    idle = false;
                }
                finally
                {
                    _gate.Release();
                }
                if (engine is not null)
                    await ReleaseAria2Async(engine, detached);
                if (idle)
                    await StopEngineAsync();
                await PublishAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task PollAsync(Engine e, List<Detached> detached)
    {
        var polled = _jobs
            .Where(j => j is { Gid: not null, State: JobState.Downloading or JobState.Paused })
            .ToList();
        Aria2Status?[] statuses;
        try
        {
            statuses = await e.Aria2.StatusManyAsync(polled.Select(j => j.Gid!).ToList());
        }
        catch (Exception ex) when (Aria2.IsRpcFailure(ex))
        {
            return;
        }

        var active = new List<string>();
        var byGid = new Dictionary<string, Job>(polled.Count);
        for (var i = 0; i < polled.Count; i++)
        {
            if (statuses[i] is not { } st)
                continue;
            var job = polled[i];
            var gid = job.Gid!;
            byGid[gid] = job;
            job.Total = st.Total;
            job.Completed = st.Completed;
            job.Speed = st.Speed;
            switch (st.Status)
            {
                case "active":
                    job.State = JobState.Downloading;
                    job.Status =
                        job.Total > 0 ? $"{100.0 * job.Completed / job.Total:0.0}%" : "Starting…";
                    e.Stall.Record(gid, job.Completed, Now);
                    active.Add(gid);
                    break;
                case "paused":
                    job.State = JobState.Paused;
                    job.Status = "Paused";
                    break;
                case "waiting":
                    job.State = JobState.Downloading;
                    job.Status = "Waiting";
                    break;
                case "complete":
                    job.State = JobState.Done;
                    job.Status = "Done";
                    job.Completed = job.Total;
                    Detach(e, job, detached, purge: true);
                    ReleasePermit(job);
                    break;
                case "error":
                    // Signed links go stale and CDN edges drop: a fresh link resumes from the partial file.
                    if (job.Retries < MaxDownloadRetries)
                    {
                        job.Retries++;
                        Log.Warn(
                            $"Download failed ({st.Error ?? "unknown"}), retry {job.Retries}/{MaxDownloadRetries}: {job.FileName}"
                        );
                        SwapLink(
                            e,
                            job,
                            $"Retrying ({job.Retries}/{MaxDownloadRetries})…",
                            detached
                        );
                    }
                    else
                    {
                        Detach(e, job, detached);
                        Fail(job, st.Error ?? "aria2 reported an error");
                    }
                    break;
            }
        }

        var speed = _jobs.Sum(j => j.Speed);
        if (speed > _settings.PeakSpeedBps)
            _settings.PeakSpeedBps = speed;

        // Swap the slowest badly-underperforming file for a fresh link, at most one every 15 s.
        if (_settings.AutoReresolve && active.Count > 0 && Now - _lastSwapAt > 15)
        {
            var swaps = active.ToDictionary(g => g, g => byGid[g].Swaps);
            if (
                e.Stall.Stalled(active, swaps, _settings.StallThresholdMbps * 1_048_576)
                    is var (gid, bps)
                && byGid.GetValueOrDefault(gid) is { } slow
            )
            {
                _lastSwapAt = Now;
                slow.Swaps++;
                SwapLink(e, slow, $"Slow ({Format.Speed(bps)}), swapping server…", detached);
            }
        }
    }

    /// <summary>
    /// An aria2 download a job has let go of. aria2 is told after the gate is released.
    /// </summary>
    private readonly record struct Detached(string Gid, bool Purge, Job? Requeue);

    private static void Detach(
        Engine e,
        Job job,
        List<Detached> detached,
        bool purge = false,
        bool requeue = false
    )
    {
        var gid = job.Gid!;
        e.Stall.Forget(gid);
        job.Gid = null;
        job.Speed = 0;
        detached.Add(new(gid, purge, requeue ? job : null));
    }

    /// <summary>
    /// Drops the job's download and sends it back to a resolver for a fresh link. It is queued only
    /// once aria2 has removed the old download, so aria2 never holds two for the same file.
    /// </summary>
    private static void SwapLink(Engine e, Job job, string status, List<Detached> detached)
    {
        job.State = JobState.Resolving;
        job.Status = status;
        Detach(e, job, detached, requeue: true);
    }

    /// <summary>
    /// Runs the aria2 calls <see cref="Detach"/> collected. Outside the gate, so UI commands
    /// don't wait on aria2.
    /// </summary>
    private static async Task ReleaseAria2Async(Engine e, List<Detached> detached)
    {
        foreach (var (gid, purge, requeue) in detached)
        {
            try
            {
                await (purge ? e.Aria2.PurgeAsync(gid) : e.Aria2.RemoveAsync(gid));
            }
            catch (Exception ex) when (Aria2.IsRpcFailure(ex))
            {
                Log.Warn($"aria2 cleanup of {gid} failed: {ex.Message}");
            }
            if (requeue is not null)
                e.Reresolve.Writer.TryWrite(requeue);
        }
    }

    /// <summary>
    /// Hands each fully finished batch to the extractor once.
    /// </summary>
    private void SettleBatches()
    {
        foreach (var batch in _jobs.Select(j => j.Batch).Distinct().Where(b => !b.Settled).ToList())
        {
            var jobs = _jobs.Where(j => j.Batch == batch).ToList();
            if (!jobs.All(j => j.Terminal))
                continue;
            batch.Settled = true;
            var done = jobs.Count(j => j.State == JobState.Done);
            var failed = jobs.Count(j => j.State == JobState.Error);
            if (done == 0 || jobs.Any(j => j.State == JobState.Cancelled))
                continue;
            Log.Info($"Batch {batch.Name} finished: {done} ok, {failed} failed");
            var extract = batch.AutoExtract && Extractor.FindTool() is not null;
            Notice?.Invoke(
                failed == 0 ? NoticeKind.Success : NoticeKind.Info,
                failed == 0
                    ? $"{batch.Name}: all {done} files downloaded{(extract ? ". Extracting now…" : ".")}"
                    : $"{batch.Name}: {done} downloaded, {failed} failed. Retry the failed ones."
            );
            if (extract)
                _extracting = _extracting
                    .ContinueWith(_ => ExtractAsync(batch, failed == 0))
                    .Unwrap();
            else if (failed == 0)
                StartHook(batch, "off");
        }
    }

    private async Task ExtractAsync(Batch batch, bool allDownloaded)
    {
        var tool = Extractor.FindTool();
        if (tool is null)
            return;
        var sets = Extractor.FirstVolumes(batch.Folder);
        int ok = 0,
            fail = 0;
        for (var i = 0; i < sets.Count && !batch.Removed; i++)
        {
            var name = Path.GetFileName(sets[i]);
            var prefix = $"Extracting [{i + 1}/{sets.Count}] {name}";
            batch.ExtractStatus = prefix;
            await PublishAsync();
            try
            {
                await Extractor.ExtractAsync(
                    tool,
                    sets[i],
                    batch.Folder,
                    pct =>
                    {
                        batch.ExtractStatus = $"{prefix} · {pct}%";
                    },
                    _life.Token
                );
                ok++;
                if (batch.DeleteAfter)
                    Extractor.DeleteSet(sets[i]);
            }
            catch (IOException ex)
            {
                fail++;
                Log.Error($"Extract failed for {name}", ex);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        Log.Info($"Extraction of {batch.Name}: {ok} ok, {fail} failed");
        batch.ExtractStatus =
            fail == 0 ? "Extracted, ready to install" : $"Extracted {ok} set(s), {fail} failed";
        Notice?.Invoke(
            fail == 0 ? NoticeKind.Success : NoticeKind.Error,
            fail == 0
                ? $"{batch.Name}: extracted and ready to install."
                : $"{batch.Name}: {fail} archive set(s) failed to extract. You can extract the .rar files by hand."
        );
        await PublishAsync();
        if (allDownloaded && !batch.Removed)
            StartHook(batch, fail == 0 ? "ok" : "failed");
    }

    private void StartHook(Batch batch, string unzip)
    {
        if (batch.Hook is { } path)
            Hook.Start(batch, path, unzip, (kind, text) => Notice?.Invoke(kind, text));
    }
}
