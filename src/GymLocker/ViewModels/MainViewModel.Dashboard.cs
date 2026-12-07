using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;

namespace GymLocker.ViewModels;

// The right pane: stat tiles and file and game rows, rebuilt from each scheduler snapshot.
public partial class MainViewModel
{
    private readonly Dictionary<int, JobViewModel> _rows = new();
    private readonly Dictionary<int, BatchViewModel> _batches = new();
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

    private void Apply(Snapshot s)
    {
        var jobs = s.Jobs.ToList();
        var seen = new HashSet<int>();
        foreach (var g in s.Games)
        {
            seen.Add(g.Id);
            if (!_batches.TryGetValue(g.Id, out var game))
            {
                _batches[g.Id] = game = new BatchViewModel(g.Id, g.Batch) { Owner = this };
                Games.Add(game);
            }
            game.Batch = g.Batch;
            ApplyGame(game, g);
        }
        foreach (var gone in _batches.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            Games.Remove(_batches[gone]);
            _batches.Remove(gone);
        }
        var ids = jobs.Select(j => j.Id).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            if (_activeIds.Remove(gone))
                ActiveJobs.Remove(_rows[gone]);
            _rows.Remove(gone);
        }

        var speed = jobs.Sum(j => j.Speed);
        var failed = jobs.Count(j => j.State is JobState.Failed);
        Running = s.Running;
        Paused = s.Paused;
        Empty = jobs.Count == 0;
        Speed = Format.Speed(speed);
        Peak = $"peak {Format.Speed(s.PeakSpeed)}";
        Downloaded = Format.Bytes(jobs.Sum(j => j.Completed));
        Files = $"{jobs.Count(j => j.State is JobState.Done)}/{jobs.Count}";
        FilesNote =
            failed > 0
                ? $"{failed} failed"
                : $"{jobs.Count(j => j.State is JobState.InAria2 or JobState.Done)} started";
        Eta = EstimateEta(jobs, speed);
    }

    private void ApplyGame(BatchViewModel game, GameView g)
    {
        var rows = new List<JobViewModel>(g.Files.Count);
        foreach (var v in g.Files)
        {
            if (!_rows.TryGetValue(v.Id, out var row))
                _rows[v.Id] = row = new JobViewModel(v.Id) { Owner = this };
            row.Update(v, g.Batch.Name);
            rows.Add(row);
            if (row.IsActive && _activeIds.Add(v.Id))
                ActiveJobs.Add(row);
            else if (!row.IsActive && _activeIds.Remove(v.Id))
                ActiveJobs.Remove(row);
        }
        var failed = g.Files.Count(j => j.State is JobState.Failed);
        var stopped = g.Files.Count(j => j.State is JobState.Stopped);
        game.Progress = rows.Count == 0 ? 0 : rows.Average(r => r.Progress);
        game.Summary =
            $"{g.Files.Count(j => j.State is JobState.Done)}/{g.Files.Count} files"
            + (failed > 0 ? $" · {failed} failed" : "")
            + (stopped > 0 ? $" · {stopped} stopped" : "")
            + $" · {Format.Bytes(g.Files.Sum(j => j.Completed))}";
        game.HasFailed = failed + stopped > 0;
        game.Extract = g.ExtractStatus ?? (g.Batch.AutoExtract ? "Extracts when finished" : "");
        var offers = LinkGroups.Group(g.Skipped);
        if (
            !game
                .Extras.Select(o => o.Group.Key)
                .SequenceEqual(offers.Select(o => o.Key), StringComparer.Ordinal)
        )
        {
            game.Extras.Clear();
            foreach (var o in offers)
                game.Extras.Add(new(game, o));
            game.HasExtras = offers.Count > 0;
        }
        game.UpdateSections(rows);
        // Resets only when membership changes, so open expanders and scroll survive the 500 ms ticks.
        if (game.Files.SequenceEqual(rows))
            return;
        game.Files.Clear();
        rows.ForEach(game.Files.Add);
    }

    /// <summary>
    /// Unresolved files have no size yet, so estimate from the average finished file.
    /// </summary>
    private static string EstimateEta(List<JobView> jobs, long speed)
    {
        var done = jobs.Where(j => j.State is JobState.Done).ToList();
        if (done.Count == 0 || speed <= 0)
            return "--:--";
        var remaining = jobs.Count(j => !j.State.Terminal);
        var partial = jobs.Where(j => j.State is not JobState.Done).Sum(j => j.Completed);
        return Format.Eta(
            Math.Max(0, done.Average(j => (double)j.Total) * remaining - partial) / speed
        );
    }
}
