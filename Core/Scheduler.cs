using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace GymLocker.Core;

public enum JobState { Queued, Resolving, Downloading, Paused, Done, Error, Cancelled }

public sealed class Batch(string name, string folder, bool autoExtract, bool deleteAfter)
{
    public string Name { get; } = name;
    public string Folder { get; } = folder;
    public bool AutoExtract { get; } = autoExtract;
    public bool DeleteAfter { get; } = deleteAfter;
    /// Set once the batch has been handed to the extractor (or skipped), so it runs once.
    internal bool Settled;
    public string? ExtractStatus { get; internal set; }
}

public sealed record JobView(
    int Id, Batch Batch, string FileName, JobState State, string Status,
    long Total, long Completed, long Speed, string? Error);

public sealed record Snapshot(
    IReadOnlyList<JobView> Jobs, bool Running, bool Paused,
    long Speed, long PeakSpeed, long Downloaded, int Done, int Failed, int Resolved);

public enum NoticeKind { Info, Success, Error }

/// Runs every download: a pool of Camoufox resolvers feeds aria2, a 500 ms loop polls aria2,
/// retries failures with a fresh link and swaps stalled files. The engine (aria2 + browsers)
/// starts with the first batch and stops when nothing is left to download.
public sealed class Scheduler : IAsyncDisposable
{
    private const int MaxDownloadRetries = 3;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(500);

    private readonly Settings _settings;
    private readonly string _browser;
    private readonly List<Job> _jobs = [];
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

    /// Files from the saved queue that were unfinished when the app last closed.
    public int RestoredUnfinished { get; }

    public Scheduler(Settings settings, string browserExecutable)
    {
        _settings = settings;
        _browser = browserExecutable;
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
        public long Total, Completed, Speed;
        public int Retries, Swaps;
        public bool PermitHeld;

        public bool Terminal => State is JobState.Done or JobState.Error or JobState.Cancelled;
        public JobView View() => new(Id, Batch, FileName, State, Status, Total, Completed, Speed, Error);
    }

    private sealed class Engine(Aria2 aria2, IPlaywright playwright, int permits)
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
    }

    // ------------------------------------------------------------------ commands
    public sealed record AddResult(int Queued, int Requeued, int Skipped);

    /// Queues a game's links. A folder already in the list reuses that game; a link already in
    /// the list is skipped, or re-queued if it failed or was stopped, so nothing downloads twice.
    /// Starts the engine when there is work; throws if aria2 can't start.
    public async Task<AddResult> AddBatchAsync(IReadOnlyList<string> urls, Batch batch)
    {
        AddResult result;
        await _engineLock.WaitAsync();
        try
        {
            List<Job> fresh, again;
            await _gate.WaitAsync();
            try
            {
                batch = _jobs.Select(j => j.Batch).FirstOrDefault(b => SameFolder(b.Folder, batch.Folder)) ?? batch;
                var known = _jobs.ToDictionary(j => Links.FileId(j.Url));
                fresh = [];
                again = [];
                var skipped = 0;
                foreach (var (u, i) in urls.Select((u, i) => (u, i)))
                {
                    var id = Links.FileId(u);
                    if (!known.TryGetValue(id, out var existing))
                    {
                        var job = new Job(Interlocked.Increment(ref _nextId), u, batch, Links.GuessName(u, i));
                        known[id] = job;
                        fresh.Add(job);
                    }
                    else if (existing.State is JobState.Error or JobState.Cancelled) again.Add(existing);
                    else skipped++;
                }
                result = new(fresh.Count, again.Count, skipped);
            }
            finally { _gate.Release(); }

            if (fresh.Count + again.Count > 0)
            {
                var engine = _engine ?? await StartEngineAsync(fresh.Count + again.Count);
                await _gate.WaitAsync();
                try
                {
                    _jobs.AddRange(fresh);
                    foreach (var j in fresh) engine.Fresh.Writer.TryWrite(j);
                    foreach (var j in again) Requeue(engine, j);
                }
                finally { _gate.Release(); }
            }
        }
        finally { _engineLock.Release(); }
        Log.Info($"Add into {batch.Folder}: {result.Queued} new, {result.Requeued} re-queued, {result.Skipped} already listed");
        Publish();
        return result;
    }

    private static bool SameFolder(string a, string b) =>
        Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar) == Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar);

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

    public Task PauseAllAsync() => WithEngine(async e => { await e.Aria2.PauseAllAsync(); _paused = true; });
    public Task ResumeAllAsync() => WithEngine(async e => { await e.Aria2.UnpauseAllAsync(); _paused = false; });

    public Task PauseAsync(int id) => WithEngine(async e =>
    {
        if (Find(id) is { Gid: { } gid, State: JobState.Downloading }) await e.Aria2.PauseAsync(gid);
    });

    public Task ResumeAsync(int id) => WithEngine(async e =>
    {
        if (Find(id) is { Gid: { } gid, State: JobState.Paused }) await e.Aria2.UnpauseAsync(gid);
    });

    /// Gives a failed or cancelled file another go from the start of the queue.
    public async Task RetryAsync(int id)
    {
        await _engineLock.WaitAsync();
        try
        {
            var engine = _engine ?? await StartEngineAsync(1);
            await _gate.WaitAsync();
            try
            {
                if (Find(id) is not { State: JobState.Error or JobState.Cancelled } job) return;
                Requeue(engine, job);
            }
            finally { _gate.Release(); }
        }
        finally { _engineLock.Release(); }
        Publish();
    }

    /// Stops every unfinished file. Partial files stay, so the same links resume later.
    public async Task CancelAllAsync()
    {
        await WithEngine(async e =>
        {
            foreach (var job in _jobs.Where(j => !j.Terminal))
            {
                if (job.Gid is { } gid) await e.Aria2.RemoveAsync(gid);
                job.Gid = null;
                job.State = JobState.Cancelled;
                job.Status = "Cancelled";
                ReleasePermit(job);
            }
            while (e.Fresh.Reader.TryRead(out _)) { }
            while (e.Reresolve.Reader.TryRead(out _)) { }
        });
        Publish();
    }

    /// Removes finished, failed and cancelled rows.
    public async Task ClearFinishedAsync()
    {
        await _gate.WaitAsync();
        try { _jobs.RemoveAll(j => j.Terminal && j.Batch.Settled); }
        finally { _gate.Release(); }
        Publish();
    }

    private Job? Find(int id) => _jobs.FirstOrDefault(j => j.Id == id);

    private async Task WithEngine(Func<Engine, Task> action)
    {
        await _gate.WaitAsync();
        try
        {
            if (_engine is { } e) await action(e);
        }
        catch (Exception ex) when (ex is Aria2Exception or System.Net.Http.HttpRequestException)
        {
            Notice?.Invoke(NoticeKind.Error, ex.Message);
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ engine

    private async Task<Engine> StartEngineAsync(int jobCount)
    {
        string? logPath = null;
        try
        {
            Directory.CreateDirectory(AppInfo.LogDir);
            logPath = Path.Combine(AppInfo.LogDir, "aria2.log");
        }
        catch (IOException) { }
        var aria2 = new Aria2(_settings.ConnectionsPerFile, _settings.ConcurrentFiles, logPath);
        await aria2.StartAsync(_life.Token);

        var (workers, note) = SysInfo.SafeResolverWorkers(_settings.ResolverWorkers, jobCount, SysInfo.AvailableRamMb());
        if (note is not null)
        {
            Log.Warn($"Resolver pool reduced: {note}");
            Notice?.Invoke(NoticeKind.Info, note);
        }
        // A little prefetch past the download slots, but few enough that signed links don't expire unused.
        var engine = new Engine(aria2, await Playwright.CreateAsync(), _settings.ConcurrentFiles + workers);
        engine.Stall.FloorBps = _settings.StallThresholdMbps * 1_048_576;
        for (var i = 0; i < workers; i++)
        {
            var r = new Resolver(engine.Playwright, _browser);
            engine.Resolvers.Add(r);
            engine.Workers.Add(Task.Run(() => WorkerAsync(engine, r)));
        }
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
            if (_engine is not { } e) return;
            await _gate.WaitAsync();
            try
            {
                if (_jobs.Any(j => !j.Terminal)) return; // a batch arrived meanwhile
                _engine = null;
            }
            finally { _gate.Release(); }
            await e.Stop.CancelAsync();
            await Task.WhenAll(e.Workers.Select(w => w.ContinueWith(_ => { })));
            foreach (var r in e.Resolvers) await r.DisposeAsync();
            await e.Aria2.DisposeAsync();
            e.Playwright.Dispose();
            _paused = false;
            Log.Info("Engine stopped");
        }
        finally { _engineLock.Release(); }
    }

    /// One browser. Re-resolves (which already hold a permit) go first; a fresh file only starts
    /// once a permit is free, which paces resolving to just ahead of the downloads.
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
                if (!await e.Permits.WaitAsync(300, ct)) continue;
                if (!e.Fresh.Reader.TryRead(out var job))
                {
                    e.Permits.Release();
                    await Task.Delay(300, ct);
                    continue;
                }
                await _gate.WaitAsync(ct);
                try
                {
                    if (job.State != JobState.Queued) { e.Permits.Release(); continue; }
                    job.PermitHeld = true;
                }
                finally { _gate.Release(); }
                await HandleAsync(e, resolver, job, false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task HandleAsync(Engine e, Resolver resolver, Job job, bool again)
    {
        await _gate.WaitAsync(e.Stop.Token);
        try
        {
            if (job.Terminal) return;
            job.State = JobState.Resolving;
            if (!again) job.Status = "Resolving…";
        }
        finally { _gate.Release(); }
        Publish();

        string? signed = null, name = null, error = null;
        try
        {
            (signed, name) = await resolver.ResolveAsync(job.Url, e.Stop.Token);
        }
        catch (ResolveException ex)
        {
            error = ex.Message;
        }

        await _gate.WaitAsync(e.Stop.Token);
        try
        {
            if (job.State == JobState.Cancelled) { ReleasePermit(job); return; }
            if (error is not null) { Fail(job, error); return; }
            // A re-resolve keeps the old name so aria2 finds its .aria2 control file and resumes.
            if (!again) job.FileName = name!;
            try
            {
                job.Gid = await e.Aria2.AddAsync(signed!, job.Batch.Folder, job.FileName);
                job.State = JobState.Downloading;
                job.Status = again ? "Resuming…" : "Starting…";
            }
            catch (Exception ex) when (ex is Aria2Exception or System.Net.Http.HttpRequestException)
            {
                Fail(job, $"aria2 add failed: {ex.Message}");
            }
        }
        finally { _gate.Release(); }
        Publish();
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
        if (!job.PermitHeld) return;
        job.PermitHeld = false;
        _engine?.Permits.Release();
    }

    // ------------------------------------------------------------------ poll loop

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(_life.Token))
            {
                bool idle;
                await _gate.WaitAsync(_life.Token);
                try
                {
                    if (_engine is { } e) await PollAsync(e);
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
                finally { _gate.Release(); }
                if (idle) await StopEngineAsync();
                Publish();
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task PollAsync(Engine e)
    {
        var active = new List<string>();
        foreach (var job in _jobs)
        {
            if (job.Gid is not { } gid || job.State is not (JobState.Downloading or JobState.Paused)) continue;
            Aria2Status st;
            try { st = await e.Aria2.StatusAsync(gid); }
            catch (Exception ex) when (ex is Aria2Exception or System.Net.Http.HttpRequestException or TaskCanceledException) { continue; }

            job.Total = st.Total;
            job.Completed = st.Completed;
            job.Speed = st.Speed;
            switch (st.Status)
            {
                case "active":
                    job.State = JobState.Downloading;
                    job.Status = job.Total > 0 ? $"{100.0 * job.Completed / job.Total:0.0}%" : "Starting…";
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
                    job.Speed = 0;
                    job.Gid = null;
                    e.Stall.Forget(gid);
                    await e.Aria2.PurgeAsync(gid);
                    ReleasePermit(job);
                    break;
                case "error":
                    e.Stall.Forget(gid);
                    job.Gid = null;
                    job.Speed = 0;
                    await e.Aria2.RemoveAsync(gid);
                    // Signed links go stale and CDN edges drop: a fresh link resumes from the partial file.
                    if (job.Retries < MaxDownloadRetries)
                    {
                        job.Retries++;
                        job.State = JobState.Resolving;
                        job.Status = $"Retrying ({job.Retries}/{MaxDownloadRetries})…";
                        Log.Warn($"Download failed ({st.Error ?? "unknown"}), retry {job.Retries}/{MaxDownloadRetries}: {job.FileName}");
                        e.Reresolve.Writer.TryWrite(job);
                    }
                    else Fail(job, st.Error ?? "aria2 reported an error");
                    break;
            }
        }

        var speed = _jobs.Sum(j => j.Speed);
        if (speed > _settings.PeakSpeedBps) _settings.PeakSpeedBps = speed;

        // Swap the slowest badly-underperforming file for a fresh link, at most one every 15 s.
        if (_settings.AutoReresolve && active.Count > 0 && Now - _lastSwapAt > 15)
        {
            e.Stall.FloorBps = _settings.StallThresholdMbps * 1_048_576;
            var swaps = _jobs.Where(j => j.Gid is not null).ToDictionary(j => j.Gid!, j => j.Swaps);
            if (e.Stall.Stalled(active, swaps) is var (gid, bps) && _jobs.FirstOrDefault(j => j.Gid == gid) is { } slow)
            {
                _lastSwapAt = Now;
                e.Stall.Forget(gid);
                await e.Aria2.RemoveAsync(gid);
                slow.Gid = null;
                slow.Swaps++;
                slow.Speed = 0;
                slow.State = JobState.Resolving;
                slow.Status = $"Slow ({Format.Speed(bps)}), swapping server…";
                e.Reresolve.Writer.TryWrite(slow);
            }
        }
    }

    /// Hands each fully finished batch to the extractor once.
    private void SettleBatches()
    {
        foreach (var batch in _jobs.Select(j => j.Batch).Distinct().Where(b => !b.Settled).ToList())
        {
            var jobs = _jobs.Where(j => j.Batch == batch).ToList();
            if (!jobs.All(j => j.Terminal)) continue;
            batch.Settled = true;
            var done = jobs.Count(j => j.State == JobState.Done);
            var failed = jobs.Count(j => j.State == JobState.Error);
            if (done == 0 || jobs.Any(j => j.State == JobState.Cancelled)) continue;
            Log.Info($"Batch {batch.Name} finished: {done} ok, {failed} failed");
            var extract = batch.AutoExtract && Extractor.FindTool() is not null;
            Notice?.Invoke(failed == 0 ? NoticeKind.Success : NoticeKind.Info, failed == 0
                ? $"{batch.Name}: all {done} files downloaded{(extract ? ". Unzipping now…" : ".")}"
                : $"{batch.Name}: {done} downloaded, {failed} failed. Retry the failed ones.");
            if (extract) _extracting = _extracting.ContinueWith(_ => ExtractAsync(batch)).Unwrap();
        }
    }

    private async Task ExtractAsync(Batch batch)
    {
        var tool = Extractor.FindTool();
        if (tool is null) return;
        var sets = Extractor.FirstVolumes(batch.Folder);
        int ok = 0, fail = 0;
        for (var i = 0; i < sets.Count; i++)
        {
            var name = Path.GetFileName(sets[i]);
            var prefix = $"Extracting [{i + 1}/{sets.Count}] {name}";
            batch.ExtractStatus = prefix;
            Publish();
            try
            {
                await Extractor.ExtractAsync(tool, sets[i], batch.Folder, pct =>
                {
                    batch.ExtractStatus = $"{prefix} · {pct}%";
                }, _life.Token);
                ok++;
                if (batch.DeleteAfter) Extractor.DeleteSet(sets[i]);
            }
            catch (IOException ex)
            {
                fail++;
                Log.Error($"Extract failed for {name}", ex);
            }
            catch (OperationCanceledException) { return; }
        }
        Log.Info($"Extraction of {batch.Name}: {ok} ok, {fail} failed");
        batch.ExtractStatus = fail == 0 ? "Unzipped, ready to install" : $"Unzipped {ok} set(s), {fail} failed";
        Notice?.Invoke(fail == 0 ? NoticeKind.Success : NoticeKind.Error, fail == 0
            ? $"{batch.Name}: unzipped and ready to install."
            : $"{batch.Name}: {fail} archive set(s) failed to unzip. You can unzip the .rar files by hand.");
        Publish();
    }

    // ------------------------------------------------------------------ snapshot

    /// Never call while holding the gate: it takes it to read a consistent job list.
    private void Publish()
    {
        if (Changed is null) return;
        Snapshot snap;
        _gate.Wait();
        try
        {
            var views = _jobs.Select(j => j.View()).ToList();
            snap = new(views, _engine is not null, _paused,
                views.Sum(v => v.Speed), _settings.PeakSpeedBps, views.Sum(v => v.Completed),
                views.Count(v => v.State == JobState.Done), views.Count(v => v.State == JobState.Error),
                views.Count(v => v.State is JobState.Downloading or JobState.Paused or JobState.Done));
        }
        finally { _gate.Release(); }
        Changed.Invoke(snap);
    }

    // ------------------------------------------------------------------ persistence

    /// Changes whenever something worth saving changes (not on every byte of progress).
    private int Signature()
    {
        var h = new HashCode();
        foreach (var j in _jobs)
        {
            h.Add(j.Id);
            h.Add(j.State == JobState.Done);
            h.Add(j.FileName);
            h.Add(j.Batch.Settled);
            h.Add(j.Batch.ExtractStatus);
        }
        return h.ToHashCode();
    }

    /// Call while holding the gate (or before the loop starts).
    private void Save() => QueueStore.Save(_jobs.GroupBy(j => j.Batch).Select(g => new QueueStore.BatchRecord(
        g.Key.Name, g.Key.Folder, g.Key.AutoExtract, g.Key.DeleteAfter, g.Key.Settled, g.Key.ExtractStatus,
        g.Select(j => new QueueStore.JobRecord(j.Url, j.FileName, j.State == JobState.Done, j.Total)).ToList())).ToList());

    private int Restore()
    {
        var unfinished = 0;
        foreach (var b in QueueStore.Load())
        {
            var batch = new Batch(b.Name, b.Folder, b.AutoExtract, b.DeleteAfter) { Settled = b.Settled, ExtractStatus = b.ExtractStatus };
            foreach (var r in b.Jobs)
            {
                var job = new Job(++_nextId, r.Url, batch, r.FileName) { Total = r.Total };
                if (r.Done)
                {
                    job.State = JobState.Done;
                    job.Status = "Done";
                    job.Completed = r.Total;
                }
                else
                {
                    job.State = JobState.Cancelled;
                    job.Status = "Stopped";
                    unfinished++;
                }
                _jobs.Add(job);
            }
        }
        if (_jobs.Count > 0) Log.Info($"Restored {_jobs.Count} file(s), {unfinished} unfinished");
        return unfinished;
    }

    public async ValueTask DisposeAsync()
    {
        await _life.CancelAsync();
        try { await _loop; } catch (OperationCanceledException) { }
        await _gate.WaitAsync();
        try
        {
            foreach (var j in _jobs) j.State = j.Terminal ? j.State : JobState.Cancelled;
            Save();
        }
        finally { _gate.Release(); }
        await StopEngineAsync();
    }
}
