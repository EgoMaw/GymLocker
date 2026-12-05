using GymLocker.Core;

namespace GymLocker.Tests;

public class SysInfoTests
{
    [Fact]
    public void LowRamCapsWorkersWithNote()
    {
        var (n, note) = SysInfo.SafeResolverWorkers(4, 100, 3072 + 900 * 2);
        Assert.Equal(2, n);
        Assert.NotNull(note);
    }

    [Fact]
    public void NeverMoreWorkersThanJobs() =>
        Assert.Equal((1, (string?)null), SysInfo.SafeResolverWorkers(4, 1, 64_000));
}
