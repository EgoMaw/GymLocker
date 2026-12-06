using GymLocker.Core;

namespace GymLocker.Tests;

public class SysInfoTests
{
    [Fact]
    public void LowRamCapsWorkersWithNote()
    {
        var (n, note) = SysInfo.SafeResolverWorkers(4, 3072 + 600 * 2);
        Assert.Equal(2, n);
        Assert.NotNull(note);
    }

    [Fact]
    public void PlentyOfRamKeepsTheRequestedWorkers() =>
        Assert.Equal((4, (string?)null), SysInfo.SafeResolverWorkers(4, 64_000));
}
