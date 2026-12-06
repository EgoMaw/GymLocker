namespace GymLocker.Core.Downloads;

/// <summary>
/// Downloads from Cloudflare's speed test for 15 s with a throwaway aria2, to tell a slow host from a slow line.
/// </summary>
public static class SpeedTest
{
    private const string Url = "https://speed.cloudflare.com/__down?bytes=800000000";
    private const double Seconds = 15;
    private const int Streams = 4;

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
            // Cloudflare ignores Range, so split connections abort; parallel files fill the line instead.
            await using var aria2 = new Aria2(1, Streams);
            await aria2.StartAsync(ct);
            var gids = new string[Streams];
            for (var i = 0; i < Streams; i++)
                gids[i] = await aria2.AddAsync(Url, dir, $"cf_speedtest{i}.bin");
            var start = DateTime.UtcNow;
            while ((DateTime.UtcNow - start).TotalSeconds < Seconds)
            {
                await Task.Delay(500, ct);
                var all = await aria2.StatusManyAsync(gids);
                long speed = 0;
                done = 0;
                var running = false;
                foreach (var st in all)
                {
                    if (st is null)
                        continue;
                    speed += st.Speed;
                    done += st.Completed;
                    running |= st.Status is not ("complete" or "error");
                }
                peak = Math.Max(peak, speed);
                progress?.Report(speed);
                if (!running)
                    break;
            }
            seconds = Math.Max(1, (DateTime.UtcNow - start).TotalSeconds);
            foreach (var gid in gids)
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
