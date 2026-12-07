using System.Text.RegularExpressions;

namespace GymLocker.Core.Site;

public enum LinkKind
{
    Main,
    Language,
    Optional,
}

/// <summary>
/// One part of a repack: the main archive set, or one "selective download" extra. An extra
/// is a single <c>.bin</c> or a <c>.partN.rar</c> set of one.
/// </summary>
public sealed record LinkGroup(string Key, LinkKind Kind, string Label, IReadOnlyList<string> Urls);

public static partial class LinkGroups
{
    // fg-optional-bonus-content.bin, fg-selective-english-vo.bin.part2.rar, fg-optional-bonus-content.part1.rar
    [GeneratedRegex(
        @"^fg-(?<kind>optional|selective)-(?<name>.+?)(?:\.bin)?(?:\.part\d+\.rar)?$",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture
    )]
    private static partial Regex Extra();

    /// <summary>
    /// Main parts first, then languages, then optional extras; links keep their order inside a group.
    /// </summary>
    public static IReadOnlyList<LinkGroup> Group(IEnumerable<string> urls) =>
        [
            .. urls.Select(u => (Url: u, Key: KeyOf(u)))
                .GroupBy(x => x.Key)
                .Select(g => new LinkGroup(
                    g.Key.Name,
                    g.Key.Kind,
                    Label(g.Key.Name),
                    [.. g.Select(x => x.Url)]
                ))
                .OrderBy(g => g.Kind)
                .ThenBy(g => g.Label, StringComparer.Ordinal),
        ];

    private static (LinkKind Kind, string Name) KeyOf(string url) =>
        Extra().Match(Links.Fragment(url) ?? "") is { Success: true } m
            ? (
                string.Equals(
                    m.Groups["kind"].Value,
                    "selective",
                    StringComparison.OrdinalIgnoreCase
                )
                    ? LinkKind.Language
                    : LinkKind.Optional,
                m.Groups["name"].Value.ToLowerInvariant()
            )
            : (LinkKind.Main, "");

    // "japanese-vo" → "Japanese voices", "useless-debug-files" → "Useless debug files"
    private static string Label(string name)
    {
        if (name.Length == 0)
            return "Game";
        var words = name.Replace('-', ' ');
        if (words.EndsWith(" vo", StringComparison.Ordinal))
            words = words[..^3] + " voices";
        return char.ToUpperInvariant(words[0]) + words[1..];
    }
}
