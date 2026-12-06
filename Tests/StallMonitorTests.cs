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
}
