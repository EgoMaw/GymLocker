using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Playwright;

namespace GymLocker.Core;

public enum JobState
{
    Queued,
    Resolving,
    Downloading,
    Paused,
    Done,
    Error,
    Cancelled,
}

public sealed class Batch(
    string name,
    string folder,
    bool autoExtract,
    bool deleteAfter,
    string? hook = null
)
{
    public string Name { get; } = name;
    public string Folder { get; } = folder;
    public bool AutoExtract { get; } = autoExtract;
    public bool DeleteAfter { get; } = deleteAfter;

    /// <summary>
    /// Program run once every file is downloaded; copied from the default hook when added.
    /// </summary>
    public string? Hook { get; set; } = hook;

    /// <summary>
    /// Set once the batch has been handed to the extractor (or skipped), so it runs once.
    /// </summary>
    internal bool Settled;
    public string? ExtractStatus { get; internal set; }
    internal bool Removed;
}

public sealed record JobView(
    int Id,
    Batch Batch,
    string FileName,
    JobState State,
    string Status,
    long Total,
    long Completed,
    long Speed,
    string? Error
);

public sealed record Snapshot(
    IReadOnlyList<JobView> Jobs,
    bool Running,
    bool Paused,
    long Speed,
    long PeakSpeed,
    long Downloaded,
    int Done,
    int Failed,
    int Resolved
);

public enum NoticeKind
{
    Info,
    Success,
    Error,
}

/// <summary>
/// Runs every download: a pool of Camoufox resolvers feeds aria2, a 500 ms loop polls aria2,
/// retries failures with a fresh link and swaps stalled files. The engine (aria2 + browsers)
/// starts with the first batch and stops when nothing is left to download.
/// </summary>
public sealed partial class Scheduler : IAsyncDisposable
{
    private const int MaxDownloadRetries = 3;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(500);

    private readonly Settings _settings;
    private readonly List<Job> _jobs = [];
    private readonly Dictionary<int, Job> _byId = [];
    private int _publishedKey;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _engineLock = new(1, 1);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _life = new();
    private readonly Task _loop;
    private Engine? _engine;
    private Task _extracting = Task.CompletedTask;
    private bool _paused;
    private double _lastSwapAt = double.NegativeInfinity;
    private int _nextId;
    private int _savedSignature;

    public event Action<Snapshot>? Changed;
    public event Action<NoticeKind, string>? Notice;

    /// <summary>
    /// Files from the saved queue that were unfinished when the app last closed.
    /// </summary>
    public int RestoredUnfinished { get; }

    /// <summary>
    /// Camoufox binary for the resolvers. The scheduler exists (and shows the saved list) before
    /// the browser is set up; the engine only needs this when downloads start.
    /// </summary>
    public string? BrowserExecutable { get; set; }

    public Scheduler(Settings settings)
    {
        _settings = settings;
        RestoredUnfinished = Restore();
        _savedSignature = Signature();
        _loop = Task.Run(LoopAsync);
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    private sealed class Job(int id, string url, Batch batch, string fileName)
    {
        public readonly int Id = id;
        public readonly string Url = url;
        public readonly Batch Batch = batch;
        public string FileName = fileName;
        public JobState State = JobState.Queued;
        public string Status = "Queued";
        public string? Error;
        public string? Gid;
        public long Total,
            Completed,
            Speed;
        public int Retries,
            Swaps;
        public bool PermitHeld;

        public bool Terminal => State is JobState.Done or JobState.Error or JobState.Cancelled;

        public JobView View() =>
            new(Id, Batch, FileName, State, Status, Total, Completed, Speed, Error);
    }

    private sealed class Engine(Aria2 aria2, IPlaywright playwright, int permits) : IDisposable
    {
        public readonly Aria2 Aria2 = aria2;
        public readonly IPlaywright Playwright = playwright;
        public readonly SemaphoreSlim Permits = new(permits, permits);
        public readonly Channel<Job> Fresh = Channel.CreateUnbounded<Job>();
        public readonly Channel<Job> Reresolve = Channel.CreateUnbounded<Job>();
        public readonly CancellationTokenSource Stop = new();
        public readonly StallMonitor Stall = new(0);
        public List<Task> Workers = [];
        public List<Resolver> Resolvers = [];

        public void Dispose()
        {
            Permits.Dispose();
            Stop.Dispose();
        }
    }

    // ------------------------------------------------------------------ commands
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
                        var job = new Job(
                            Interlocked.Increment(ref _nextId),
                            u,
                            batch,
                            Links.GuessName(u, i)
                        );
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
                var engine = _engine ?? await StartEngineAsync(fresh.Count + again.Count);
                await _gate.WaitAsync();
                try
                {
                    _jobs.AddRange(fresh);
                    foreach (var j in fresh)
                        _byId[j.Id] = j;
                    foreach (var j in fresh)
                        engine.Fresh.Writer.TryWrite(j);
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
            var engine = _engine ?? await StartEngineAsync(1);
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
    /// its downloaded archives and .aria2 files go too; the unzipped game is never touched.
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

    private Job? Find(int id) => _byId.GetValueOrDefault(id);

    private async Task WithEngine(Func<Engine, Task> action)
    {
        await _gate.WaitAsync();
        try
        {
            if (_engine is { } e)
                await action(e);
        }
        catch (Exception ex) when (Aria2.IsRpcFailure(ex))
        {
            Notice?.Invoke(NoticeKind.Error, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ------------------------------------------------------------------ snapshot

    /// <summary>
    /// Never call while holding the gate: it takes it to read a consistent job list.
    /// Skips the snapshot when nothing the UI shows has changed since the last one.
    /// </summary>
    private async Task PublishAsync()
    {
        if (Changed is null)
            return;
        Snapshot snap;
        await _gate.WaitAsync();
        try
        {
            var key = new HashCode();
            key.Add(_engine is not null);
            key.Add(_paused);
            foreach (var j in _jobs)
            {
                key.Add(j.Id);
                key.Add(j.State);
                key.Add(j.Status);
                key.Add(j.FileName);
                key.Add(j.Completed);
                key.Add(j.Speed);
                key.Add(j.Batch.ExtractStatus);
                key.Add(j.Batch.Hook);
            }
            var hash = key.ToHashCode();
            if (hash == _publishedKey)
                return;
            _publishedKey = hash;

            var views = _jobs.Select(j => j.View()).ToList();
            snap = new(
                views,
                _engine is not null,
                _paused,
                views.Sum(v => v.Speed),
                _settings.PeakSpeedBps,
                views.Sum(v => v.Completed),
                views.Count(v => v.State == JobState.Done),
                views.Count(v => v.State == JobState.Error),
                views.Count(v =>
                    v.State is JobState.Downloading or JobState.Paused or JobState.Done
                )
            );
        }
        finally
        {
            _gate.Release();
        }
        Changed.Invoke(snap);
    }

    public async ValueTask DisposeAsync()
    {
        var started = Stopwatch.StartNew();
        await _life.CancelAsync();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException) { }
        await _gate.WaitAsync();
        try
        {
            foreach (var j in _jobs)
                j.State = j.Terminal ? j.State : JobState.Cancelled;
            Save();
        }
        finally
        {
            _gate.Release();
        }
        await StopEngineAsync();
        Log.Info($"Shut down in {started.ElapsedMilliseconds} ms");
    }
}
