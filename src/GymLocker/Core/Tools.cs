namespace GymLocker.Core;

internal static class Tools
{
    /// <summary>
    /// The file name of a program on this OS: <c>aria2c</c> on Linux, <c>aria2c.exe</c> on Windows.
    /// </summary>
    public static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    /// <summary>
    /// The first of <paramref name="names"/> found as an executable on PATH.
    /// </summary>
    public static string? Which(params string[] names)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries
        );
        return names
            .SelectMany(n => dirs.Select(d => Path.Combine(d, Exe(n))))
            .FirstOrDefault(File.Exists);
    }
}
