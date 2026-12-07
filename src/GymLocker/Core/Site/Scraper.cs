using System.Net;
using System.Text.RegularExpressions;
using GymLocker.Core.Downloads;

namespace GymLocker.Core.Site;

public sealed record ScrapeResult(IReadOnlyList<string> Links, string? Title);

/// <summary>
/// FitGirl repack page → its fuckingfast links, over plain HTTP.
/// </summary>
public static partial class Scraper
{
    [GeneratedRegex(
        @"href\s*=\s*[""'](?<v>https?://[^""']*)[""']",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture
    )]
    private static partial Regex Href();

    [GeneratedRegex(
        @"<h1[^>]*class=""[^""]*entry-title[^""]*""[^>]*>(?<v>.*?)</h1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.ExplicitCapture
    )]
    private static partial Regex H1();

    [GeneratedRegex(
        @"<title>(?<v>.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.ExplicitCapture
    )]
    private static partial Regex TitleTag();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static Scraper() => Http.DefaultRequestHeaders.UserAgent.ParseAdd(Aria2.UserAgent);

    public static async Task<ScrapeResult> FetchAsync(string pageUrl, CancellationToken ct)
    {
        if (!Links.IsFitGirlPage(pageUrl))
            throw new ArgumentException("Not a FitGirl game page URL", nameof(pageUrl));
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
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var links = new List<string>();
        foreach (Match m in Href().Matches(html))
        {
            var href = WebUtility.HtmlDecode(m.Groups["v"].Value);
            if (Links.IsFileLink(href) && seen.Add(href.Split('#', 2)[0]))
                links.Add(href);
        }
        var h1 = H1().Match(html);
        var raw = (h1.Success ? h1 : TitleTag().Match(html)).Groups["v"].Value;
        var title = Links.CleanTitle(WebUtility.HtmlDecode(Tags().Replace(raw, "")));
        return new(Links.SortByPart(links), title);
    }
}
