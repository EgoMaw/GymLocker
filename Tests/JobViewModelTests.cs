using GymLocker.Core.Downloads;
using GymLocker.ViewModels;

namespace GymLocker.Tests;

/// <summary>
/// What one Active-tab row shows for each state of a file.
/// </summary>
public class JobViewModelTests
{
    private const string Name = "ELDEN_RING_SotE_--_.part012.rar";

    private static JobViewModel Row(JobState state, long total, long done, long speed)
    {
        var row = new JobViewModel(1);
        row.Update(
            new JobView(1, "https://fuckingfast.co/a", Name, state, total, done, speed),
            "ELDEN RING"
        );
        return row;
    }

    [Fact]
    public void ShowsOnlyThePartOfALongFileName() =>
        Assert.Equal("part012.rar", Row(new JobState.Downloading("g", ""), 0, 0, 0).ShortName);

    [Theory]
    [InlineData("fg-selective-english-vo.bin.part2.rar", "English voices · part2.rar")]
    [InlineData("fg-optional-credits.bin", "Credits")]
    public void NamesAnExtrasPartsAfterTheExtra(string file, string shown)
    {
        var row = new JobViewModel(1);
        row.Update(
            new JobView(
                1,
                $"https://fuckingfast.co/a#{file}",
                file,
                new JobState.Queued(),
                0,
                0,
                0
            ),
            "G"
        );
        Assert.Equal(shown, row.ShortName);
    }

    [Fact]
    public void GettingALinkShowsNoPercentOrRate()
    {
        var row = Row(new JobState.Resolving("Resolving…", false, true), 0, 0, 0);
        Assert.Equal("–", row.Percent);
        Assert.Equal("", row.RateText);
        Assert.True(row.IsResolving);
    }

    [Fact]
    public void DownloadingShowsPercentSizeAndTimeLeft()
    {
        var row = Row(new JobState.Downloading("g", ""), 1000, 500, 100);
        Assert.Equal("50%", row.Percent);
        Assert.Contains("/", row.SizeText, StringComparison.Ordinal);
        Assert.EndsWith("0:05 left", row.RateText, StringComparison.Ordinal);
    }

    [Fact]
    public void PausedKeepsProgressButDropsTheRate()
    {
        var row = Row(new JobState.Paused("g"), 1000, 500, 0);
        Assert.Equal("50%", row.Percent);
        Assert.Equal("", row.RateText);
        Assert.True(row.CanResume);
    }
}
