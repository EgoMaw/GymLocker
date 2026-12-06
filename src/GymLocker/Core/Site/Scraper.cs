using System.Net;
using System.Text.RegularExpressions;
using GymLocker.Core.Downloads;

namespace GymLocker.Core.Site;

public sealed record ScrapeResult(List<string> Links, string? Title);

/// <summary>
/// FitGirl repack page → its fuckingfast links, over plain HTTP.
/// </summary>
public static partial class Scraper
{
    [GeneratedRegex(@"href\s*=\s*[""'](https?://[^""']*)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(
        @"<h1[^>]*class=""[^""]*entry-title[^""]*""[^>]*>(.*?)</h1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline
    )]
    private static partial Regex H1();

    [GeneratedRegex(@"<title>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static Scraper() => Http.DefaultRequestHeaders.UserAgent.ParseAdd(Aria2.UserAgent);

    public static async Task<ScrapeResult> FetchAsync(string pageUrl, CancellationToken ct)
    {
        if (!Links.IsFitGirlPage(pageUrl))
            throw new ArgumentException("Not a FitGirl game page URL");
        var html = await Http.GetStringAsync(pageUrl.Trim(), ct);
        var result = Parse(html);
        if (result.Links.Count == 0)
            throw new InvalidOperationException(
                "No FuckingFast links found on that page. Make sure it's a game repack page (not the homepage or an 'upcoming' post)."
            );
        return result;
    }

    /// <summary>
    /// Unique links (by id, first wins) sorted by archive set and part, plus the game title.
    /// </summary>
    public static ScrapeResult Parse(string html)
    {
        var seen = new HashSet<string>();
        var links = new List<string>();
        foreach (Match m in Href().Matches(html))
        {
            var href = WebUtility.HtmlDecode(m.Groups[1].Value);
            if (Links.IsFileLink(href) && seen.Add(href.Split('#', 2)[0]))
                links.Add(href);
        }
        var h1 = H1().Match(html);
        var raw = h1.Success ? h1.Groups[1].Value : TitleTag().Match(html).Groups[1].Value;
        var title = Links.CleanTitle(WebUtility.HtmlDecode(Tags().Replace(raw, "")));
        return new(Links.SortByPart(links), title);
    }
}
