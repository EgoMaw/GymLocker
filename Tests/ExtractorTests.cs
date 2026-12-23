using GymLocker.Core.Unpack;

namespace GymLocker.Tests;

public class ExtractorTests
{
    [Fact]
    public void FirstVolumesFindsEachSetOnce()
    {
        var dir = TestEnv.NewDir();
        foreach (
            var f in new[]
            {
                "G.PART01.RAR",
                "G.PART02.RAR",
                "B.part001.rar",
                "B.part002.rar",
                "single.rar",
                "x.txt",
            }
        )
            File.WriteAllText(Path.Combine(dir, f), "");

        Assert.Equal(
            ["B.part001.rar", "G.PART01.RAR", "single.rar"],
            Extractor.FirstVolumes(dir).Select(Path.GetFileName)
        );

        Extractor.DeleteSet(Path.Combine(dir, "G.PART01.RAR"));
        Assert.Equal(
            ["B.part001.rar", "B.part002.rar", "single.rar", "x.txt"],
            Directory.GetFiles(dir).Select(Path.GetFileName).Order()
        );
    }

    /// <summary>
    /// A stand-in unrar that prints progress the way the real one does: backspaces, no newlines.
    /// </summary>
    private static string FakeUnrar(string body) =>
        TestEnv.Script(Path.Combine(TestEnv.NewDir(), "unrar"), body);

    [LinuxFact]
    public async Task OnlyASetThatRepeatsTheGamesFilesIsASecondRepack()
    {
        var dir = TestEnv.NewDir();
        foreach (
            var f in new[]
            {
                "Far_Cry_HD_Textures_--_site_--_.rar",
                "Far_Cry_HV_--_site_--_.part1.rar",
                "Far_Cry_HV_Changed_Setup_Files_Only_--_site_--_.rar",
                "fg-selective-english-vo.bin.rar",
            }
        )
            File.WriteAllText(Path.Combine(dir, f), "");

        foreach (var (name, prefix) in new[] { ("unrar", ""), ("7z", "Path = ") })
        {
            var tool = TestEnv.Script(
                Path.Combine(TestEnv.NewDir(), name),
                $"""
                echo '{prefix}setup.exe'
                case "$*" in
                *selective*) echo '{prefix}fg-selective-english-vo.bin' ;;
                *) echo '{prefix}fg-01.bin' ;;
                esac
                """
            );

            var second = await Extractor.SecondRepacksAsync(
                tool,
                Extractor.FirstVolumes(dir),
                default
            );

            Assert.Equal(["Far_Cry_HD_Textures_--_site_--_.rar"], second.Select(Path.GetFileName));
        }
    }

    [LinuxFact]
    public async Task ProgressWithoutNewlinesStillReachesTheCallback()
    {
        var tool = FakeUnrar(@"printf ' 12%%\b\b\b\b 50%%\b\b\b\b100%%'");
        var seen = new List<int>();

        await Extractor.ExtractAsync(tool, "game.part01.rar", TestEnv.NewDir(), seen.Add, default);

        Assert.Equal([12, 50, 100], seen);
    }

    [LinuxFact]
    public async Task AFailedExtractIsReportedNotSwallowed()
    {
        var tool = FakeUnrar("echo 'CRC failed' >&2; exit 3");
        var e = await Assert.ThrowsAsync<IOException>(() =>
            Extractor.ExtractAsync(tool, "game.part01.rar", TestEnv.NewDir(), null, default)
        );
        Assert.Contains("code 3", e.Message, StringComparison.Ordinal);
    }

    [LinuxFact]
    public async Task QuittingMidExtractStopsTheTool()
    {
        var dir = TestEnv.NewDir();
        var pidFile = Path.Combine(dir, "pid");
        var tool = FakeUnrar($"echo $$ > '{pidFile}'; exec sleep 30");
        using var quit = new CancellationTokenSource();

        var extract = Extractor.ExtractAsync(tool, "game.part01.rar", dir, null, quit.Token);
        while (!File.Exists(pidFile) || new FileInfo(pidFile).Length == 0)
            await Task.Delay(20);
        var pid = File.ReadAllText(pidFile).Trim();
        await quit.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => extract);
        for (var i = 0; i < 100 && Directory.Exists($"/proc/{pid}"); i++)
            await Task.Delay(20);
        Assert.False(Directory.Exists($"/proc/{pid}"));
    }
}
