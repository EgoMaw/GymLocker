namespace GymLocker.Core;

internal static class Tools
{
    public static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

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
