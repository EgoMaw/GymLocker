using System.Reflection;

namespace GymLocker.Core;

public static class AppInfo
{
    /// <summary>
    /// Display name, from <c>&lt;Product&gt;</c> in GymLocker.csproj. Declared first: the folders below use it.
    /// </summary>
    public static string Name { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;

    /// <summary>
    /// <c>&lt;Version&gt;</c> from GymLocker.csproj, e.g. <c>0.1.0</c>.
    /// </summary>
    public static Version Version { get; } = typeof(AppInfo).Assembly.GetName().Version!;

    /// <summary>
    /// Short commit the build came from, or null when built outside git.
    /// </summary>
    // InformationalVersion is "<Version>+<git commit>" when built from a git checkout.
    public static string? Commit { get; } =
        typeof(AppInfo)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')
            is [_, var sha]
            ? sha[..Math.Min(7, sha.Length)]
            : null;

    /// <summary>
    /// <c>0.1.0 (abc1234)</c>: what the help dialog, logs and bug reports show.
    /// </summary>
    public static string FullVersion =>
        Commit is null ? Version.ToString(3) : $"{Version.ToString(3)} ({Commit})";

    public const string RepoUrl = "https://github.com/EgoMaw/GymLocker";
    public const string IssuesUrl = RepoUrl + "/issues/new";

    // .NET maps these per OS: Linux $XDG_CONFIG_HOME / $XDG_DATA_HOME (or ~/.config, ~/.local/share),
    // Windows %APPDATA% / %LOCALAPPDATA%, macOS ~/Library/Application Support.
    // Create: without it a missing base folder comes back as "", and our paths turn relative.
    private static string AppFolder(Environment.SpecialFolder root) =>
        Path.Combine(Environment.GetFolderPath(root, Environment.SpecialFolderOption.Create), Name);

    public static string ConfigDir { get; } = AppFolder(Environment.SpecialFolder.ApplicationData);

    public static string DataDir { get; } =
        AppFolder(Environment.SpecialFolder.LocalApplicationData);

    public static string LogDir => Path.Combine(ConfigDir, "logs");

    /// <summary>
    /// Deletes settings, queue, logs and downloaded tools (Remove app data). Call after shutdown.
    /// </summary>
    public static void DeleteData()
    {
        Log.Close(); // Windows can't delete an open file
        SingleInstance.Stop(); // nor an open socket
        foreach (var dir in new[] { ConfigDir, DataDir }.Where(Directory.Exists))
            Directory.Delete(dir, recursive: true);
    }

    /// <summary>
    /// Shared client for one-off downloads (browser, aria2). No overall timeout: the browser is
    /// 1.3 GB, so callers bound each download with their own cancellation token instead.
    /// </summary>
    public static HttpClient Downloads { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };
}
