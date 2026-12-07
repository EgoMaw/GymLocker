using CsCheck;
using GymLocker.Core.Downloads;

namespace GymLocker.Tests;

public class StallMonitorTests
{
    private const double Mb = 1_048_576;

    private static StallMonitor Feed(params (string Gid, double Bps)[] files)
    {
        var m = new StallMonitor();
        for (var t = 0; t <= 44; t += 4)
            foreach (var (gid, bps) in files)
                m.Record(gid, (long)(bps * t), t);
        return m;
    }

    [Fact]
    public void FlagsSlowFileWhenAPeerIsFast()
    {
        var m = Feed(("fast", 10 * Mb), ("slow", 0.1 * Mb));
        Assert.Equal("slow", m.Stalled(["fast", "slow"], new Dictionary<string, int>(), Mb)?.Gid);
    }

    [Fact]
    public void LeavesEverythingAloneWhenAllAreSlow()
    {
        var m = Feed(("a", 0.5 * Mb), ("b", 0.1 * Mb));
        Assert.Null(m.Stalled(["a", "b"], new Dictionary<string, int>(), Mb));
    }

    [Fact]
    public void StopsSwappingAfterTheCap()
    {
        var m = Feed(("fast", 10 * Mb), ("slow", 0.1 * Mb));
        Assert.Null(
            m.Stalled(
                ["fast", "slow"],
                new Dictionary<string, int> { ["slow"] = StallMonitor.MaxReresolves },
                Mb
            )
        );
    }

    [Fact]
    public void NeedsFortySecondsOfSamples()
    {
        var m = new StallMonitor();
        for (var t = 0; t <= 20; t += 4)
        {
            m.Record("fast", (long)(10 * Mb * t), t);
            m.Record("slow", 1000 * t, t);
        }
        Assert.Null(m.Stalled(["fast", "slow"], new Dictionary<string, int>(), Mb));
    }

    // Stalled picks the one file worth a fresh link: the slowest file that has run steadily, is
    // under the floor, and is far behind a peer that proves the line is fine. Decision by EgoMaw
    // (GitHub EgoMaw), 2026-12-06: a file's speed is the bytes it gained over its samples from
    // the last 45 s, counted only once those span 40 s; it is slow below the floor and below 30%
    // of the fastest such file, which must do at least 2x the floor; a file swapped 3 times is
    // left alone; Forget drops every earlier sample. Equal slowest files may be picked in any order.
    // The model below recomputes this from the plan, never from StallMonitor.

    // Files are polled together every Interval s for ticks 0..Ticks. A file starts at tick Start,
    // gains K1 then (after tick Switch) K2 tenths of the floor per second, and is forgotten at
    // tick Forget when it is in range (negative means never).
    private sealed record FileRun(int Start, int Switch, int K1, int K2, int Forget, int Swaps);

    private sealed record History(int Interval, int Ticks, long Floor, FileRun[] Files);

    // Half the speeds sit on an edge: the floor (10), 2x it (20), and 30% of 20 or 30 (6, 9).
    private static readonly Gen<int> GenK = Gen.OneOf(Gen.Int[0, 40], Gen.OneOf(6, 9, 10, 20, 30));

    private static readonly Gen<History> GenHistory =
        from interval in Gen.Int[1, 6]
        from ticks in Gen.Int[1, 40]
        from floor in Gen.Long[1, 100]
        from files in Gen.Select(
            Gen.Int[0, ticks],
            Gen.Int[0, ticks],
            GenK,
            GenK,
            Gen.Int[-ticks, ticks],
            Gen.Int[0, StallMonitor.MaxReresolves + 1],
            (s, w, a, b, f, sw) => new FileRun(s, w, a, b, f, sw)
        ).Array[0, 5]
        select new History(interval, ticks, floor * 10_000, files);

    private static string Gid(int i) => $"f{i}";

    private static long Rate(History h, FileRun f, int tick) =>
        (tick <= f.Switch ? f.K1 : f.K2) * h.Floor / 10;

    private static (string Gid, double Bps)? Drive(History h)
    {
        var m = new StallMonitor();
        var bytes = new long[h.Files.Length];
        for (var tick = 0; tick <= h.Ticks; tick++)
        for (var i = 0; i < h.Files.Length; i++)
        {
            var f = h.Files[i];
            if (tick == f.Forget)
                m.Forget(Gid(i));
            if (tick < f.Start)
                continue;
            if (tick > f.Start)
                bytes[i] += Rate(h, f, tick) * h.Interval;
            m.Record(Gid(i), bytes[i], tick * h.Interval);
        }
        var swaps = h.Files.Select((f, i) => (Gid(i), f.Swaps)).ToDictionary();
        return m.Stalled(h.Files.Select((_, i) => Gid(i)), swaps, h.Floor);
    }

    private static double? ModelSpeed(History h, FileRun f)
    {
        var end = h.Ticks * h.Interval;
        var first = Math.Max(f.Start, f.Forget);
        while (end - first * h.Interval > 45)
            first++;
        var span = end - first * h.Interval;
        if (span < 40)
            return null;
        long gained = 0;
        for (var tick = first + 1; tick <= h.Ticks; tick++)
            gained += Rate(h, f, tick) * h.Interval;
        return gained / (double)span;
    }

    // The allowed answers: every equally slowest eligible file, with its speed; empty means null.
    private static (HashSet<string> Gids, double Bps) Model(History h)
    {
        var steady = h
            .Files.Select((f, i) => (Gid: Gid(i), f.Swaps, Bps: ModelSpeed(h, f)))
            .Where(x => x.Bps is not null)
            .Select(x => (x.Gid, x.Swaps, Bps: x.Bps!.Value))
            .ToList();
        if (steady.Count < 2)
            return ([], 0);
        var peak = steady.Max(x => x.Bps);
        if (peak < h.Floor * 2)
            return ([], 0);
        var slow = steady
            .Where(x => x.Swaps < 3 && x.Bps < h.Floor && x.Bps < peak * 0.30)
            .ToList();
        if (slow.Count == 0)
            return ([], 0);
        var worst = slow.Min(x => x.Bps);
        return (slow.Where(x => x.Bps == worst).Select(x => x.Gid).ToHashSet(), worst);
    }

    [Fact]
    public void FlagsOnlyTheSlowestSteadyFileFarBehindAHealthyPeer() =>
        GenHistory.Sample(
            h =>
            {
                var (gids, bps) = Model(h);
                return Drive(h) is { } got
                    ? gids.Contains(got.Gid) && got.Bps == bps
                    : gids.Count == 0;
            },
            iter: 5_000
        );
}
