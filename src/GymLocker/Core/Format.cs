namespace GymLocker.Core;

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(double n)
    {
        foreach (var unit in Units)
        {
            if (n < 1024)
                return $"{n:0.0} {unit}";
            n /= 1024;
        }
        return $"{n:0.0} PB";
    }

    public static string Speed(double bps) => $"{Bytes(bps)}/s";

    public static string Eta(double seconds)
    {
        if (seconds <= 0 || seconds > 24 * 3600 || double.IsNaN(seconds))
            return "--:--";
        var t = TimeSpan.FromSeconds((int)seconds);
        return t.Hours > 0
            ? $"{t.Hours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>
    /// <c>0:16 left</c> for <paramref name="remaining"/> bytes at <paramref name="bps"/>.
    /// </summary>
    public static string TimeLeft(double remaining, double bps) => $"{Eta(remaining / bps)} left";
}
