using GymLocker.Core;

namespace GymLocker.Tests;

public class LinksTests
{
    [Fact]
    public void ParseLinksKeepsFileLinksAndCountsJunk()
    {
        var (links, skipped) = Links.ParseLinks(
            "https://fuckingfast.co/abc123#Game.part01.rar extra\n# comment\n\nhttps://example.com/x\n  https://fuckingfast.co/def456  "
        );
        Assert.Equal(
            ["https://fuckingfast.co/abc123#Game.part01.rar", "https://fuckingfast.co/def456"],
            links
        );
        Assert.Equal(1, skipped);
    }

    [Theory]
    [InlineData("https://fitgirl-repacks.site/elden-ring/", true)]
    [InlineData("https://www.fitgirl-repacks.site/elden-ring/", true)]
    [InlineData("https://fitgirl-repacks.site.evil.example/x", false)]
    [InlineData("https://evil.example/fitgirl-repacks.site", false)]
    [InlineData("https://fuckingfast.co/abc", false)]
    public void OnlyFitGirlPagesAreScraped(string url, bool ok) =>
        Assert.Equal(ok, Links.IsFitGirlPage(url));

    [Fact]
    public void FolderNameIsTheSharedPrefixWithoutPartSuffix()
    {
        string[] names =
        [
            "Game_--_.part01.rar",
            "Game_--_.part02.rar",
        ];
        Assert.Equal("Game", Links.CommonFolderName(names, "fb"));
    }

    [Fact]
    public void SingleFileFolderDropsArchiveSuffix() =>
        Assert.Equal("Game", Links.CommonFolderName(["Game.part1.rar"], "fb"));

    [Fact]
    public void FolderFallsBackToFirstIdWhenNoFragments() =>
        Assert.Equal(
            "fitgirl_abc",
            Links.BatchFolderName(
                ["https://fuckingfast.co/abc", "https://fuckingfast.co/def"],
                null
            )
        );

    [Fact]
    public void FolderOverrideIsSanitised() =>
        Assert.Equal("My_Game", Links.BatchFolderName(["https://fuckingfast.co/abc"], " My/Game "));

    [Fact]
    public void SortKeepsArchiveSetsTogetherInPartOrder()
    {
        string[] urls =
        [
            "https://fuckingfast.co/a#Game.part10.rar",
            "https://fuckingfast.co/b#Bonus.part01.rar",
            "https://fuckingfast.co/c#Game.part2.rar",
            "https://fuckingfast.co/d#Game.part01.rar",
        ];
        Assert.Equal(["b", "d", "c", "a"], Links.SortByPart(urls).Select(Links.FileId));
    }

    [Theory]
    [InlineData("ELDEN_RING.part001.rar", "ELDEN_RING.part001.rar")]
    [InlineData("fuckingfast", "Game.part01.rar")]
    [InlineData("", "Game.part01.rar")]
    public void FileNamePrefersPageTitle(string title, string expected) =>
        Assert.Equal(
            expected,
            Links.PickFileName("https://fuckingfast.co/abc#Game.part01.rar", title)
        );

    [Fact]
    public void FileNameFallsBackToId() =>
        Assert.Equal("abc.bin", Links.PickFileName("https://fuckingfast.co/abc", null));

    [Fact]
    public void GameTitleSkipsBonusSets() =>
        Assert.Equal(
            "ELDEN RING SotE",
            Links.GameTitleFromLinks([
                "https://fuckingfast.co/a#fg-optional-bonus.part1.rar",
                "https://fuckingfast.co/b#ELDEN_RING_SotE_--_.part001.rar",
            ])
        );

    [Fact]
    public void TitleLosesSiteSuffix() =>
        Assert.Equal("Hades II", Links.CleanTitle("Hades II – FitGirl Repacks"));
}

public class ScraperTests
{
    [Fact]
    public void ParseDedupesByIdSortsAndReadsTitle()
    {
        const string html = """
            <title>ignored</title>
            <h1 class="entry-title">Some Game &#8211; FitGirl Repacks</h1>
            <a href="https://fuckingfast.co/bbb#G.part02.rar">2</a>
            <a href="https://fuckingfast.co/aaa#G.part01.rar">1</a>
            <a href="https://fuckingfast.co/bbb#G.part02.rar">dup</a>
            <a href="https://other.site/x">no</a>
            """;
        var r = Scraper.Parse(html);
        Assert.Equal(
            ["https://fuckingfast.co/aaa#G.part01.rar", "https://fuckingfast.co/bbb#G.part02.rar"],
            r.Links
        );
        Assert.Equal("Some Game", r.Title);
    }
}

public class StallMonitorTests
{
    private const double Mb = 1_048_576;

    private static StallMonitor Feed(params (string Gid, double Bps)[] files)
    {
        var m = new StallMonitor(1 * Mb);
        for (var t = 0; t <= 44; t += 4)
            foreach (var (gid, bps) in files)
                m.Record(gid, (long)(bps * t), t);
        return m;
    }

    [Fact]
    public void FlagsSlowFileWhenAPeerIsFast()
    {
        var m = Feed(("fast", 10 * Mb), ("slow", 0.1 * Mb));
        Assert.Equal("slow", m.Stalled(["fast", "slow"], new Dictionary<string, int>())?.Gid);
    }

    [Fact]
    public void LeavesEverythingAloneWhenAllAreSlow()
    {
        var m = Feed(("a", 0.5 * Mb), ("b", 0.1 * Mb));
        Assert.Null(m.Stalled(["a", "b"], new Dictionary<string, int>()));
    }

    [Fact]
    public void StopsSwappingAfterTheCap()
    {
        var m = Feed(("fast", 10 * Mb), ("slow", 0.1 * Mb));
        Assert.Null(
            m.Stalled(
                ["fast", "slow"],
                new Dictionary<string, int> { ["slow"] = StallMonitor.MaxReresolves }
            )
        );
    }

    [Fact]
    public void NeedsFortySecondsOfSamples()
    {
        var m = new StallMonitor(Mb);
        for (var t = 0; t <= 20; t += 4)
        {
            m.Record("fast", (long)(10 * Mb * t), t);
            m.Record("slow", 1000 * t, t);
        }
        Assert.Null(m.Stalled(["fast", "slow"], new Dictionary<string, int>()));
    }
}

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

public class ExtractorTests
{
    [Fact]
    public void FirstVolumesFindsEachSetOnce()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            foreach (
                var f in new[]
                {
                    "G.part01.rar",
                    "G.part02.rar",
                    "B.part001.rar",
                    "B.part002.rar",
                    "single.rar",
                    "x.txt",
                }
            )
                File.WriteAllText(Path.Combine(dir, f), "");
            Assert.Equal(
                ["B.part001.rar", "G.part01.rar", "single.rar"],
                Extractor.FirstVolumes(dir).Select(Path.GetFileName)
            );

            Extractor.DeleteSet(Path.Combine(dir, "G.part01.rar"));
            Assert.Equal(
                ["B.part001.rar", "B.part002.rar", "single.rar", "x.txt"],
                Directory.GetFiles(dir).Select(Path.GetFileName).Order()
            );
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class FormatTests
{
    [Theory]
    [InlineData(59, "0:59")]
    [InlineData(3725, "1:02:05")]
    [InlineData(0, "--:--")]
    public void Eta(double s, string expected) => Assert.Equal(expected, Format.Eta(s));
}

/// <summary>
/// DESIGN.md › Copy, as checks: no hard-coded app name in user-facing text, no retired wording.
/// </summary>
public partial class CopyRulesTests
{
    private static readonly string Src = Path.Combine(RepoRoot(), "src", "GymLocker");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GymLocker.slnx")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new DirectoryNotFoundException(
                "GymLocker.slnx not found above the test output"
            );
    }

    private static IEnumerable<string> SourceFiles(string pattern) =>
        Directory
            .EnumerateFiles(Src, pattern, SearchOption.AllDirectories)
            .Where(f =>
                !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
            );

    // Text="…", Title="…", ToolTip.Tip="…", Content="…", PlaceholderText="…"
    [System.Text.RegularExpressions.GeneratedRegex(
        """(?:Text|Title|Tip|Content|PlaceholderText)="([^"{]*)"""
    )]
    private static partial System.Text.RegularExpressions.Regex AxamlText();

    // A quoted literal containing the name, but not a URL (the repo URL is not user-facing text).
    [System.Text.RegularExpressions.GeneratedRegex(
        """"(?<!using |namespace )"(?![a-z]+://)[^"\n]*GymLocker[^"\n]*""""
    )]
    private static partial System.Text.RegularExpressions.Regex CsLiteralWithName();

    [Fact]
    public void UserFacingTextNeverHardCodesTheAppName()
    {
        var hits = SourceFiles("*.axaml")
            .SelectMany(f =>
                AxamlText()
                    .Matches(File.ReadAllText(f))
                    .Where(m => m.Groups[1].Value.Contains("GymLocker", StringComparison.Ordinal))
                    .Select(m => $"{Path.GetFileName(f)}: {m.Value}")
            )
            .Concat(
                SourceFiles("*.cs")
                    .SelectMany(f =>
                        File.ReadLines(f)
                            .Where(l =>
                                !l.TrimStart().StartsWith("using ", StringComparison.Ordinal)
                                && !l.TrimStart().StartsWith("namespace ", StringComparison.Ordinal)
                                && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)
                                && CsLiteralWithName().IsMatch(l)
                            )
                            .Select(l => $"{Path.GetFileName(f)}: {l.Trim()}")
                    )
            )
            .ToList();
        Assert.True(
            hits.Count == 0,
            "Use AppInfo.Name / {Binding AppName}:\n" + string.Join('\n', hits)
        );
    }

    [Fact]
    public void ResolversAreNeverCalledPreparers()
    {
        var hits = SourceFiles("*.axaml")
            .Concat(SourceFiles("*.cs"))
            .Where(f =>
                File.ReadAllText(f).Contains("preparer", StringComparison.OrdinalIgnoreCase)
            )
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(hits.Count == 0, "Say 'link resolvers':\n" + string.Join('\n', hits));
    }
}
