using System.Text.RegularExpressions;

namespace GymLocker.Core.Site;

/// <summary>
/// URL checks and file/folder naming, ported from FitFast's resolver.py and scraper.py.
/// </summary>
public static partial class Links
{
    [GeneratedRegex(@"^https?://fuckingfast\.co/[a-z0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex FileLink();

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")]
    private static partial Regex InvalidChars();

    [GeneratedRegex(@"\.part(?<n>\d+)\.", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex PartNumber();

    [GeneratedRegex(@"\.part\d+\.(?:rar|r\d+|zip|7z)$", RegexOptions.IgnoreCase)]
    private static partial Regex PartSuffix();

    [GeneratedRegex(@"\.(?:rar|zip|7z)$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveSuffix();

    [GeneratedRegex(@"\.part\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingPart();

    [GeneratedRegex(@"\s+[-–—]\s+FitGirl")]
    private static partial Regex FitGirlSuffix();

    public static bool IsFileLink(string line) => FileLink().IsMatch(line.Trim());

    public static bool IsFitGirlPage(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
        && u.Host is "fitgirl-repacks.site" or "www.fitgirl-repacks.site";

    /// <summary>
    /// Valid file links from pasted text (one per line, `#` lines skipped), plus how many lines were rejected.
    /// </summary>
    public static (List<string> Links, int Skipped) ParseLinks(string text)
    {
        var links = new List<string>();
        var skipped = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (IsFileLink(line))
                links.Add(line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0]);
            else
                skipped++;
        }
        return (links, skipped);
    }

    // Dots go too: "." and ".." would point a game folder at the download root or above it.
    private static string Scrub(string s) => InvalidChars().Replace(s, "_").Trim(' ', '.');

    private static string Sanitize(string name) =>
        Scrub(name) is { Length: > 0 } c ? c : "download.bin";

    /// <summary>Text after <c>#</c>, or null without one.</summary>
    internal static string? Fragment(string url) =>
        url.IndexOf('#') is var h and >= 0 ? url[(h + 1)..] : null;

    private static string? FileNameFromFragment(string url) =>
        Fragment(url) is { Length: > 0 } f ? Sanitize(f) : null;

    /// <summary>
    /// The link's id: <c>https://fuckingfast.co/&lt;id&gt;#name</c> → <c>&lt;id&gt;</c>.
    /// </summary>
    public static string FileId(string url) => url.Split('#', 2)[0].TrimEnd('/').Split('/')[^1];

    /// <summary>
    /// Name for a file before it is resolved: the fragment, else `partNN.bin`.
    /// </summary>
    public static string GuessName(string url, int index) =>
        FileNameFromFragment(url) ?? $"part{index + 1:00}.bin";

    /// <summary>
    /// Name for a resolved file: the page title unless it is the site's own name, else the fragment, else <c>&lt;id&gt;.bin</c>.
    /// </summary>
    public static string PickFileName(string url, string? title) =>
        title?.Trim() is { Length: > 0 } t
        && t.ToLowerInvariant() is not ("fuckingfast" or "fuckingfast.co")
            ? Sanitize(t)
            : FileNameFromFragment(url) ?? $"{FileId(url)}.bin";

    /// <summary>
    /// Subfolder name from the files' common prefix, without `.partNN` and punctuation.
    /// </summary>
    public static string CommonFolderName(IReadOnlyList<string> names, string fallback)
    {
        if (names.Count == 0)
            return fallback;
        string result;
        if (names.Count == 1)
        {
            result = ArchiveSuffix()
                .Replace(PartSuffix().Replace(names[0], ""), "")
                .Trim('.', '_', '-', ' ');
        }
        else
        {
            var prefix = names[0];
            foreach (var n in names.Skip(1))
                prefix = prefix[..prefix.AsSpan().CommonPrefixLength(n)];
            result = TrailingPart().Replace(prefix, "").TrimEnd('.', '_', '-', ' ');
        }
        return Sanitize(result.Length < 3 ? fallback : result);
    }

    /// <summary>
    /// Folder for a batch: the override, else from the fragments, else keyed by the first link's id
    /// so a rerun lands in the same folder and aria2 resumes.
    /// </summary>
    public static string BatchFolderName(IReadOnlyList<string> urls, string? overrideName)
    {
        if (Scrub(overrideName ?? "") is { Length: > 0 } name)
            return name;
        var names = urls.Select(FileNameFromFragment).OfType<string>().ToList();
        return CommonFolderName(names, $"fitgirl_{FileId(urls[0])}");
    }

    /// <summary>
    /// Sort key keeping each archive set together, then by part number.
    /// </summary>
    private static (string Base, int Part) PartKey(string url)
    {
        var frag = Fragment(url) ?? url;
        var m = PartNumber().Match(frag);
        return m.Success
            ? (
                frag[..m.Index].ToLowerInvariant(),
                int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture)
            )
            : (frag.ToLowerInvariant(), 0);
    }

    public static IReadOnlyList<string> SortByPart(IEnumerable<string> urls) =>
        [
            .. urls.Select(u => (Url: u, Key: PartKey(u)))
                .OrderBy(x => x.Key.Base, StringComparer.Ordinal)
                .ThenBy(x => x.Key.Part)
                .Select(x => x.Url),
        ];

    /// <summary>
    /// Page title without the " - FitGirl Repacks" suffix, safe as a folder name.
    /// </summary>
    public static string? CleanTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var t = FitGirlSuffix().Split(raw, 2)[0].Trim();
        t = Scrub(t).Trim('.', '_', '-', ' ');
        return t.Length > 0 ? t : null;
    }

    /// <summary>
    /// Game name from the fragments: `Game_Name_--_…` → `Game Name`, skipping bonus/optional sets.
    /// </summary>
    public static string? GameTitleFromLinks(IEnumerable<string> urls)
    {
        foreach (var u in urls)
        {
            if (Fragment(u)?.Split("_--_")[0] is not { } frag)
                continue;
            var lower = frag.ToLowerInvariant();
            if (frag.Length == 0 || lower.Contains("bonus") || lower.Contains("optional"))
                continue;
            var name = frag.Replace('_', ' ').Trim();
            if (name.Length > 0)
                return name;
        }
        return null;
    }

    public static string GameFolder(string root, string name)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
