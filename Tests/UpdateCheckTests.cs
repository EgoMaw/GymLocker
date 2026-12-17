using GymLocker.Core;

namespace GymLocker.Tests;

public class UpdateCheckTests
{
    [Fact]
    public void ReleaseNotesLoseTheirMarkdownAndTheDownloadsSection()
    {
        var notes = UpdateCheck.CleanNotes(
            "## New\r\n- **Tray icon:** per game status.\r\n\r\n- Run `GymLocker` twice.\r\n"
                + "## Fixes\r\nQuitting asks first.\r\n"
                + "## Downloads\r\n- **Linux:** `GymLocker-v0.4.0-linux-x64.tar.gz`\r\n"
        );

        Assert.Equal(
            [
                new("New", "•  Tray icon: per game status.\n•  Run GymLocker twice."),
                new("Fixes", "Quitting asks first."),
            ],
            notes
        );
    }

    [Fact]
    public void AReleaseWithoutNotesHasNoSections() => Assert.Empty(UpdateCheck.CleanNotes(null));
}
