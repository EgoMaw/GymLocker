using GymLocker.Core;
using GymLocker.Core.Browser;

namespace GymLocker.Tests;

/// <summary>
/// The browser check decides whether a user's Camoufox is accepted, flagged or refused.
/// </summary>
public class BrowserSetupTests
{
    private static string FakeBrowser(string? versionJson, string versionOutput = "exit 1")
    {
        var dir = TestEnv.NewDir();
        TestEnv.Script(Path.Combine(dir, "camoufox-bin"), versionOutput);
        if (versionJson is not null)
            File.WriteAllText(Path.Combine(dir, "version.json"), versionJson);
        return dir;
    }

    private static readonly string PinnedVersionJson = $$"""
        {"version":"{{BrowserSetup.Version.Split('-', 2)[
            0
        ]}}","build":"{{BrowserSetup.Version.Split('-', 2)[1]}}"}
        """;

    [LinuxFact]
    public async Task PinnedVersionFromVersionJsonIsReady()
    {
        var dir = FakeBrowser(PinnedVersionJson);
        var check = await BrowserSetup.CheckAsync(Path.Combine(dir, "camoufox-bin"), default);
        var found = Assert.IsType<BrowserCheck.Found>(check);
        Assert.Equal((BrowserSetup.Version, true), (found.Version, found.Tested));
    }

    [LinuxFact]
    public async Task PickingTheFolderFindsTheBinaryInside()
    {
        var dir = FakeBrowser(PinnedVersionJson);
        var check = await BrowserSetup.CheckAsync(dir, default);
        var found = Assert.IsType<BrowserCheck.Found>(check);
        Assert.Equal(Path.Combine(dir, "camoufox-bin"), found.Executable);
    }

    [LinuxFact]
    public async Task OtherVersionIsUsableButUntested()
    {
        var dir = FakeBrowser("""{"version":"159.0","build":"beta.1"}""");
        var check = await BrowserSetup.CheckAsync(dir, default);
        var found = Assert.IsType<BrowserCheck.Found>(check);
        Assert.Equal(("159.0-beta.1", false), (found.Version, found.Tested));
    }

    [LinuxFact]
    public async Task WithoutVersionJsonTheBinaryIsAsked()
    {
        var dir = FakeBrowser(null, "echo 'Camoufox Camoufox 156.0.1-beta.36'");
        var check = await BrowserSetup.CheckAsync(dir, default);
        Assert.True(Assert.IsType<BrowserCheck.Found>(check).Tested);
    }

    [LinuxFact]
    public async Task SomethingThatIsNotCamoufoxIsRefused()
    {
        var dir = FakeBrowser(null, "echo hello");
        var check = await BrowserSetup.CheckAsync(dir, default);
        Assert.IsType<BrowserCheck.Missing>(check);
    }

    [Fact]
    public async Task AMissingPickIsRefusedWithItsPath()
    {
        var gone = Path.Combine(TestEnv.NewDir(), "camoufox-bin");
        var check = await BrowserSetup.CheckAsync(gone, default);
        Assert.IsType<BrowserCheck.Missing>(check);
        Assert.Contains(gone, check.Message, StringComparison.Ordinal);
    }

    [LinuxFact]
    public async Task ANonExecutableFileIsRefused()
    {
        var file = Path.Combine(TestEnv.NewDir(), "camoufox-bin");
        File.WriteAllText(file, "not a program");
        var check = await BrowserSetup.CheckAsync(file, default);
        Assert.IsType<BrowserCheck.Missing>(check);
    }

    [LinuxFact]
    public async Task AnOlderTestedInstallStillWorksAfterABump()
    {
        var old = BrowserSetup.Tested[^1];
        var dir = Path.Combine(AppInfo.DataDir, "camoufox", old);
        Directory.CreateDirectory(dir);
        TestEnv.Script(Path.Combine(dir, "camoufox-bin"), "exit 1");
        File.WriteAllText(Path.Combine(dir, ".installed"), old);
        try
        {
            var check = await BrowserSetup.CheckAsync(null, default);
            var found = Assert.IsType<BrowserCheck.Found>(check);
            Assert.Equal((old, true), (found.Version, found.Tested));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
