using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;

namespace GymLocker.ViewModels;

public partial class MainViewModel
{
    private readonly Dictionary<int, JobViewModel> _rows = new();
    private readonly Dictionary<int, BatchViewModel> _batches = new();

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
    public partial bool CanRetryAll { get; set; }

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

    /// <summary>Name of the game being extracted, or null.</summary>
    [ObservableProperty]
    public partial string? Extracting { get; set; }

    /// <summary>Raised on the UI thread after each scheduler snapshot is applied.</summary>
    public event Action? Applied;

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
        foreach (var (i, g) in s.Games.Index())
        {
            var at = Games.IndexOf(_batches[g.Id]);
            if (at != i)
                Games.Move(at, i);
        }
        var ids = jobs.Select(j => j.Id).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !ids.Contains(id)).ToList())
            _rows.Remove(gone);
        var active = Games.SelectMany(g => g.Files).Where(r => r.IsActive).ToList();
        if (!ActiveJobs.SequenceEqual(active))
        {
            ActiveJobs.Clear();
            active.ForEach(ActiveJobs.Add);
        }

        var speed = jobs.Sum(j => j.Speed);
        var failed = jobs.Count(j => j.State is JobState.Failed);
        Running = s.Running;
        Paused = s.Paused;
        Extracting = s.Extracting;
        Empty = jobs.Count == 0;
        CanRetryAll = jobs.Any(j => j.State is JobState.Failed or JobState.Stopped);
        Speed = Format.Speed(speed);
        Peak = $"peak {Format.Speed(s.PeakSpeed)}";
        Downloaded = Format.Bytes(jobs.Sum(j => j.Completed));
        Files = $"{jobs.Count(j => j.State is JobState.Done)}/{jobs.Count}";
        FilesNote =
            failed > 0
                ? $"{failed} failed"
                : $"{jobs.Count(j => j.State is JobState.InAria2 or JobState.Done)} started";
        Eta = EstimateEta(jobs, speed);
        Applied?.Invoke();
    }

    private void ApplyGame(BatchViewModel game, GameView g)
    {
        var rows = new List<JobViewModel>(g.Files.Count);
        int done = 0,
            failed = 0,
            stopped = 0;
        foreach (var v in g.Files)
        {
            if (!_rows.TryGetValue(v.Id, out var row))
                _rows[v.Id] = row = new JobViewModel(v.Id) { Owner = this };
            row.Update(v, g.Batch.Name);
            rows.Add(row);
            switch (v.State)
            {
                case JobState.Done:
                    done++;
                    break;
                case JobState.Failed:
                    failed++;
                    break;
                case JobState.Stopped:
                    stopped++;
                    break;
            }
        }
        game.Progress = rows.Count == 0 ? 0 : rows.Average(r => r.Progress);
        var speed = g.Files.Sum(j => j.Speed);
        var eta = EstimateEta(g.Files, speed);
        game.Summary =
            $"{done}/{g.Files.Count} files"
            + (failed > 0 ? $" · {failed} failed" : "")
            + (stopped > 0 ? $" · {stopped} stopped" : "")
            + $" · {Format.Bytes(g.Files.Sum(j => j.Completed))}"
            + (speed > 0 ? $" · {Format.Speed(speed)}" : "")
            + (eta == NoEta ? "" : $" · {eta} left");
        game.HasFailed = failed + stopped > 0;
        game.Extract = g.ExtractStatus ?? (g.Batch.AutoExtract ? "Extracts when finished" : "");
        game.UpdateExtras(g.Files, g.Skipped);
        game.UpdateSections(rows);
        // Resets only when membership changes, so open expanders and scroll survive the 500 ms ticks.
        if (game.Files.SequenceEqual(rows))
            return;
        game.Files.Clear();
        rows.ForEach(game.Files.Add);
    }

    private const string NoEta = "--:--";

    /// <summary>
    /// Unresolved files have no size yet, so estimate from the average finished file.
    /// </summary>
    private static string EstimateEta(IReadOnlyList<JobView> jobs, long speed)
    {
        var done = jobs.Where(j => j.State is JobState.Done).ToList();
        if (done.Count == 0 || speed <= 0)
            return NoEta;
        var remaining = jobs.Count(j => !j.State.Terminal);
        var partial = jobs.Where(j => j.State is not JobState.Done).Sum(j => j.Completed);
        return Format.Eta(
            Math.Max(0, done.Average(j => (double)j.Total) * remaining - partial) / speed
        );
    }
}
