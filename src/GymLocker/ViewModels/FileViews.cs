using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;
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

/// <summary>One group of the File list: "Needs attention", "Downloading", "Queued" or "Done".</summary>
public sealed record FileSection(string Title, IReadOnlyList<JobViewModel> Files);

public partial class BatchViewModel
{
    private static readonly string[] SectionTitles =
    [
        "Needs attention",
        "Downloading",
        "Queued",
        "Done",
    ];
    private IReadOnlyList<string> _skipped = [];
    private List<string> _fileUrls = [];

    /// <summary>The file whose details show under the squares.</summary>
    [ObservableProperty]
    public partial JobViewModel? Selected { get; set; }

    /// <summary>The File list: only groups that have files, in a fixed order.</summary>
    public ObservableCollection<FileSection> Sections { get; } = [];

    [RelayCommand]
    private void SquareClick(JobViewModel file) => Selected = Selected == file ? null : file;

    public void UpdateSections(IReadOnlyList<JobViewModel> rows)
    {
        List<JobViewModel>[] groups =
        [
            [],
            [],
            [],
            [],
        ];
        foreach (var r in rows)
        {
            groups[
                r.State switch
                {
                    Failed or Stopped => 0,
                    Queued => 2,
                    Done => 3,
                    _ => 1,
                }
            ]
                .Add(r);
        }
        var want = groups
            .Select((files, i) => new FileSection(SectionTitles[i], files))
            .Where(s => s.Files.Count > 0)
            .ToList();
        // Resets only when a file moves between groups, so the list doesn't rebuild every 500 ms tick.
        if (
            !Sections
                .Select(s => s.Title)
                .SequenceEqual(want.Select(s => s.Title), StringComparer.Ordinal)
            || !Sections.SelectMany(s => s.Files).SequenceEqual(want.SelectMany(s => s.Files))
        )
        {
            Sections.Clear();
            want.ForEach(Sections.Add);
        }
        if (Selected is not null && !rows.Contains(Selected))
            Selected = null;
    }

    /// <summary>
    /// One toggle per extra the game has or left out. Rebuilt only when the game's files or skipped
    /// list change; the scheduler hands over a new skipped list only when it changes.
    /// </summary>
    public void UpdateExtras(IReadOnlyList<string> fileUrls, IReadOnlyList<string> skipped)
    {
        if (
            ReferenceEquals(skipped, _skipped)
            && fileUrls.SequenceEqual(_fileUrls, StringComparer.Ordinal)
        )
            return;
        _skipped = skipped;
        _fileUrls = [.. fileUrls];
        Extras.Clear();
        foreach (
            var group in LinkGroups
                .Group(fileUrls.Concat(skipped))
                .Where(g => g.Kind != LinkKind.Main)
        )
            Extras.Add(new(this, group, has: !group.Urls.Any(skipped.Contains)));
        HasExtras = Extras.Count > 0;
    }
}
