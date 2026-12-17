using GymLocker.Core.Site;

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
        string[] names = ["Game_--_.part01.rar", "Game_--_.part02.rar"];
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
    public void DotsAsFolderOverrideFallBackToTheLinkName() =>
        Assert.Equal("fitgirl_abc", Links.BatchFolderName(["https://fuckingfast.co/abc"], " .. "));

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

    [Fact]
    public void ExtrasGroupByNameWhateverTheirFileShape()
    {
        string[] names =
        [
            "Game_--_.part1.rar",
            "fg-selective-english-vo.bin.part1.rar",
            "fg-selective-english-vo.bin.part2.rar",
            "fg-optional-bonus-content.part1.rar",
            "fg-optional-credits.bin",
        ];
        var groups = LinkGroups.Group(names.Select((n, i) => $"https://fuckingfast.co/id{i}#{n}"));
        Assert.Equal(
            [
                (LinkKind.Main, "Game", 1),
                (LinkKind.Language, "English voices", 2),
                (LinkKind.Optional, "Bonus content", 1),
                (LinkKind.Optional, "Credits", 1),
            ],
            groups.Select(g => (g.Kind, g.Label, g.Urls.Count))
        );
    }
}
