using System.IO.Compression;
using System.Security.Cryptography;

namespace GymLocker.Core.Downloads;

// Finding aria2c on this machine, or downloading a static build of it.
public sealed partial class Aria2
{
    private static readonly (string Url, string Sha256) Build = OperatingSystem.IsWindows()
        ? (
            "https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip",
            "67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288"
        )
        : (
            "https://github.com/abcfy2/aria2-static-build/releases/download/1.37.0/aria2-x86_64-linux-musl_static.zip",
            "e0a09b12ef67f35f8a8e4fdddbec851d235b7c31da549d0578bff459032b499a"
        );

    private static string ExeName => Tools.Exe("aria2c");

    /// <summary>
    /// aria2c already on this machine: bundled, else on PATH, else our earlier download. No network.
    /// </summary>
    public static string? FindBinary()
    {
        var bundled = Path.Combine(AppInfo.VendorDir, ExeName);
        if (File.Exists(bundled))
            return bundled;
        if (Tools.Which("aria2c") is { } found)
            return found;
        var downloaded = Path.Combine(AppInfo.DataDir, ExeName);
        return File.Exists(downloaded) ? downloaded : null;
    }

    /// <summary>
    /// aria2c: <see cref="FindBinary"/>, else a static build downloaded once into the data dir.
    /// </summary>
    public static async Task<string> EnsureBinaryAsync(CancellationToken ct)
    {
        if (FindBinary() is { } existing)
            return existing;
        var target = Path.Combine(AppInfo.DataDir, ExeName);

        Log.Info("Downloading aria2c");
        Directory.CreateDirectory(AppInfo.DataDir);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var data = await AppInfo.Downloads.GetByteArrayAsync(Build.Url, timeout.Token);
        var got = Convert.ToHexStringLower(SHA256.HashData(data));
        if (got != Build.Sha256)
            throw new Aria2Exception(
                $"aria2c download is corrupt (sha256 {got}, expected {Build.Sha256})."
            );
        using var zip = new ZipArchive(new MemoryStream(data));
        var entry = zip.Entries.FirstOrDefault(e => e.Name == ExeName)
            ?? throw new Aria2Exception("aria2c not found in downloaded archive");
        entry.ExtractToFile(target, true);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, File.GetUnixFileMode(target) | UnixFileMode.UserExecute);
        return target;
    }
}
