using System.Text.Json;

namespace GymLocker.Core;

/// <summary>Asks GitHub for the latest published release (drafts and pre-releases are skipped).</summary>
public static class UpdateCheck
{
    public sealed record NoteSection(string Title, string Text);

    public sealed record Release(Version Version, string Url, IReadOnlyList<NoteSection> Notes);

    private static readonly string LatestUrl =
        AppInfo.RepoUrl.Replace("github.com", "api.github.com/repos", StringComparison.Ordinal)
        + "/releases/latest";

    /// <summary>The latest release when it is newer than this build, else null.</summary>
    public static async Task<Release?> NewerAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.UserAgent.ParseAdd($"{AppInfo.Name}/{AppInfo.Version.ToString(3)}"); // GitHub rejects calls without one
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await AppInfo.Downloads.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var json = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token);
        var root = json.RootElement;
        var latest = Parse(root.GetProperty("tag_name").GetString());
        if (latest is null || latest <= AppInfo.Version)
            return null;
        if (root.GetProperty("html_url").GetString() is not { } url)
            return null;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
        return new Release(latest, url, CleanNotes(notes));
    }

    /// <summary>
    /// The release text as plain sections: Markdown marks go, and so does "Downloads", which lists
    /// the files the user is about to see anyway.
    /// </summary>
    public static IReadOnlyList<NoteSection> CleanNotes(string? body)
    {
        List<(string Title, List<string> Lines)> sections = [];
        foreach (var raw in (body ?? "").Split('\n'))
        {
            var line = raw.Trim()
                .Replace("**", "", StringComparison.Ordinal)
                .Replace("`", "", StringComparison.Ordinal);
            if (line.Length == 0)
                continue;
            if (line.StartsWith('#'))
            {
                sections.Add((line.TrimStart('#', ' '), []));
                continue;
            }
            if (sections.Count == 0)
                sections.Add(("", []));
            sections[^1]
                .Lines.Add(
                    line.StartsWith("- ", StringComparison.Ordinal) ? $"•  {line[2..]}" : line
                );
        }
        return
        [
            .. sections
                .Where(s =>
                    s.Lines.Count > 0
                    && !s.Title.Equals("Downloads", StringComparison.OrdinalIgnoreCase)
                )
                .Select(s => new NoteSection(s.Title, string.Join('\n', s.Lines))),
        ];
    }

    /// <summary><c>v0.4.0</c> or <c>0.4.0</c>; null for anything else.</summary>
    private static Version? Parse(string? tag) =>
        Version.TryParse(tag?.TrimStart('v'), out var v) ? v : null;
}
