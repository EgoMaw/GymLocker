using System.Diagnostics;
using System.Threading.Channels;
using GymLocker.Core.Browser;

namespace GymLocker.Core.Downloads;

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

    private sealed class Engine(Aria2 aria2, ResolverPool pool, int permits) : IDisposable
    {
        public readonly Aria2 Aria2 = aria2;
        public readonly ResolverPool Pool = pool;
        public readonly SemaphoreSlim Permits = new(permits, permits);
        public readonly Channel<Job> Fresh = Channel.CreateUnbounded<Job>();
        public readonly Channel<Job> Reresolve = Channel.CreateUnbounded<Job>();
        public readonly CancellationTokenSource Stop = new();
        public readonly StallMonitor Stall = new();
        public List<Task> Workers = [];

        public void Dispose()
        {
            Permits.Dispose();
            Stop.Dispose();
        }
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
