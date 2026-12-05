using System.Reflection;

namespace GymLocker.Core;

public static class AppInfo
{
    /// <summary>
    /// Display name, from <c>&lt;Product&gt;</c> in GymLocker.csproj. Declared first: the folders below use it.
    /// </summary>
    public static string Name { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;

    // InformationalVersion is "<Version>+<git commit>" when built from a git checkout.
    private static readonly string[] BuildInfo = typeof(AppInfo)
        .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+', 2);

    /// <summary>
    /// <c>&lt;Version&gt;</c> from GymLocker.csproj, e.g. <c>0.1.0</c>.
    /// </summary>
    public static string Version { get; } = BuildInfo[0];

    /// <summary>
    /// Short commit the build came from, or null when built outside git.
    /// </summary>
    public static string? Commit { get; } =
        BuildInfo.Length > 1 ? BuildInfo[1][..Math.Min(7, BuildInfo[1].Length)] : null;

    /// <summary>
    /// <c>0.1.0 (abc1234)</c>: what the help dialog, logs and bug reports show.
    /// </summary>
    public static string FullVersion => Commit is null ? Version : $"{Version} ({Commit})";

    public const string RepoUrl = "https://github.com/EgoMaw/GymLocker";
    public const string IssuesUrl = RepoUrl + "/issues/new";

    // .NET maps these per OS: Linux $XDG_CONFIG_HOME / $XDG_DATA_HOME (or ~/.config, ~/.local/share),
    // Windows %APPDATA% / %LOCALAPPDATA%, macOS ~/Library/Application Support.
    // Create: without it a missing base folder comes back as "", and our paths turn relative.
    public static string ConfigDir { get; } =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolderOption.Create
            ),
            Name
        );

    public static string DataDir { get; } =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.Create
            ),
            Name
        );

    public static string LogDir => Path.Combine(ConfigDir, "logs");

    /// <summary>
    /// Bundled binaries (aria2c, unrar) shipped next to the executable.
    /// </summary>
    public static string VendorDir => Path.Combine(AppContext.BaseDirectory, "vendor");

    /// <summary>
    /// Shared client for one-off downloads (browser, aria2). No overall timeout: the browser is
    /// 1.3 GB, so callers bound each download with their own cancellation token instead.
    /// </summary>
    public static HttpClient Downloads { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };
}
