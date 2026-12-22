using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GymLocker.Core.Unpack;

/// <summary>
/// Extracts downloaded RAR sets. Pointing the tool at the first volume joins the rest.
/// </summary>
public static partial class Extractor
{
    [GeneratedRegex(@"\.part0*1\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex FirstVolume();

    [GeneratedRegex(@"\.part\d+\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex AnyPart();

    [GeneratedRegex(@"(\d{1,3})%")]
    private static partial Regex Percent();

    private static readonly ConcurrentDictionary<string, bool> RarReaders = new(
        StringComparer.Ordinal
    );

    public static string? FindTool() =>
        Tools.Which("unrar", "rar")
        ?? (Tools.Which("7z") is { } sevenZip && ReadsRar(sevenZip) ? sevenZip : null)
        ?? (OperatingSystem.IsWindows() ? WindowsInstalls().FirstOrDefault(File.Exists) : null);

    // Some distro builds of 7z leave out the RAR codec (Fedora). "7z i" lists the formats a build reads.
    private static bool ReadsRar(string sevenZip) => RarReaders.GetOrAdd(sevenZip, static exe =>
        {
            var psi = new ProcessStartInfo(exe, "i")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            try
            {
                using var proc = Process.Start(psi);
                return proc?.StandardOutput.ReadToEnd().Contains(" Rar ", StringComparison.Ordinal)
                    == true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
        });

    // WinRAR and 7-Zip don't add themselves to PATH, so look where their installers put them.
    private static IEnumerable<string> WindowsInstalls()
    {
        foreach (
            var dir in new[]
            {
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
            }.Select(Environment.GetFolderPath)
        )
        {
            yield return Path.Combine(dir, "WinRAR", "UnRAR.exe");
            yield return Path.Combine(dir, "7-Zip", "7z.exe");
        }
    }

    /// <summary>
    /// First volume of every RAR set in the folder (a .rar without .partNN is its own set).
    /// </summary>
    public static IReadOnlyList<string> FirstVolumes(string folder) =>
        !Directory.Exists(folder)
            ? []
            : Directory
                .GetFiles(folder)
                .Where(f => f.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .Where(f => FirstVolume().IsMatch(f) || !AnyPart().IsMatch(f))
                .ToList();

    public static async Task ExtractAsync(
        string tool,
        string archive,
        string dest,
        Action<int>? progress,
        CancellationToken ct
    )
    {
        Directory.CreateDirectory(dest);
        var psi = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string[] args = Path.GetFileNameWithoutExtension(tool) switch
        {
            // -bsp1: 7z prints no progress to a pipe without it.
            "7z" => ["x", "-y", "-bsp1", $"-o{dest}", archive],
            _ => ["x", "-o+", "-y", archive, dest + Path.DirectorySeparatorChar],
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new IOException($"{tool} did not start");
        List<string> errors = [];
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                errors.Add(e.Data.Trim());
        };
        proc.BeginErrorReadLine();

        // unrar prints "\b\b\b\b 45%" without newlines, so read raw chunks.
        var buf = new char[256];
        var tail = "";
        var last = -1;
        int n;
        try
        {
            while ((n = await proc.StandardOutput.ReadAsync(buf, ct)) > 0)
            {
                tail += new string(buf, 0, n);
                foreach (Match m in Percent().Matches(tail))
                {
                    var pct = int.Parse(
                        m.Groups[1].Value,
                        System.Globalization.CultureInfo.InvariantCulture
                    );
                    if (pct <= 100 && pct != last)
                        progress?.Invoke(last = pct);
                }

                tail = tail.Length > 64 ? tail[^64..] : tail;
            }

            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            proc.Kill(entireProcessTree: true);
            throw;
        }
        if (proc.ExitCode != 0)
            throw new IOException(
                $"{Path.GetFileName(tool)} exited with code {proc.ExitCode} on {Path.GetFileName(archive)}: {string.Join(" | ", errors.TakeLast(3))}"
            );
    }

    /// <summary>Size of every volume of a set. Repack files barely compress, so extracting needs about this much.</summary>
    public static long SetBytes(string firstVolume) =>
        Volumes(firstVolume).Sum(f => new FileInfo(f).Length);

    private static string[] Volumes(string firstVolume)
    {
        var name = Path.GetFileName(firstVolume);
        var stem = FirstVolume().Replace(name, "");
        var dir = Path.GetDirectoryName(firstVolume)!;
        return stem == name
            ? [firstVolume]
            : Directory
                .GetFiles(dir)
                .Where(f =>
                    AnyPart().IsMatch(f)
                    && string.Equals(
                        AnyPart().Replace(Path.GetFileName(f), ""),
                        stem,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .ToArray();
    }

    /// <summary>
    /// Deletes every volume of a set once it is extracted.
    /// </summary>
    public static void DeleteSet(string firstVolume)
    {
        foreach (var f in Volumes(firstVolume))
        {
            try
            {
                File.Delete(f);
            }
            catch (IOException e)
            {
                Log.Warn($"Could not delete {f}: {e.Message}");
            }
        }
    }
}
