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
        if (e.Aria2.Exited)
        {
            await OnAria2ExitedAsync();
            return;
        }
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
        if (job.State.Terminal)
            return; // stopped earlier in this poll by another file's disk error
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
            case "error" when st.ErrorCode is 9 or (>= 15 and <= 18):
                await FailOnDiskAsync(e, job, gid, st);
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

    // A new link can't fix the disk, so the game's other files stop instead of each failing the same way.
    private async Task FailOnDiskAsync(Engine e, Job job, string gid, Aria2Status st)
    {
        var (why, fix) =
            st.ErrorCode == 9
                ? ("Disk full", "Free some space")
                : ("Can't save to the game folder", "Check the folder");
        Log.Error($"{why} ({st.Error}): {job.FileName}");
        await DropAsync(e, job, gid);
        Fail(job, new(why));
        foreach (var other in job.Game.Jobs.Where(j => !j.State.Terminal))
        {
            if (other.State is InAria2 a)
                await DropAsync(e, other, a.Gid);
            other.State = new Stopped(why);
        }
        Notice?.Invoke(
            new Notice(
                NoticeKind.Error,
                $"{why}. {fix}, then click Resume / retry.",
                job.Game.Id,
                job.Game.Batch.Name,
                NoticeActions.Retry
            )
        );
    }

    // Stopped, not requeued: an aria2 that keeps dying would otherwise restart forever.
    private async Task OnAria2ExitedAsync()
    {
        Log.Error("aria2c exited while downloads were running");
        foreach (var game in _games)
        {
            var open = game.Jobs.Where(j => !j.State.Terminal).ToList();
            if (open.Count == 0)
                continue;
            foreach (var job in open)
            {
                job.State = new Stopped("aria2 stopped");
                job.Speed = 0;
            }
            Notice?.Invoke(
                new Notice(
                    NoticeKind.Error,
                    "aria2 stopped. Click Resume / retry to continue.",
                    game.Id,
                    game.Batch.Name,
                    NoticeActions.Retry
                )
            );
        }
        await StopEngineAsync();
    }

    private async Task SwapSlowestAsync(Engine e, List<(Job Job, string Gid)> active)
    {
        // A speed limit makes every file look slow.
        if (
            !_settings.AutoReresolve
            || _settings.SpeedLimitMbps > 0
            || active.Count == 0
            || Now - _lastSwapAt <= 15
        )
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
