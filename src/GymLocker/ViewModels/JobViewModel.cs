using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.ViewModels;

public partial class JobViewModel(int id) : ObservableObject
{
    public int Id { get; } = id;

    public string Url { get; private set; } = "";

    [ObservableProperty]
    public partial string FileName { get; set; } = "";

    [ObservableProperty]
    public partial string Game { get; set; } = "";

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial double Progress { get; set; }

    /// <summary>
    /// <c>Game_--_.part012.rar</c> → <c>part012.rar</c>; the game name is shown separately.
    /// </summary>
    [ObservableProperty]
    public partial string ShortName { get; set; } = "";

    [ObservableProperty]
    public partial string Percent { get; set; } = "–";

    [ObservableProperty]
    public partial string SizeText { get; set; } = "";

    [ObservableProperty]
    public partial string RateText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(CanPause),
        nameof(CanResume),
        nameof(CanRetry),
        nameof(IsActive),
        nameof(IsResolving)
    )]
    public partial JobState State { get; set; } = new Queued();

    public bool CanPause => State is Downloading;
    public bool CanResume => State is Paused;
    public bool CanRetry => State is Failed or Stopped;
    public bool IsActive => State is Resolving or InAria2;
    public bool IsResolving => State is Resolving;

    public void Update(JobView v, string game)
    {
        if (v.Url != Url || v.FileName != FileName)
        {
            Url = v.Url;
            FileName = v.FileName;
            var part = v.FileName.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
            var shortName = part > 0 ? v.FileName[(part + 1)..] : v.FileName;
            // An extra's parts restart at part1, so they need the extra's name to tell them apart.
            ShortName = LinkGroups.Group([v.Url])[0] switch
            {
                { Kind: LinkKind.Main } => shortName,
                var extra when part > 0 => $"{extra.Label} · {shortName}",
                var extra => extra.Label,
            };
        }
        Game = game;
        State = v.State;
        Status = v.Status;
        Progress =
            v.Total > 0 ? 100.0 * v.Completed / v.Total
            : v.State is Done ? 100
            : 0;
        Percent = v.Total > 0 && v.State is not Resolving ? $"{Progress:0}%" : "–";
        SizeText = v.Total > 0 ? $"{Format.Bytes(v.Completed)} / {Format.Bytes(v.Total)}" : "";
        RateText = v is { State: Downloading, Speed: > 0 }
            ? $"{Format.Speed(v.Speed)} · {Format.TimeLeft(v.Total - v.Completed, v.Speed)}"
            : "";
    }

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
