using System.IO.Compression;
using System.Security.Cryptography;

namespace GymLocker.Core;

/// <summary>
/// Installs the one Camoufox build this app is tested against.
/// Pinned with Microsoft.Playwright 1.62.0: newer Playwright speaks a Juggler protocol
/// this build rejects (`setDownloadOptions … legacyInterceptor`). Bump both together.
/// </summary>
public static class BrowserSetup
{
    public const string Version = "156.0.1-beta.36";
    private const string Asset = $"camoufox-{Version}-lin.x86_64.zip";
    private const string Url =
        $"https://github.com/daijro/camoufox/releases/download/v{Version}/{Asset}";
    private const string Sha256 =
        "72637885ee67c93466ad377831c647192f8f08fb5c6fd9279de1320b49dd2b53";

    private static string InstallDir => Path.Combine(AppInfo.DataDir, "camoufox", Version);
    private static string Marker => Path.Combine(InstallDir, ".installed");

    /// <summary>
    /// The browser binary: our install, else the same build already fetched by Python camoufox.
    /// </summary>
    public static string? FindExecutable()
    {
        if (File.Exists(Marker))
            return Path.Combine(InstallDir, "camoufox-bin");
        var python = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cache",
            "camoufox",
            "browsers",
            "official"
        );
        if (!Directory.Exists(python))
            return null;
        return Directory
            .EnumerateDirectories(python, $"{Version}-*")
            .Select(d => Path.Combine(d, "camoufox-bin"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Downloads, verifies and extracts the pinned build. Progress reports (bytes done, bytes total).
    /// </summary>
    public static async Task<string> InstallAsync(
        IProgress<(long Done, long Total)>? progress,
        CancellationToken ct
    )
    {
        Directory.CreateDirectory(AppInfo.DataDir);
        var zip = Path.Combine(AppInfo.DataDir, Asset + ".part");
        Log.Info($"Downloading Camoufox {Version}");
        using (
            var resp = await AppInfo.Downloads.GetAsync(
                Url,
                HttpCompletionOption.ResponseHeadersRead,
                ct
            )
        )
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(zip))
            {
                var buf = new byte[1 << 20];
                long done = 0,
                    lastReport = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    hash.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (done - lastReport >= 4 << 20)
                    {
                        progress?.Report((done, total));
                        lastReport = done;
                    }
                }
                progress?.Report((done, total));
            }
            var got = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (got != Sha256)
            {
                File.Delete(zip);
                throw new InvalidDataException(
                    $"Camoufox download is corrupt (sha256 {got}, expected {Sha256})."
                );
            }
        }

        if (Directory.Exists(InstallDir))
            Directory.Delete(InstallDir, true); // half-extracted leftovers
        ZipFile.ExtractToDirectory(zip, InstallDir);
        File.Delete(zip);
        var exe = Path.Combine(InstallDir, "camoufox-bin");
        if (!File.Exists(exe))
            throw new FileNotFoundException("camoufox-bin missing from the download", exe);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                exe,
                File.GetUnixFileMode(exe)
                    | UnixFileMode.UserExecute
                    | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherExecute
            );
        File.WriteAllText(Marker, Version);
        Log.Info("Camoufox installed");
        return exe;
    }
}
