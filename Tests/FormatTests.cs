using GymLocker.Core;

namespace GymLocker.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(59, "0:59")]
    [InlineData(3725, "1:02:05")]
    [InlineData(0, "--:--")]
    public void Eta(double s, string expected) => Assert.Equal(expected, Format.Eta(s));
}
