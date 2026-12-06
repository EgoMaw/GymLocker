using GymLocker.Core.Site;

namespace GymLocker.Core.Downloads;

public sealed partial class Scheduler
{
    public sealed record AddResult(int Queued, int Requeued, int Skipped);

    /// <summary>
    /// Queues a game's links. A folder already in the list reuses that game; a link already in
    /// the list is skipped, or re-queued if it failed or was stopped, so nothing downloads twice.
    /// Starts the engine when there is work; throws if aria2 can't start.
    /// </summary>
    public async Task<AddResult> AddBatchAsync(IReadOnlyList<string> urls, Batch batch)
    {
        AddResult result;
        await _engineLock.WaitAsync();
        try
        {
            List<Job> fresh,
                again;
            await _gate.WaitAsync();
            try
            {
                batch = _jobs
                    .Select(j => j.Batch)
                    .FirstOrDefault(b => SameFolder(b.Folder, batch.Folder))
                    ?? batch;
                var known = _jobs.ToDictionary(j => Links.FileId(j.Url));
                fresh = [];
                again = [];
                var skipped = 0;
                foreach (var (u, i) in urls.Select((u, i) => (u, i)))
                {
                    var id = Links.FileId(u);
                    if (!known.TryGetValue(id, out var existing))
                    {
                        var job = new Job(++_nextId, u, batch, Links.GuessName(u, i));
                        known[id] = job;
                        fresh.Add(job);
                    }
                    else if (existing.State is JobState.Error or JobState.Cancelled)
                        again.Add(existing);
                    else
                        skipped++;
                }
                result = new(fresh.Count, again.Count, skipped);
            }
            finally
            {
                _gate.Release();
            }

            if (fresh.Count + again.Count > 0)
            {
                var engine = _engine ?? await StartEngineAsync();
                await _gate.WaitAsync();
                try
                {
                    _jobs.AddRange(fresh);
                    foreach (var j in fresh)
                    {
                        _byId[j.Id] = j;
                        engine.Fresh.Writer.TryWrite(j);
                    }
                    // New files in a finished game: extract and the hook must run again.
                    if (fresh.Count > 0)
                    {
                        batch.Settled = false;
                        batch.ExtractStatus = null;
                    }
                    foreach (var j in again)
                        Requeue(engine, j);
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
        finally
        {
            _engineLock.Release();
        }
        Log.Info(
            $"Add into {batch.Folder}: {result.Queued} new, {result.Requeued} re-queued, {result.Skipped} already listed"
        );
        await PublishAsync();
        return result;
    }

    private static bool SameFolder(string a, string b) =>
        Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar)
        == Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar);

    private static void Requeue(Engine engine, Job job)
    {
        job.State = JobState.Queued;
        job.Status = "Queued";
        job.Error = null;
        job.Retries = 0;
        job.Batch.Settled = false;
        job.Batch.ExtractStatus = null;
        engine.Fresh.Writer.TryWrite(job);
    }

    public Task PauseAllAsync() =>
        WithEngine(async e =>
        {
            await e.Aria2.PauseAllAsync();
            _paused = true;
        });

    public Task ResumeAllAsync() =>
        WithEngine(async e =>
        {
            await e.Aria2.UnpauseAllAsync();
            _paused = false;
        });

    public Task PauseAsync(int id) =>
        WithEngine(async e =>
        {
            if (Find(id) is { Gid: { } gid, State: JobState.Downloading })
                await e.Aria2.PauseAsync(gid);
        });

    public Task ResumeAsync(int id) =>
        WithEngine(async e =>
        {
            if (Find(id) is { Gid: { } gid, State: JobState.Paused })
                await e.Aria2.UnpauseAsync(gid);
        });

    /// <summary>
    /// Gives a failed or cancelled file another go from the start of the queue.
    /// </summary>
    public async Task RetryAsync(int id)
    {
        await _engineLock.WaitAsync();
        try
        {
            var engine = _engine ?? await StartEngineAsync();
            await _gate.WaitAsync();
            try
            {
                if (Find(id) is not { State: JobState.Error or JobState.Cancelled } job)
                    return;
                Requeue(engine, job);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            _engineLock.Release();
        }
        await PublishAsync();
    }

    /// <summary>
    /// Stops every unfinished file. Partial files stay, so the same links resume later.
    /// </summary>
    public async Task CancelAllAsync()
    {
        await WithEngine(async e =>
        {
            foreach (var job in _jobs.Where(j => !j.Terminal))
            {
                if (job.Gid is { } gid)
                    await e.Aria2.RemoveAsync(gid);
                job.Gid = null;
                job.State = JobState.Cancelled;
                job.Status = "Cancelled";
                ReleasePermit(job);
            }
            while (e.Fresh.Reader.TryRead(out _)) { }
            while (e.Reresolve.Reader.TryRead(out _)) { }
        });
        await PublishAsync();
    }

    /// <summary>
    /// Removes finished, failed and cancelled rows.
    /// </summary>
    public async Task ClearFinishedAsync()
    {
        await _gate.WaitAsync();
        try
        {
            foreach (var j in _jobs.Where(j => j.Terminal && j.Batch.Settled))
                _byId.Remove(j.Id);
            _jobs.RemoveAll(j => j.Terminal && j.Batch.Settled);
        }
        finally
        {
            _gate.Release();
        }
        await PublishAsync();
    }

    /// <summary>
    /// Stops a game's files and drops it from the list. With <paramref name="deleteFiles"/>,
    /// its downloaded archives and .aria2 files go too; the extracted game is never touched.
    /// </summary>
    public async Task RemoveBatchAsync(Batch batch, bool deleteFiles)
    {
        List<Job> jobs;
        await _gate.WaitAsync();
        try
        {
            jobs = _jobs.Where(j => j.Batch == batch).ToList();
            batch.Removed = true;
            foreach (var job in jobs)
            {
                if (job.Gid is { } gid && _engine is { } e)
                {
                    try
                    {
                        await e.Aria2.RemoveAsync(gid);
                    }
                    catch (Exception ex) when (Aria2.IsRpcFailure(ex))
                    {
                        Log.Warn($"Removing {job.FileName} from aria2 failed: {ex.Message}");
                    }
                }
                job.Gid = null;
                if (!job.Terminal)
                    job.State = JobState.Cancelled;
                ReleasePermit(job);
                _byId.Remove(job.Id);
            }
            _jobs.RemoveAll(j => j.Batch == batch);
        }
        finally
        {
            _gate.Release();
        }
        Log.Info($"Removed {batch.Name} ({jobs.Count} file(s)), delete files: {deleteFiles}");
        if (deleteFiles)
            foreach (var job in jobs)
            foreach (var path in new[] { job.FileName, job.FileName + ".aria2" })
            {
                try
                {
                    File.Delete(Path.Combine(batch.Folder, path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Deleting {path} failed: {ex.Message}");
                }
            }
        await PublishAsync();
    }

    /// <summary>
    /// Extracts a game's archives now, after any extraction already running. Doesn't run its program.
    /// </summary>
    public async Task ExtractNowAsync(Batch batch)
    {
        await _gate.WaitAsync();
        try
        {
            _extracting = _extracting.ContinueWith(_ => ExtractAsync(batch, false)).Unwrap();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Changes only the shown name; the folder and its files stay where they are.
    /// </summary>
    public async Task RenameAsync(Batch batch, string name)
    {
        await _gate.WaitAsync();
        try
        {
            batch.Name = name;
            Save();
        }
        finally
        {
            _gate.Release();
        }
        await PublishAsync();
    }

    public void RunHookNow(Batch batch) => StartHook(batch, "off");
}
