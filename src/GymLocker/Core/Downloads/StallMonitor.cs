namespace GymLocker.Core.Downloads;

/// <summary>
/// Flags a download running far slower than its peers, so it can get a fresh link
/// (fuckingfast has fast and slow CDN edges). Deliberately conservative: it only acts when
/// a clearly healthy peer proves the line can do better.
/// </summary>
internal sealed class StallMonitor
{
    private const double WindowS = 45;
    private const double MinActiveS = 40;
    private const double RelativeFloor = 0.30;
    public const int MaxReresolves = 3;

    private readonly Dictionary<string, Queue<(double T, long Bytes)>> _samples = new(
        StringComparer.Ordinal
    );

    public void Record(string gid, long completed, double now)
    {
        if (!_samples.TryGetValue(gid, out var buf))
            _samples[gid] = buf = new();
        buf.Enqueue((now, completed));
        while (now - buf.Peek().T > WindowS)
            buf.Dequeue();
    }

    public void Forget(string gid) => _samples.Remove(gid);

    /// <summary>
    /// Average speed over the window, or null until the file has run <see cref="MinActiveS"/>
    /// seconds (start-up is always slow).
    /// </summary>
    private double? SteadySpeed(string gid)
    {
        if (!_samples.TryGetValue(gid, out var buf))
            return null;
        var (t0, b0) = buf.Peek();
        var (t1, b1) = buf.Last();
        var elapsed = t1 - t0;
        return elapsed < MinActiveS ? null : (b1 - b0) / elapsed;
    }

    /// <summary>
    /// The slowest active gid worth swapping and its average speed, or null. Only files under
    /// <paramref name="floorBps"/> count as slow.
    /// </summary>
    public (string Gid, double Bps)? Stalled(
        IEnumerable<string> activeGids,
        IReadOnlyDictionary<string, int> swaps,
        double floorBps
    )
    {
        var speeds = activeGids
            .SelectMany(g =>
                SteadySpeed(g) is { } v ? [(g, v)] : Array.Empty<(string g, double v)>()
            )
            .ToList();
        if (speeds.Count < 2)
            return null;
        var peak = speeds.Max(x => x.v);
        if (peak < floorBps * 2)
            return null;
        var worst = speeds
            .Where(x =>
                swaps.GetValueOrDefault(x.g) < MaxReresolves
                && x.v < floorBps
                && x.v < peak * RelativeFloor
            )
            .OrderBy(x => x.v)
            .ToList();
        return worst.Count == 0 ? null : (worst[0].g, worst[0].v);
    }
}
