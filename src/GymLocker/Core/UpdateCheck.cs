using System.Text.Json;

namespace GymLocker.Core;

/// <summary>Asks GitHub for the latest published release (drafts and pre-releases are skipped).</summary>
public static class UpdateCheck
{
    public sealed record Release(Version Version, string Url);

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
        return
            latest is not null
            && latest > AppInfo.Version
            && root.GetProperty("html_url").GetString() is { } url
            ? new Release(latest, url)
            : null;
    }

    /// <summary><c>v0.4.0</c> or <c>0.4.0</c>; null for anything else.</summary>
    private static Version? Parse(string? tag) =>
        Version.TryParse(tag?.TrimStart('v'), out var v) ? v : null;
}
