using System.Globalization;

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
    /// Free RAM in MB from /proc/meminfo, or null when unknown (non-Linux for now).
    /// </summary>
    public static long? AvailableRamMb()
    {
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
    /// Workers this machine can afford, plus a plain note when the request was lowered.
    /// </summary>
    public static (int Workers, string? Note) SafeResolverWorkers(
        int requested,
        int jobs,
        long? availableMb
    )
    {
        var workers = Math.Max(1, Math.Min(requested, Math.Max(1, jobs)));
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
