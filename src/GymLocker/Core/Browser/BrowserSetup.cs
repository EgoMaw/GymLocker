using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace GymLocker.Core.Browser;

public enum BrowserState
{
    Missing,
    Ready,
    Untested,
}

/// <summary>
/// Result of checking a browser: usable or not, which binary, which version, and a line for the UI.
/// </summary>
public sealed record BrowserCheck(
    BrowserState State,
    string? Executable,
    string? Version,
    string Message
)
{
    public bool Usable => State is BrowserState.Ready or BrowserState.Untested;
}

/// <summary>
/// Installs the Camoufox build this app is tested against. <see cref="Juggler"/> speaks its
/// automation protocol directly, so a new build needs a live resolve check before bumping.
/// </summary>
public static class BrowserSetup
{
    public const string Version = "159.0-beta.43";

    /// <summary>
    /// Builds that resolved fine, newest first. Older ones stay so existing installs keep working.
    /// </summary>
    internal static readonly string[] Tested = [Version, "156.0.1-beta.36"];

    private static readonly (string Asset, string Sha256) Build = OperatingSystem.IsWindows()
        ? (
            $"camoufox-{Version}-win.x86_64.zip",
            "e9bba4a1057dec1ecb84c40d860529b67ecd18a70a3ad47ad4055522f3b092b4"
        )
        : (
            $"camoufox-{Version}-lin.x86_64.zip",
            "9315ff337b730b697a17298b37575945036a2607b888759e900bc31f7f910cb2"
        );
    private static string Url =>
        $"https://github.com/daijro/camoufox/releases/download/v{Version}/{Build.Asset}";

    /// <summary>
    /// The browser's program file: <c>camoufox-bin</c> on Linux, <c>camoufox.exe</c> on Windows.
    /// </summary>
    public static string ExeName => OperatingSystem.IsWindows() ? "camoufox.exe" : "camoufox-bin";

    private static string DirFor(string version) =>
        Path.Combine(AppInfo.DataDir, "camoufox", version);

    private static string InstallDir => DirFor(Version);
    private static string Marker => Path.Combine(InstallDir, ".installed");

    /// <summary>
    /// The browser to use: the user's chosen path when set (used as given, even if gone), else
    /// our own install. Nothing else is searched.
    /// </summary>
    public static async Task<BrowserCheck> CheckAsync(string? userPath, CancellationToken ct)
    {
        string exe;
        // Our own install: the newest tested build that's on disk.
        var installed = Tested
            .Select(v => Path.Combine(DirFor(v), ".installed"))
            .FirstOrDefault(File.Exists);
        if (!string.IsNullOrWhiteSpace(userPath))
            exe = ExecutableFor(userPath);
        else if (installed is not null)
            exe = Path.Combine(Path.GetDirectoryName(installed)!, ExeName);
        else
            return new(BrowserState.Missing, null, null, "Not installed yet.");

        if (!File.Exists(exe))
            return Logged(new(BrowserState.Missing, exe, null, $"Browser not found at {exe}."));
        if (
            !OperatingSystem.IsWindows()
            && !File.GetUnixFileMode(exe).HasFlag(UnixFileMode.UserExecute)
        )
            return Logged(
                new(BrowserState.Missing, exe, null, $"{Path.GetFileName(exe)} is not executable.")
            );

        // The Windows build has no version.json, and our own install records its version.
        var version = ReadVersionFile(exe)
            ?? (
                installed is not null && string.IsNullOrWhiteSpace(userPath)
                    ? File.ReadAllText(installed).Trim()
                    : null
            );
        if (version is null)
        {
            Log.Info($"No version.json next to {exe}, asking the binary");
            version = await ReadVersionCliAsync(exe, ct);
        }
        if (version is null)
            return Logged(
                new(
                    BrowserState.Missing,
                    exe,
                    null,
                    $"{Path.GetFileName(exe)} doesn't look like CamouBrowser."
                )
            );
        return Logged(
            Tested.Contains(version)
                ? new(BrowserState.Ready, exe, version, $"CamouBrowser {version}, found.")
                : new(
                    BrowserState.Untested,
                    exe,
                    version,
                    $"CamouBrowser {version} may work, but {AppInfo.Name} is tested with {Version}. If links fail, download the tested one."
                )
        );
    }

    private static BrowserCheck Logged(BrowserCheck check)
    {
        Log.Info(
            $"Browser check: {check.State} {check.Version ?? "-"} at {check.Executable ?? "-"}"
        );
        return check;
    }

    /// <summary>
    /// A picked file is used as is; a picked folder means the browser's program inside it.
    /// </summary>
    public static string ExecutableFor(string picked) =>
        Directory.Exists(picked) ? Path.Combine(picked, ExeName) : picked;

    /// <summary>
    /// <c>version.json</c> next to the binary: <c>{"version":"156.0.1","build":"beta.36"}</c>.
    /// </summary>
    private static string? ReadVersionFile(string exe)
    {
        var file = Path.Combine(Path.GetDirectoryName(exe)!, "version.json");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            var v = root.GetProperty("version").GetString();
            var b = root.TryGetProperty("build", out var build) ? build.GetString() : null;
            return string.IsNullOrEmpty(v) ? null
                : string.IsNullOrEmpty(b) ? v
                : $"{v}-{b}";
        }
        catch (Exception e)
            when (e
                    is IOException
                        or JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
            )
        {
            return null;
        }
    }

    /// <summary>
    /// <c>camoufox-bin --version</c> prints <c>Camoufox Camoufox 156.0.1-beta.36</c>: take the last word.
    /// </summary>
    private static async Task<string?> ReadVersionCliAsync(string exe, CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo(exe, "--version")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            proc = Process.Start(psi);
            if (proc is null)
                return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var output = await proc.StandardOutput.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);
            var last = output
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault();
            return last is not null && char.IsAsciiDigit(last[0]) ? last : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // hung --version: treat as unknown
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // not runnable
        }
        finally
        {
            if (proc is { HasExited: false })
                proc.Kill(true);
            proc?.Dispose();
        }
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
        var zip = Path.Combine(AppInfo.DataDir, Build.Asset + ".part");
        Log.Info($"Downloading Camoufox {Version}");
        try
        {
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
                if (got != Build.Sha256)
                    throw new InvalidDataException(
                        $"Camoufox download is corrupt (sha256 {got}, expected {Build.Sha256})."
                    );
            }

            if (Directory.Exists(InstallDir))
                Directory.Delete(InstallDir, true); // half-extracted leftovers
            ZipFile.ExtractToDirectory(zip, InstallDir);
        }
        finally
        {
            File.Delete(zip); // the download restarts from zero, so a leftover is dead weight
        }
        var exe = Path.Combine(InstallDir, ExeName);
        if (!File.Exists(exe))
            throw new FileNotFoundException($"{ExeName} missing from the download", exe);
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
