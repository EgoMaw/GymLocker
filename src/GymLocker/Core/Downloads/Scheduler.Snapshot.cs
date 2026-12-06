namespace GymLocker.Core.Downloads;

public sealed partial class Scheduler
{
    /// <summary>
    /// Changes whenever something worth saving changes, not on every byte of progress. With
    /// <paramref name="view"/>, also when anything only the UI shows changes. One loop serves both,
    /// so a new field can't be added to one and forgotten in the other.
    /// </summary>
    private int Signature(bool view = false)
    {
        var h = new HashCode();
        if (view)
        {
            h.Add(_engine is not null);
            h.Add(_paused);
        }
        foreach (var j in _jobs)
        {
            h.Add(j.Id);
            h.Add(j.State == JobState.Done);
            h.Add(j.FileName);
            h.Add(j.Total);
            h.Add(j.Batch.Settled);
            h.Add(j.Batch.ExtractStatus);
            h.Add(j.Batch.Hook);
            h.Add(j.Batch.Name);
            h.Add(j.Batch.AutoExtract);
            h.Add(j.Batch.DeleteAfter);
            if (view)
            {
                h.Add(j.State);
                h.Add(j.Status);
                h.Add(j.Completed);
                h.Add(j.Speed);
            }
        }
        return h.ToHashCode();
    }

    /// <summary>
    /// Never call while holding the gate: it takes it to read a consistent job list.
    /// Skips the snapshot when nothing the UI shows has changed since the last one.
    /// </summary>
    private async Task PublishAsync()
    {
        if (Changed is null)
            return;
        Snapshot snap;
        await _gate.WaitAsync();
        try
        {
            var hash = Signature(view: true);
            if (hash == _publishedKey)
                return;
            _publishedKey = hash;

            var views = _jobs.Select(j => j.View()).ToList();
            snap = new(
                views,
                _engine is not null,
                _paused,
                views.Sum(v => v.Speed),
                _settings.PeakSpeedBps,
                views.Sum(v => v.Completed),
                views.Count(v => v.State == JobState.Done),
                views.Count(v => v.State == JobState.Error),
                views.Count(v =>
                    v.State is JobState.Downloading or JobState.Paused or JobState.Done
                )
            );
        }
        finally
        {
            _gate.Release();
        }
        Changed.Invoke(snap);
    }
}
