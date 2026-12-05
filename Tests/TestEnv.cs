using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("linux")]

namespace GymLocker.Tests;

/// <summary>
/// Points the app's config/data folders at a throwaway dir before any test touches AppInfo,
/// so the queue, settings and log tests never read or write the user's real ~/.config.
/// </summary>
internal static class TestEnv
{
    public static string Root { get; } = Directory.CreateTempSubdirectory("fgdl-tests-").FullName;

    [ModuleInitializer]
    internal static void Isolate()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(Root, "config"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(Root, "data"));
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(Root, "config"));
        Environment.SetEnvironmentVariable("LOCALAPPDATA", Path.Combine(Root, "data"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException) { } // a file still held by the runner: the OS temp cleaner gets it
        };
    }

    /// <summary>
    /// A fresh empty folder under the test root.
    /// </summary>
    public static string NewDir() =>
        Directory.CreateDirectory(Path.Combine(Root, Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>
    /// An executable shell script at <paramref name="path"/>, standing in for camoufox-bin or unrar.
    /// </summary>
    public static string Script(string path, string body)
    {
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        return path;
    }
}

/// <summary>
/// A test that runs <c>/bin/sh</c> stand-ins (<see cref="TestEnv.Script"/>): skipped off Linux.
/// </summary>
internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
            Skip = "Linux only: uses /bin/sh stand-ins";
    }
}
