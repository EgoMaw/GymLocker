using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using GymLocker.Core;
using GymLocker.Core.Downloads;

namespace GymLocker.ViewModels;

// The right pane: stat tiles and file and game rows, rebuilt from each scheduler snapshot.
public partial class MainViewModel
{
    private readonly Dictionary<int, JobViewModel> _rows = new();
    private readonly Dictionary<Batch, BatchViewModel> _batches = new();
    private readonly HashSet<int> _activeIds = [];

    public ObservableCollection<JobViewModel> ActiveJobs { get; } = [];
    public ObservableCollection<BatchViewModel> Games { get; } = [];

    [ObservableProperty]
    public partial string Speed { get; set; } = Format.Speed(0);

    [ObservableProperty]
    public partial string Peak { get; set; } = "peak –";

    [ObservableProperty]
    public partial string Eta { get; set; } = "--:--";

    [ObservableProperty]
    public partial string Files { get; set; } = "0/0";

    [ObservableProperty]
    public partial string FilesNote { get; set; } = "–";

    [ObservableProperty]
    public partial string Downloaded { get; set; } = Format.Bytes(0);

    [ObservableProperty]
    public partial bool Running { get; set; }

    [ObservableProperty]
    public partial bool Paused { get; set; }

    [ObservableProperty]
    public partial bool Empty { get; set; } = true;

    [ObservableProperty]
    public partial string SpeedTestLabel { get; set; } = "Test my connection";

    /// <summary>
    /// Right-side tab: 0 Active, 1 Games.
    /// </summary>
    [ObservableProperty]
    public partial int ViewTab { get; set; }

    /// <summary>
    /// True while closing: the window shows a "stopping downloads" overlay until shutdown finishes.
    /// </summary>
    [ObservableProperty]
    public partial bool ShuttingDown { get; set; }

    /// <summary>
    /// Per-game totals gathered in the same pass as the rows.
    /// </summary>
    private sealed class GameTally
    {
        public int Count,
            Done,
            Failed,
            Stopped;

        public double ProgressSum;
        public long Completed;
        public readonly List<JobViewModel> Rows = [];
    }

    private void Apply(Snapshot s)
    {
        var seen = new HashSet<int>(s.Jobs.Count);
        var tallies = new Dictionary<Batch, GameTally>();
        foreach (var v in s.Jobs)
        {
            seen.Add(v.Id);
            if (!_rows.TryGetValue(v.Id, out var row))
                _rows[v.Id] = row = new JobViewModel(v.Id);

            row.Update(v);
            if (row.IsActive && _activeIds.Add(v.Id))
                ActiveJobs.Add(row);
            else if (!row.IsActive && _activeIds.Remove(v.Id))
                ActiveJobs.Remove(row);

            if (!tallies.TryGetValue(v.Batch, out var t))
                tallies[v.Batch] = t = new GameTally();
            t.Count++;
            t.Rows.Add(row);
            t.Completed += v.Completed;
            t.ProgressSum += row.Progress;
            switch (v.State)
            {
                case JobState.Done:
                    t.Done++;
                    break;
                case JobState.Error:
                    t.Failed++;
                    break;
                case JobState.Cancelled:
                    t.Stopped++;
                    break;
            }
        }

        foreach (var gone in _rows.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            if (_activeIds.Remove(gone))
                ActiveJobs.Remove(_rows[gone]);
            _rows.Remove(gone);
        }

        foreach (var (batch, t) in tallies)
        {
            if (!_batches.TryGetValue(batch, out var game))
            {
                _batches[batch] = game = new BatchViewModel(batch) { Owner = this };
                Games.Add(game);
            }

            game.Progress = t.ProgressSum / t.Count;
            game.Summary =
                $"{t.Done}/{t.Count} files"
                + (t.Failed > 0 ? $" · {t.Failed} failed" : "")
                + (t.Stopped > 0 ? $" · {t.Stopped} stopped" : "")
                + $" · {Format.Bytes(t.Completed)}";
            game.HasFailed = t.Failed + t.Stopped > 0;
            Sync(game.Files, t.Rows);
            game.Extract = batch.ExtractStatus
                ?? (batch.AutoExtract ? "Extracts when finished" : "");
        }

        foreach (var gone in _batches.Keys.Where(b => !tallies.ContainsKey(b)).ToList())
        {
            Games.Remove(_batches[gone]);
            _batches.Remove(gone);
        }

        Running = s.Running;
        Paused = s.Paused;
        Empty = s.Jobs.Count == 0;
        Speed = Format.Speed(s.Speed);
        Peak = $"peak {Format.Speed(s.PeakSpeed)}";
        Downloaded = Format.Bytes(s.Downloaded);
        Files = $"{s.Done}/{s.Jobs.Count}";
        FilesNote = s.Failed > 0 ? $"{s.Failed} failed" : $"{s.Resolved} started";
        Eta = EstimateEta(s);
    }

    // Resets only when membership changes, so open expanders and scroll survive the 500 ms ticks.
    private static void Sync(
        ObservableCollection<JobViewModel> target,
        IEnumerable<JobViewModel> want
    )
    {
        var list = want.ToList();
        if (target.SequenceEqual(list))
            return;
        target.Clear();
        foreach (var j in list)
            target.Add(j);
    }

    /// <summary>
    /// Unresolved files have no size yet, so estimate from the average finished file.
    /// </summary>
    private static string EstimateEta(Snapshot s)
    {
        var done = s.Jobs.Where(j => j.State == JobState.Done).ToList();
        if (done.Count == 0 || s.Speed <= 0)
            return "--:--";
        var avg = done.Average(j => (double)j.Total);
        var remaining = s.Jobs.Count(j =>
            j.State is not (JobState.Done or JobState.Error or JobState.Cancelled)
        );
        var partial = s.Jobs.Where(j => j.State != JobState.Done).Sum(j => j.Completed);
        return Format.Eta(Math.Max(0, avg * remaining - partial) / s.Speed);
    }
}
