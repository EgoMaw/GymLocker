using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace GymLocker.Core.Unpack;

/// <summary>
/// Checks extracted files against the repack's own list, like its "Verify BIN files" script does.
/// </summary>
internal static partial class Md5Check
{
    public sealed record Entry(string Path, string Hash);

    // 89d98113ae0802a1d676d30f6f7b23ae *..\fg-01.bin
    [GeneratedRegex(@"^(?<hash>[0-9a-f]{32}) [ *](?<file>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Line();

    /// <summary>
    /// Listed files that are in the folder. Missing ones are extras the user left out. Empty when there is
    /// no list. Subfolders count too: an add-on unpacked into its own folder can bring its own list.
    /// </summary>
    public static IReadOnlyList<Entry> Listed(string folder) =>
        !Directory.Exists(folder)
            ? []
            :
            [
                .. Directory
                    .GetDirectories(folder)
                    .Prepend(folder)
                    .SelectMany(Read)
                    .Where(e => File.Exists(e.Path)),
            ];

    /// <summary>
    /// The subfolder the list expects a second game in, found by the start of its name. Null when it names none.
    /// </summary>
    public static string? Subfolder(string folder, string game) =>
        Read(folder)
            .Select(e => Path.GetDirectoryName(Path.GetRelativePath(folder, e.Path)) ?? "")
            .Where(d => d.StartsWith(game, StringComparison.OrdinalIgnoreCase))
            .MinBy(d => d.Length);

    private static IEnumerable<Entry> Read(string folder)
    {
        var list = Path.Combine(folder, "MD5", "fitgirl-bins.md5");
        if (!File.Exists(list))
            return [];
        return File.ReadLines(list)
            .Select(l => Line().Match(l.Trim()))
            .Where(m => m.Success)
            .Select(m => new Entry(
                Path.GetFullPath(
                    Path.Combine(
                        folder,
                        "MD5",
                        m.Groups["file"].Value.Replace('\\', Path.DirectorySeparatorChar)
                    )
                ),
                m.Groups["hash"].Value
            ));
    }

    /// <summary>False when the file differs or can't be read.</summary>
    public static async Task<bool> MatchesAsync(Entry entry, CancellationToken ct)
    {
        try
        {
            // 1 MB buffer: the default 4 KB takes about 4 times the CPU.
            await using var file = new FileStream(
                entry.Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1 << 20
            );
#pragma warning disable CA5351 // its used for file hash comparison, its fine.
            var hash = Convert.ToHexString(await MD5.HashDataAsync(file, ct));
#pragma warning restore CA5351
            if (hash.Equals(entry.Hash, StringComparison.OrdinalIgnoreCase))
                return true;
            Log.Warn($"{entry.Path}: MD5 is {hash}, expected {entry.Hash}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Checking {entry.Path} failed", e);
        }
        return false;
    }
}
