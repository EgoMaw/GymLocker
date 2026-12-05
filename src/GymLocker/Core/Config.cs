using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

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

/// <summary>
/// User settings, stored as JSON in the config dir. Unknown or broken files fall back to defaults.
/// </summary>
public sealed class Settings
{
    public string Destination { get; set; } = DefaultDestination();

    /// <summary>
    /// <c>~/Games</c> if it exists, else <c>~/Downloads</c>.
    /// </summary>
    private static string DefaultDestination()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var games = Path.Combine(home, "Games");
        return Directory.Exists(games) ? games : Path.Combine(home, "Downloads");
    }

    // fuckingfast.co answers bounded range requests with a broken Content-Range, so 1 is the only
    // value that works there. Speed comes from running many files at once instead.
    public int ConnectionsPerFile { get; set; } = 1;
    public int ConcurrentFiles { get; set; } = 4;

    // Each resolver is a real Firefox; the actual count is capped by free RAM (SysInfo).
    public int ResolverWorkers { get; set; } = 2;
    public bool AutoReresolve { get; set; } = true;
    public double StallThresholdMbps { get; set; } = 1.0;
    public long PeakSpeedBps { get; set; }
    public bool AutoExtract { get; set; } = true;
    public bool DeleteArchivesAfter { get; set; }
    public string? DefaultHook { get; set; }
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 760;

    /// <summary>
    /// A Camoufox the user picked (binary or its folder). Null means our own install.
    /// </summary>
    public string? BrowserPath { get; set; }

    /// <summary>
    /// Set once the first game is added; until then the welcome card stays open.
    /// </summary>
    public bool Onboarded { get; set; }

    private static string FilePath => Path.Combine(AppInfo.ConfigDir, "config.json");

    public static Settings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(
                    File.ReadAllText(FilePath),
                    SettingsJson.Default.Settings
                ) ?? new()
                : new();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppInfo.ConfigDir);
            File.WriteAllText(
                FilePath,
                JsonSerializer.Serialize(this, SettingsJson.Default.Settings)
            );
        }
        catch (IOException e)
        {
            Log.Warn($"Saving settings failed: {e.Message}");
        }
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower
)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
