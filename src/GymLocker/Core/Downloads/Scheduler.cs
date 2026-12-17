using System.Diagnostics;
using System.Threading.Channels;
using GymLocker.Core.Browser;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.Core.Downloads;

/// <summary>
/// Actor: one loop owns all state; commands, the 500 ms aria2 poll and resolver results run there one at a time, so no locks.
/// Resolving and extracting run off the loop and post results back. The engine (aria2 + resolvers) lives while files remain.
/// </summary>
public sealed partial class Scheduler : IAsyncDisposable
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
    private Game? _extractingGame;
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

    /// <summary>Raised on the loop after every step; a new listener gets the current list at once.</summary>
    public event Action<Snapshot>? Changed
    {
        add
        {
            _changed += value;
            Post(() => Task.CompletedTask);
        }
        remove => _changed -= value;
    }

    public event Action<Notice>? Notice;

    /// <summary>Files from the saved queue that were unfinished when the app last closed.</summary>
    public int RestoredUnfinished { get; }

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
        public bool ExtractPending;
        public string? ExtractStatus;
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
                    _extractingGame?.Batch.Name,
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
        // Lets a cut-off extraction post the stopped status before the loop ends.
        await _extracting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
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
}
