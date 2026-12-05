using System.Globalization;
using System.Runtime.InteropServices;

namespace GymLocker.Core;

/// <summary>
/// Caps the resolver count by free RAM: each resolver is a real Firefox.
/// </summary>
public static class SysInfo
{
    // A Firefox with a live page can pass 1 GB; budget high on purpose.
    private const long BrowserBudgetMb = 900;

    // Leave room for the desktop, aria2's cache and whatever else is open.
    private const long HeadroomMb = 3072;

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
    public static (int Workers, string? Note) SafeResolverWorkers(
        int requested,
        int jobs,
        long? availableMb
    )
    {
        var workers = Math.Max(1, Math.Min(requested, jobs));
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
