using GymLocker.Core.Site;

namespace GymLocker.Tests;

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
