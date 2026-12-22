using System.Globalization;
using System.Runtime.InteropServices;

namespace GymLocker.Core;

/// <summary>
/// Free RAM and disk space. Caps the resolver count by free RAM: each resolver is a real Firefox.
/// </summary>
internal static class SysInfo
{
    // (Camoufox 159 estimate): ~400 MB idle across its processes, ~230 MB more for the page.
    private const long BrowserBudgetMb = 600;

    // Leave room for the desktop, aria2's cache and whatever else is open.
    private const long HeadroomMb = 4096;

    /// <summary>
    /// Free RAM in MB, or null when unknown.
    /// </summary>
    public static long? AvailableRamMb()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref status)
                ? (long)(status.AvailPhys / (1024 * 1024))
                : null;
        }
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
                if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    return long.Parse(
                            line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1],
                            CultureInfo.InvariantCulture
                        ) / 1024;
        }
        catch (IOException) { }
        return null;
    }

    /// <summary>
    /// Free space on the volume holding <paramref name="path"/> (or its nearest existing parent), or null when unknown.
    /// </summary>
    public static long? FreeBytes(string path)
    {
        try
        {
            var dir = Path.GetFullPath(path);
            while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is { } parent)
                dir = parent;
            return new DriveInfo(dir).AvailableFreeSpace;
        }
        catch (Exception e)
            when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    /// <summary>
    /// Workers this machine can afford, plus a plain note when the request was lowered.
    /// </summary>
    public static (int Workers, string? Note) SafeResolverWorkers(int requested, long? availableMb)
    {
        var workers = Math.Max(1, requested);
        if (workers <= 1 || availableMb is not { } avail)
            return (workers, null);
        var affordable = (int)Math.Max(1, (avail - HeadroomMb) / BrowserBudgetMb);
        return affordable >= workers
            ? (workers, null)
            : (
                affordable,
                $"Using {affordable} link resolver(s) instead of {workers}: only {avail / 1024} GB of memory is free right now. Close some apps for more speed."
            );
    }
}
