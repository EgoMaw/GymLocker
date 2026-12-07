using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core.Downloads;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.ViewModels;

// A game card's Files section (one square per file; a clicked square shows that file's details)
// and File list section (files grouped by what needs doing).

public partial class JobViewModel
{
    public const double SquareSize = 18;

    /// <summary>Row buttons sit inside nested templates, so they reach the main view model through this.</summary>
    public MainViewModel? Owner { get; init; }

    public bool ShowFailedMark => State is Failed;
    public bool ShowPausedMark => State is Paused;
    public bool ShowStoppedMark => State is Stopped;

    /// <summary>Queued is hollow; finished states are solid; the rest are faint behind the fill.</summary>
    public double BaseOpacity =>
        State switch
        {
            Queued => 0,
            Done or Failed => 1,
            _ => 0.15,
        };

    /// <summary>Progress, as the height of the fill rising from the bottom of the square.</summary>
    public double FillHeight =>
        State is Resolving or InAria2 or Stopped ? Progress / 100 * SquareSize : 0;

    public string? ErrorText => State is Failed f ? f.Error : null;

    /// <summary>"80.0% · 1.5 GB / 1.9 GB · 8.6 MB/s · 0:44 left": one line, so a row stays together.</summary>
    public string RowCaption =>
        string.Join(" · ", new[] { Status, SizeText, RateText }.Where(s => s.Length > 0));

    partial void OnStateChanged(JobState value)
    {
        OnPropertyChanged(nameof(ShowFailedMark));
        OnPropertyChanged(nameof(ShowPausedMark));
        OnPropertyChanged(nameof(ShowStoppedMark));
        OnPropertyChanged(nameof(BaseOpacity));
        OnPropertyChanged(nameof(FillHeight));
        OnPropertyChanged(nameof(ErrorText));
    }

    partial void OnProgressChanged(double value) => OnPropertyChanged(nameof(FillHeight));

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(RowCaption));

    partial void OnSizeTextChanged(string value) => OnPropertyChanged(nameof(RowCaption));

    partial void OnRateTextChanged(string value) => OnPropertyChanged(nameof(RowCaption));
}

public partial class BatchViewModel
{
    /// <summary>The file whose details show under the squares.</summary>
    [ObservableProperty]
    public partial JobViewModel? Selected { get; set; }

    public ObservableCollection<JobViewModel> Attention { get; } = [];
    public ObservableCollection<JobViewModel> Moving { get; } = [];
    public ObservableCollection<JobViewModel> Waiting { get; } = [];
    public ObservableCollection<JobViewModel> Finished { get; } = [];

    [ObservableProperty]
    public partial bool HasAttention { get; set; }

    [ObservableProperty]
    public partial bool HasMoving { get; set; }

    [ObservableProperty]
    public partial bool HasWaiting { get; set; }

    [ObservableProperty]
    public partial bool HasFinished { get; set; }

    [RelayCommand]
    private void SquareClick(JobViewModel file) => Selected = Selected == file ? null : file;

    public void UpdateSections(IReadOnlyList<JobViewModel> rows)
    {
        Sync(Attention, rows.Where(r => r.CanRetry));
        Sync(Moving, rows.Where(r => r.IsActive));
        Sync(Waiting, rows.Where(r => r.State is Queued));
        Sync(Finished, rows.Where(r => r.State is Done));
        (HasAttention, HasMoving, HasWaiting, HasFinished) = (
            Attention.Count > 0,
            Moving.Count > 0,
            Waiting.Count > 0,
            Finished.Count > 0
        );
        if (Selected is not null && !rows.Contains(Selected))
            Selected = null;
    }

    private static void Sync(
        ObservableCollection<JobViewModel> target,
        IEnumerable<JobViewModel> want
    )
    {
        var list = want.ToList();
        if (target.SequenceEqual(list))
            return;
        target.Clear();
        list.ForEach(target.Add);
    }
}
