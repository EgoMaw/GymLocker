namespace GymLocker.Core.Downloads;

// Saving and restoring the download list (QueueStore).
public sealed partial class Scheduler
{
    /// <summary>
    /// Call while holding the gate (or before the loop starts).
    /// </summary>
    private void Save() =>
        QueueStore.Save(
            _jobs
                .GroupBy(j => j.Batch)
                .Select(g => new QueueStore.BatchRecord(
                    g.Key.Name,
                    g.Key.Folder,
                    g.Key.AutoExtract,
                    g.Key.DeleteAfter,
                    g.Key.Settled,
                    g.Key.ExtractStatus,
                    g.Select(j => new QueueStore.JobRecord(
                            j.Url,
                            j.FileName,
                            j.State == JobState.Done,
                            j.Total
                        ))
                        .ToList(),
                    g.Key.Hook,
                    g.Key.HookWindow
                ))
                .ToList()
        );

    private int Restore()
    {
        var unfinished = 0;
        foreach (var b in QueueStore.Load())
        {
            var batch = new Batch(
                b.Name,
                b.Folder,
                b.AutoExtract,
                b.DeleteAfter,
                b.Hook,
                b.HookWindow
            )
            {
                Settled = b.Settled,
                ExtractStatus = b.ExtractStatus,
            };
            foreach (var r in b.Jobs)
            {
                var job = new Job(++_nextId, r.Url, batch, r.FileName) { Total = r.Total };
                if (r.Done)
                {
                    job.State = JobState.Done;
                    job.Status = "Done";
                    job.Completed = r.Total;
                }
                else
                {
                    job.State = JobState.Cancelled;
                    job.Status = "Stopped";
                    unfinished++;
                }
                _jobs.Add(job);
                _byId[job.Id] = job;
            }
        }
        if (_jobs.Count > 0)
            Log.Info($"Restored {_jobs.Count} file(s), {unfinished} unfinished");
        return unfinished;
    }
}
