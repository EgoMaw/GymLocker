using System.IO.Compression;
using System.Security.Cryptography;

namespace GymLocker.Core;

// Finding aria2c on this machine, or downloading a static build of it.
public sealed partial class Aria2
{
    private const string LinuxBuildUrl =
        "https://github.com/abcfy2/aria2-static-build/releases/download/1.37.0/aria2-x86_64-linux-musl_static.zip";
    private const string LinuxBuildSha256 =
        "e0a09b12ef67f35f8a8e4fdddbec851d235b7c31da549d0578bff459032b499a";

    /// <summary>
    /// aria2c already on this machine: bundled, else on PATH, else our earlier download. No network.
    /// </summary>
    public static string? FindBinary()
    {
        var bundled = Path.Combine(AppInfo.VendorDir, "aria2c");
        if (File.Exists(bundled))
            return bundled;
        if (Tools.Which("aria2c") is { } found)
            return found;
        var downloaded = Path.Combine(AppInfo.DataDir, "aria2c");
        return File.Exists(downloaded) ? downloaded : null;
    }

    /// <summary>
    /// aria2c: <see cref="FindBinary"/>, else a static build downloaded once into the data dir.
    /// </summary>
    public static async Task<string> EnsureBinaryAsync(CancellationToken ct)
    {
        if (FindBinary() is { } existing)
            return existing;
        var target = Path.Combine(AppInfo.DataDir, "aria2c");

        Log.Info("Downloading aria2c");
        Directory.CreateDirectory(AppInfo.DataDir);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var data = await AppInfo.Downloads.GetByteArrayAsync(LinuxBuildUrl, timeout.Token);
        var got = Convert.ToHexStringLower(SHA256.HashData(data));
        if (got != LinuxBuildSha256)
            throw new Aria2Exception(
                $"aria2c download is corrupt (sha256 {got}, expected {LinuxBuildSha256})."
            );
        using var zip = new ZipArchive(new MemoryStream(data));
        var entry = zip.Entries.FirstOrDefault(e => e.Name == "aria2c")
            ?? throw new Aria2Exception("aria2c not found in downloaded archive");
        entry.ExtractToFile(target, true);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, File.GetUnixFileMode(target) | UnixFileMode.UserExecute);
        return target;
    }
}
