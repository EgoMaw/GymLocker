using System.Diagnostics;
using System.Threading.Channels;
using GymLocker.Core.Browser;
using GymLocker.Core.Site;
using GymLocker.Core.Unpack;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.Core.Downloads;

/// <summary>
/// Runs every download. One loop owns all state: commands, the 500 ms aria2 poll and resolver results
/// run there one at a time, so nothing needs a lock. Resolving and extracting run off the loop and post
/// their results back. The engine (aria2 + resolvers) starts with the first file and stops when none is left.
/// </summary>
public sealed class Scheduler : IAsyncDisposable
{
    private const int MaxDownloadRetries = 3;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(500);

    private readonly Settings _settings;
    private readonly List<Game> _games = [];
    private readonly Channel<Func<Task>> _inbox = Channel.CreateUnbounded<Func<Task>>(
        new() { SingleReader = true }
    );
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _life = new();
    private readonly Task _loop;
    private readonly Task _ticker;
    private Action<Snapshot>? _changed;
    private Engine? _engine;
    private Task _extracting = Task.CompletedTask;
    private bool _paused;
    private double _lastSwapAt = double.NegativeInfinity;
    private int _nextId;
    private string _savedJson;

    public Scheduler(Settings settings)
    {
        _settings = settings;
        RestoredUnfinished = Restore();
        _savedJson = QueueStore.Serialize(Records());
        _loop = Task.Run(LoopAsync);
        _ticker = Task.Run(TickAsync);
    }

    /// <summary>
    /// Raised on the loop after every step. A new listener gets the current list at once.
    /// </summary>
    public event Action<Snapshot>? Changed
    {
        add
        {
            _changed += value;
            Post(() => Task.CompletedTask);
        }
        remove => _changed -= value;
    }

    public event Action<NoticeKind, string>? Notice;

    /// <summary>
    /// Files from the saved queue that were unfinished when the app last closed.
    /// </summary>
    public int RestoredUnfinished { get; }

    /// <summary>
    /// CamouBrowser for the resolvers. Only needed once downloads start.
    /// </summary>
    public string? BrowserExecutable { get; set; }

    private double Now => _clock.Elapsed.TotalSeconds;

    private IEnumerable<Job> Jobs => _games.SelectMany(g => g.Jobs);

    private sealed class Game(int id, Batch batch)
    {
        public readonly int Id = id;
        public readonly List<Job> Jobs = [];
        public Batch Batch = batch;
        public bool Settled;
        public bool Removed;
        public string? ExtractStatus;

        /// <summary>Extras left out at Add, offered on the game card to download later.</summary>
        public List<string> Skipped = [];

        public GameView View() =>
            new(Id, Batch, Settled, ExtractStatus, [.. Jobs.Select(j => j.View())], Skipped);
    }

    private sealed class Job(int id, Game game, string url, string fileName)
    {
        public readonly int Id = id;
        public readonly Game Game = game;
        public readonly string Url = url;
        public string FileName = fileName;
        public JobState State = new Queued();
        public long Total;
        public long Completed;
        public long Speed;
        public int Retries;
        public int Swaps;

        public JobView View() => new(Id, Url, FileName, State, Total, Completed, Speed);
    }

    private sealed class Engine(Aria2 aria2, List<Resolver> resolvers, int slots) : IDisposable
    {
        public readonly Aria2 Aria2 = aria2;
        public readonly List<Resolver> Resolvers = resolvers;
        public readonly Stack<Resolver> Idle = new(resolvers);

        // A little prefetch past the download slots, but few enough that signed links don't expire unused.
        public readonly int Slots = slots;
        public readonly List<Task> Resolves = [];
        public readonly CancellationTokenSource Stop = new();
        public readonly StallMonitor Stall = new();

        public void Dispose() => Stop.Dispose();
    }

    // ------------------------------------------------------------------ loop

    private Task<T> Do<T>(Func<Task<T>> step)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> run = async () =>
        {
            try
            {
                done.SetResult(await step());
            }
            catch (Exception e)
            {
                done.SetException(e); // the caller sees it
            }
        };
        if (!_inbox.Writer.TryWrite(run))
            done.SetCanceled();
        return done.Task;
    }

    private Task<bool> Do(Func<Task> step) =>
        Do(async () =>
        {
            await step();
            return true;
        });

    private Task<T> Ask<T>(Func<T> read) => Do(() => Task.FromResult(read()));

    private void Post(Func<Task> step) =>
        _ = Do(step)
            .ContinueWith(
                t => Log.Error("Scheduler step failed", t.Exception),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default
            );

    private async Task LoopAsync()
    {
        await foreach (var step in _inbox.Reader.ReadAllAsync())
        {
            await step();
            Dispatch();
            SaveIfChanged();
            _changed?.Invoke(
                new(
                    [.. _games.Select(g => g.View())],
                    _engine is not null,
                    _paused,
                    _settings.PeakSpeedBps
                )
            );
        }
    }

    private async Task TickAsync()
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(_life.Token))
            {
                try
                {
                    await Do(PollAsync);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.Error("Poll failed", e);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        var started = Stopwatch.StartNew();
        await _life.CancelAsync();
        await _ticker;
        await Do(async () =>
        {
            foreach (var job in Jobs.Where(j => !j.State.Terminal))
                job.State = new Stopped("Cancelled");
            await StopEngineAsync();
        });
        _inbox.Writer.Complete();
        await _loop;
        _life.Dispose();
        Log.Info($"Shut down in {started.ElapsedMilliseconds} ms");
    }

    // ------------------------------------------------------------------ commands

    public sealed record AddResult(int Queued, int Requeued, int Skipped);

    /// <summary>
    /// Queues a game's links. A folder already in the list reuses that game; a link already in the
    /// list is skipped, or re-queued if it failed or was stopped, so nothing downloads twice.
    /// <paramref name="skipped"/> are extras left out, remembered so the game can offer them later.
    /// Starts the engine when there is work; throws if aria2 can't start.
    /// </summary>
    public Task<AddResult> AddBatchAsync(
        IReadOnlyList<string> urls,
        Batch batch,
        IReadOnlyList<string>? skipped = null
    ) =>
        Do(async () =>
        {
            var game = _games.Find(g => SameFolder(g.Batch.Folder, batch.Folder))
                ?? new Game(++_nextId, batch);
            var known = Jobs.ToDictionary(j => Links.FileId(j.Url), StringComparer.Ordinal);
            List<Job> fresh = [];
            List<Job> again = [];
            foreach (var (i, url) in urls.Index())
            {
                if (!known.TryGetValue(Links.FileId(url), out var job))
                    fresh.Add(
                        known[Links.FileId(url)] = new(
                            ++_nextId,
                            game,
                            url,
                            Links.GuessName(url, i)
                        )
                    );
                else if (job.State is Failed or Stopped)
                    again.Add(job);
            }
            game.Skipped =
            [
                .. game
                    .Skipped.Union(skipped ?? [], StringComparer.Ordinal)
                    .Except(urls, StringComparer.Ordinal),
            ];
            if (fresh.Count + again.Count > 0)
            {
                _engine ??= await StartEngineAsync();
                if (!_games.Contains(game))
                    _games.Add(game);
                game.Jobs.AddRange(fresh);
                fresh.ForEach(Requeue); // new files in a finished game: extract and the hook run again
                again.ForEach(Requeue);
            }
            var result = new AddResult(
                fresh.Count,
                again.Count,
                urls.Count - fresh.Count - again.Count
            );
            Log.Info($"Add into {game.Batch.Folder}: {result}");
            return result;
        });

    private static bool SameFolder(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.Ordinal
        );

    private static void Requeue(Job job)
    {
        job.State = new Queued();
        job.Retries = 0;
        job.Game.Settled = false;
        job.Game.ExtractStatus = null;
    }

    public Task PauseAllAsync() =>
        OnEngine(async e =>
        {
            await e.Aria2.CallAsync("aria2.pauseAll");
            _paused = true;
        });

    public Task ResumeAllAsync() =>
        OnEngine(async e =>
        {
            await e.Aria2.CallAsync("aria2.unpauseAll");
            _paused = false;
        });

    public Task PauseAsync(int id) =>
        OnEngine(e =>
            Find(id)?.State is Downloading d
                ? e.Aria2.CallAsync("aria2.pause", d.Gid)
                : Task.CompletedTask
        );

    public Task ResumeAsync(int id) =>
        OnEngine(e =>
            Find(id)?.State is Paused p
                ? e.Aria2.CallAsync("aria2.unpause", p.Gid)
                : Task.CompletedTask
        );

    private Task OnEngine(Func<Engine, Task> step) =>
        Do(async () =>
        {
            try
            {
                if (_engine is { } e)
                    await step(e);
            }
            catch (Exception ex) when (Aria2.IsRpcFailure(ex))
            {
                Notice?.Invoke(NoticeKind.Error, ex.Message);
            }
        });

    private Job? Find(int id) => Jobs.FirstOrDefault(j => j.Id == id);

    /// <summary>
    /// Gives a failed or stopped file another go.
    /// </summary>
    public Task RetryAsync(int id) =>
        Do(async () =>
        {
            if (Find(id) is not { State: Failed or Stopped } job)
                return;
            _engine ??= await StartEngineAsync();
            Requeue(job);
        });

    /// <summary>
    /// Stops every unfinished file. Partial files stay, so the same links resume later.
    /// </summary>
    public Task CancelAllAsync() =>
        Do(async () =>
        {
            foreach (var job in Jobs.Where(j => !j.State.Terminal).ToList())
                await StopAsync(job);
        });

    private async Task StopAsync(Job job)
    {
        if (job.State is InAria2 a && _engine is { } e)
            await DropAsync(e, job, a.Gid);
        job.State = new Stopped("Cancelled");
    }

    /// <summary>
    /// Removes finished, failed and stopped rows of settled games.
    /// </summary>
    public Task ClearFinishedAsync() =>
        Do(() =>
        {
            foreach (var game in _games.Where(g => g.Settled))
                game.Jobs.RemoveAll(j => j.State.Terminal);
            _games.RemoveAll(g => g.Jobs.Count == 0);
            return Task.CompletedTask;
        });

    /// <summary>
    /// Stops a game's files and drops it from the list. With <paramref name="deleteFiles"/>, its
    /// downloaded archives and .aria2 files go too; the extracted game is never touched.
    /// </summary>
    public Task RemoveGameAsync(int id, bool deleteFiles) =>
        Do(async () =>
        {
            if (_games.Find(g => g.Id == id) is not { } game)
                return;
            game.Removed = true;
            _games.Remove(game);
            foreach (var job in game.Jobs.Where(j => !j.State.Terminal))
                await StopAsync(job);
            Log.Info(
                $"Removed {game.Batch.Name} ({game.Jobs.Count} file(s)), delete files: {deleteFiles}"
            );
            if (deleteFiles)
                DeleteDownloads(game.Batch.Folder, game.Jobs);
        });

    private static void DeleteDownloads(string folder, IEnumerable<Job> jobs)
    {
        foreach (var name in jobs.SelectMany(j => new[] { j.FileName, j.FileName + ".aria2" }))
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Deleting {name} failed: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Takes files out of a game (an extra turned off): stops them, deletes their downloads and
    /// remembers them as skipped, so they can be added again later.
    /// </summary>
    public Task RemoveFilesAsync(int id, IReadOnlyList<string> urls) =>
        Do(async () =>
        {
            if (_games.Find(g => g.Id == id) is not { } game)
                return;
            var drop = urls.ToHashSet(StringComparer.Ordinal);
            var jobs = game.Jobs.Where(j => drop.Contains(j.Url)).ToList();
            foreach (var job in jobs.Where(j => !j.State.Terminal))
                await StopAsync(job);
            game.Jobs.RemoveAll(jobs.Contains);
            game.Skipped = [.. game.Skipped.Union(urls, StringComparer.Ordinal)];
            DeleteDownloads(game.Batch.Folder, jobs);
            Log.Info($"Removed {jobs.Count} file(s) from {game.Batch.Name}");
        });

    /// <summary>
    /// Changes a game's options (name, extract, program). The folder never moves.
    /// </summary>
    public Task UpdateGameAsync(int id, Func<Batch, Batch> change) =>
        OnGame(id, g => g.Batch = change(g.Batch));

    /// <summary>
    /// Extracts a game's archives now, after any extraction already running. Doesn't run the program.
    /// </summary>
    public Task ExtractNowAsync(int id) => OnGame(id, g => ExtractLater(g, runHook: false));

    public Task RunHookNowAsync(int id) => OnGame(id, g => StartHook(g.Batch, "off"));

    private Task OnGame(int id, Action<Game> act) =>
        Do(() =>
        {
            if (_games.Find(g => g.Id == id) is { } game)
                act(game);
            return Task.CompletedTask;
        });

    // ------------------------------------------------------------------ engine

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
            Notice?.Invoke(NoticeKind.Info, note);
        }
        await aria2.StartAsync(_life.Token);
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
        // Resolvers stop first so nothing new reaches aria2. aria2's graceful shutdown writes the .aria2 resume files.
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
    /// Hands idle resolvers work: re-resolves first (they already hold a slot), then fresh files while
    /// a slot is free, which paces resolving to just ahead of the downloads.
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

    /// <summary>
    /// Lets go of a job's aria2 download; partial files stay for a resume.
    /// </summary>
    private static async Task DropAsync(Engine e, Job job, string gid)
    {
        e.Stall.Forget(gid);
        job.Speed = 0;
        await e.Aria2.RemoveAsync(gid);
    }

    /// <summary>
    /// Drops the download and queues the job for a fresh link, which resumes from the partial file.
    /// </summary>
    private static async Task SwapAsync(Engine e, Job job, string gid, string note)
    {
        await DropAsync(e, job, gid);
        job.State = new Resolving(note, Again: true, Busy: false);
    }

    // ------------------------------------------------------------------ poll

    private async Task PollAsync()
    {
        if (_engine is { } e)
            await PollAria2Async(e);
        SettleGames();
        if (_engine is not null && Jobs.All(j => j.State.Terminal))
            await StopEngineAsync();
    }

    private async Task PollAria2Async(Engine e)
    {
        var polled = Jobs.Select(j => (Job: j, Gid: (j.State as InAria2)?.Gid))
            .Where(p => p.Gid is not null)
            .Select(p => (p.Job, Gid: p.Gid!))
            .ToList();
        Aria2Status?[] statuses;
        try
        {
            statuses = await e.Aria2.StatusManyAsync([.. polled.Select(p => p.Gid)]);
        }
        catch (Exception ex) when (Aria2.IsRpcFailure(ex))
        {
            return;
        }
        List<(Job Job, string Gid)> active = [];
        foreach (var ((job, gid), st) in polled.Zip(statuses))
        {
            if (st is null)
                continue;
            if (st.Status == "active")
                active.Add((job, gid));
            await ApplyAsync(e, job, gid, st);
        }
        _settings.PeakSpeedBps = Math.Max(_settings.PeakSpeedBps, Jobs.Sum(j => j.Speed));
        await SwapSlowestAsync(e, active);
    }

    private async Task ApplyAsync(Engine e, Job job, string gid, Aria2Status st)
    {
        (job.Total, job.Completed, job.Speed) = (st.Total, st.Completed, st.Speed);
        switch (st.Status)
        {
            case "active":
                job.State = new Downloading(gid, "");
                e.Stall.Record(gid, st.Completed, Now);
                break;
            case "paused":
                job.State = new Paused(gid);
                e.Stall.Forget(gid);
                break;
            case "waiting":
                job.State = new Downloading(gid, "Waiting");
                break;
            case "complete":
                await DropAsync(e, job, gid);
                job.State = new Done();
                job.Completed = job.Total;
                break;
            // Signed links go stale and CDN edges drop: a fresh link resumes from the partial file.
            case "error" when job.Retries < MaxDownloadRetries:
                job.Retries++;
                Log.Warn(
                    $"Download failed ({st.Error ?? "unknown"}), retry {job.Retries}/{MaxDownloadRetries}: {job.FileName}"
                );
                await SwapAsync(e, job, gid, $"Retrying ({job.Retries}/{MaxDownloadRetries})…");
                break;
            case "error":
                await DropAsync(e, job, gid);
                Fail(job, new(st.Error ?? "aria2 reported an error"));
                break;
        }
    }

    /// <summary>
    /// Swaps the slowest badly-underperforming file for a fresh link, at most one every 15 s.
    /// </summary>
    private async Task SwapSlowestAsync(Engine e, List<(Job Job, string Gid)> active)
    {
        if (!_settings.AutoReresolve || active.Count == 0 || Now - _lastSwapAt <= 15)
            return;
        var swaps = active.ToDictionary(a => a.Gid, a => a.Job.Swaps, StringComparer.Ordinal);
        if (
            e.Stall.Stalled(swaps.Keys, swaps, _settings.StallThresholdMbps * 1_048_576)
            is not { } hit
        )
            return;
        var slow = active.First(a => a.Gid == hit.Gid).Job;
        _lastSwapAt = Now;
        slow.Swaps++;
        await SwapAsync(e, slow, hit.Gid, $"Slow ({Format.Speed(hit.Bps)}), swapping server…");
    }

    // ------------------------------------------------------------------ finished games

    /// <summary>
    /// Hands each fully finished game to the extractor once.
    /// </summary>
    private void SettleGames()
    {
        foreach (var game in _games.Where(g => !g.Settled && g.Jobs.All(j => j.State.Terminal)))
        {
            game.Settled = true;
            var done = game.Jobs.Count(j => j.State is Done);
            var failed = game.Jobs.Count(j => j.State is Failed);
            if (done == 0 || game.Jobs.Any(j => j.State is Stopped))
                continue;
            Log.Info($"Batch {game.Batch.Name} finished: {done} ok, {failed} failed");
            var extract = game.Batch.AutoExtract && Extractor.FindTool() is not null;
            Notice?.Invoke(
                failed == 0 ? NoticeKind.Success : NoticeKind.Info,
                failed == 0
                    ? $"{game.Batch.Name}: all {done} files downloaded{(extract ? ". Extracting now…" : ".")}"
                    : $"{game.Batch.Name}: {done} downloaded, {failed} failed. Retry the failed ones."
            );
            if (extract)
                ExtractLater(game, runHook: failed == 0);
            else if (failed == 0)
                StartHook(game.Batch, "off");
        }
    }

    private void ExtractLater(Game game, bool runHook) =>
        _extracting = _extracting
            .ContinueWith(_ => ExtractAsync(game, runHook), TaskScheduler.Default)
            .Unwrap();

    /// <summary>
    /// Off the loop: extraction takes minutes. Game state is read and written through the loop.
    /// </summary>
    private async Task ExtractAsync(Game game, bool runHook)
    {
        if (Extractor.FindTool() is not { } tool)
            return;
        var sets = Extractor.FirstVolumes(game.Batch.Folder);
        int ok = 0;
        int fail = 0;
        foreach (var (i, set) in sets.Index())
        {
            var (removed, batch) = await Ask(() => (game.Removed, game.Batch));
            if (removed)
                return;
            var prefix = $"Extracting [{i + 1}/{sets.Count}] {Path.GetFileName(set)}";
            SetExtractStatus(game, prefix);
            try
            {
                await Extractor.ExtractAsync(
                    tool,
                    set,
                    batch.Folder,
                    pct => SetExtractStatus(game, $"{prefix} · {pct}%"),
                    _life.Token
                );
                ok++;
                if (batch.DeleteAfter)
                    Extractor.DeleteSet(set);
            }
            catch (IOException e)
            {
                fail++;
                Log.Error($"Extract failed for {Path.GetFileName(set)}", e);
            }
        }
        var (gone, last) = await Ask(() => (game.Removed, game.Batch));
        Log.Info($"Extraction of {last.Name}: {ok} ok, {fail} failed");
        SetExtractStatus(
            game,
            fail == 0 ? "Extracted, ready to install" : $"Extracted {ok} set(s), {fail} failed"
        );
        Notice?.Invoke(
            fail == 0 ? NoticeKind.Success : NoticeKind.Error,
            fail == 0
                ? $"{last.Name}: extracted and ready to install."
                : $"{last.Name}: {fail} archive set(s) failed to extract. You can extract the .rar files by hand."
        );
        if (runHook && !gone)
            StartHook(last, fail == 0 ? "ok" : "failed");
    }

    private void SetExtractStatus(Game game, string status) =>
        Post(() =>
        {
            game.ExtractStatus = status;
            return Task.CompletedTask;
        });

    private void StartHook(Batch batch, string unzip)
    {
        if (batch.Hook is { } path)
            Hook.Start(batch, path, unzip, (kind, text) => Notice?.Invoke(kind, text));
    }

    // ------------------------------------------------------------------ saved queue

    private List<QueueStore.BatchRecord> Records() =>
        [
            .. _games.Select(g => new QueueStore.BatchRecord(
                g.Batch.Name,
                g.Batch.Folder,
                g.Batch.AutoExtract,
                g.Batch.DeleteAfter,
                g.Settled,
                g.ExtractStatus,
                [
                    .. g.Jobs.Select(j => new QueueStore.JobRecord(
                        j.Url,
                        j.FileName,
                        j.State is Done,
                        j.Total
                    )),
                ],
                g.Batch.Hook,
                g.Batch.HookWindow,
                g.Skipped
            )),
        ];

    private void SaveIfChanged()
    {
        var json = QueueStore.Serialize(Records());
        if (json == _savedJson)
            return;
        _savedJson = json;
        QueueStore.Write(json);
    }

    private int Restore()
    {
        foreach (var b in QueueStore.Load())
        {
            var game = new Game(
                ++_nextId,
                new(b.Name, b.Folder, b.AutoExtract, b.DeleteAfter, b.Hook, b.HookWindow)
            )
            {
                Settled = b.Settled,
                ExtractStatus = b.ExtractStatus,
                Skipped = b.Skipped ?? [],
            };
            foreach (var r in b.Jobs)
            {
                game.Jobs.Add(
                    new(++_nextId, game, r.Url, r.FileName)
                    {
                        Total = r.Total,
                        Completed = r.Done ? r.Total : 0,
                        State = r.Done ? new Done() : new Stopped("Stopped"),
                    }
                );
            }
            _games.Add(game);
        }
        var unfinished = Jobs.Count(j => j.State is Stopped);
        if (_games.Count > 0)
            Log.Info($"Restored {Jobs.Count()} file(s), {unfinished} unfinished");
        return unfinished;
    }
}
