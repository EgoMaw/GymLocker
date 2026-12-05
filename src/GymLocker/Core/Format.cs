namespace GymLocker.Core;

public static class Format
{
    public static string Bytes(double n)
    {
        foreach (var unit in new[] { "B", "KB", "MB", "GB", "TB" })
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
        var t = System.TimeSpan.FromSeconds((int)seconds);
        return t.Hours > 0
            ? $"{t.Hours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }
}
