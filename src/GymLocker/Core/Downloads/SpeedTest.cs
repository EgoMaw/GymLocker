namespace GymLocker.Core.Downloads;

/// <summary>
/// Downloads from Cloudflare's speed test for 15 s with a throwaway aria2, to tell a slow host from a slow line.
/// </summary>
public static class SpeedTest
{
    private const string Url = "https://speed.cloudflare.com/__down?bytes=800000000";
    private const double Seconds = 15;

    /// <summary>
    /// Returns (peak, average) bytes per second; `progress` gets the live speed.
    /// </summary>
    public static async Task<(long Peak, long Average)> RunAsync(
        IProgress<long>? progress,
        CancellationToken ct
    )
    {
        var dir = Path.Combine(AppInfo.DataDir, "speedtest");
        Directory.CreateDirectory(dir);
        long peak = 0,
            done = 0;
        var seconds = Seconds;
        try
        {
            await using var aria2 = new Aria2(16, 1);
            await aria2.StartAsync(ct);
            var gid = await aria2.AddAsync(Url, dir, "cf_speedtest.bin");
            var start = DateTime.UtcNow;
            while ((DateTime.UtcNow - start).TotalSeconds < Seconds)
            {
                await Task.Delay(500, ct);
                var st = await aria2.StatusAsync(gid);
                peak = Math.Max(peak, st.Speed);
                done = st.Completed;
                progress?.Report(st.Speed);
                if (st.Status is "complete" or "error")
                    break;
            }
            seconds = Math.Max(1, (DateTime.UtcNow - start).TotalSeconds);
            await aria2.RemoveAsync(gid);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException) { }
        }
        return (peak, (long)(done / seconds));
    }
}
