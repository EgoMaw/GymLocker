using GymLocker.Core;

namespace GymLocker.Tests;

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
