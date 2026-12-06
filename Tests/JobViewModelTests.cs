using GymLocker.Core.Downloads;
using GymLocker.ViewModels;

namespace GymLocker.Tests;

/// <summary>
/// What one Active-tab row shows for each state of a file.
/// </summary>
public class JobViewModelTests
{
    private static readonly Batch Game = new("ELDEN RING", "/games/elden", false, false);
    private const string Name = "ELDEN_RING_SotE_--_.part012.rar";

    private static JobViewModel Row(JobState state, long total, long done, long speed)
    {
        var row = new JobViewModel(1);
        row.Update(new JobView(1, Game, Name, state, "status", total, done, speed, null));
        return row;
    }

    [Fact]
    public void ShowsOnlyThePartOfALongFileName() =>
        Assert.Equal("part012.rar", Row(JobState.Downloading, 0, 0, 0).ShortName);

    [Fact]
    public void GettingALinkShowsNoPercentOrRate()
    {
        var row = Row(JobState.Resolving, 0, 0, 0);
        Assert.Equal("–", row.Percent);
        Assert.Equal("", row.RateText);
        Assert.True(row.IsResolving);
    }

    [Fact]
    public void DownloadingShowsPercentSizeAndTimeLeft()
    {
        var row = Row(JobState.Downloading, 1000, 500, 100);
        Assert.Equal("50%", row.Percent);
        Assert.Contains("/", row.SizeText, StringComparison.Ordinal);
        Assert.EndsWith("0:05 left", row.RateText, StringComparison.Ordinal);
    }

    [Fact]
    public void PausedKeepsProgressButDropsTheRate()
    {
        var row = Row(JobState.Paused, 1000, 500, 0);
        Assert.Equal("50%", row.Percent);
        Assert.Equal("", row.RateText);
        Assert.True(row.CanResume);
    }
}
