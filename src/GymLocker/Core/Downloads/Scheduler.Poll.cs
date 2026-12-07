using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.Core.Downloads;

public sealed partial class Scheduler
{
    private async Task PollAsync()
    {
        if (_engine is { } e)
            await PollAria2Async(e);
        SettleGames();
        if (_engine is not null && Jobs.All(j => j.State.Terminal))
            await StopEngineAsync();
    }

    private async Task PollAria2Async(Engine e)
    {
        var polled = Jobs.Select(j => (Job: j, Gid: (j.State as InAria2)?.Gid))
            .Where(p => p.Gid is not null)
            .Select(p => (p.Job, Gid: p.Gid!))
            .ToList();
        Aria2Status?[] statuses;
        try
        {
            statuses = await e.Aria2.StatusManyAsync([.. polled.Select(p => p.Gid)]);
        }
        catch (Exception ex) when (Aria2.IsRpcFailure(ex))
        {
            return;
        }
        List<(Job Job, string Gid)> active = [];
        foreach (var ((job, gid), st) in polled.Zip(statuses))
        {
            if (st is null)
                continue;
            if (st.Status == "active")
                active.Add((job, gid));
            await ApplyAsync(e, job, gid, st);
        }
        _settings.PeakSpeedBps = Math.Max(_settings.PeakSpeedBps, Jobs.Sum(j => j.Speed));
        await SwapSlowestAsync(e, active);
    }

    private async Task ApplyAsync(Engine e, Job job, string gid, Aria2Status st)
    {
        (job.Total, job.Completed, job.Speed) = (st.Total, st.Completed, st.Speed);
        switch (st.Status)
        {
            case "active":
                job.State = new Downloading(gid, "");
                e.Stall.Record(gid, st.Completed, Now);
                break;
            case "paused":
                job.State = new Paused(gid);
                e.Stall.Forget(gid);
                break;
            case "waiting":
                job.State = new Downloading(gid, "Waiting");
                break;
            case "complete":
                await DropAsync(e, job, gid);
                job.State = new Done();
                job.Completed = job.Total;
                break;
            // Signed links go stale and CDN edges drop: a fresh link resumes from the partial file.
            case "error" when job.Retries < MaxDownloadRetries:
                job.Retries++;
                Log.Warn(
                    $"Download failed ({st.Error ?? "unknown"}), retry {job.Retries}/{MaxDownloadRetries}: {job.FileName}"
                );
                await SwapAsync(e, job, gid, $"Retrying ({job.Retries}/{MaxDownloadRetries})…");
                break;
            case "error":
                await DropAsync(e, job, gid);
                Fail(job, new(st.Error ?? "aria2 reported an error"));
                break;
        }
    }

    private async Task SwapSlowestAsync(Engine e, List<(Job Job, string Gid)> active)
    {
        if (!_settings.AutoReresolve || active.Count == 0 || Now - _lastSwapAt <= 15)
            return;
        var swaps = active.ToDictionary(a => a.Gid, a => a.Job.Swaps, StringComparer.Ordinal);
        if (
            e.Stall.Stalled(swaps.Keys, swaps, _settings.StallThresholdMbps * 1_048_576)
            is not { } hit
        )
            return;
        var slow = active.First(a => a.Gid == hit.Gid).Job;
        _lastSwapAt = Now;
        slow.Swaps++;
        await SwapAsync(e, slow, hit.Gid, $"Slow ({Format.Speed(hit.Bps)}), swapping server…");
    }
}
