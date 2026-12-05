using CommunityToolkit.Mvvm.ComponentModel;
using GymLocker.Core;

namespace GymLocker.ViewModels;

/// <summary>
/// One file row, updated in place from each scheduler snapshot.
/// </summary>
public partial class JobViewModel(int id) : ViewModelBase
{
    public int Id { get; } = id;

    [ObservableProperty]
    public partial string FileName { get; set; } = "";

    [ObservableProperty]
    public partial string Game { get; set; } = "";
    public Batch? Batch { get; private set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string Details { get; set; } = "";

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
        nameof(IsResolving),
        nameof(IsError)
    )]
    public partial JobState State { get; set; }

    public bool CanPause => State == JobState.Downloading;
    public bool CanResume => State == JobState.Paused;
    public bool CanRetry => State is JobState.Error or JobState.Cancelled;
    public bool IsActive => State is JobState.Resolving or JobState.Downloading or JobState.Paused;
    public bool IsResolving => State == JobState.Resolving;
    public bool IsError => State == JobState.Error;

    public void Update(JobView v)
    {
        Batch = v.Batch;
        FileName = v.FileName;
        var part = v.FileName.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
        ShortName = part > 0 ? v.FileName[(part + 1)..] : v.FileName;
        Game = v.Batch.Name;
        State = v.State;
        Status = v.Status;
        Progress =
            v.Total > 0 ? 100.0 * v.Completed / v.Total
            : v.State == JobState.Done ? 100
            : 0;
        var moving = v.State == JobState.Downloading && v.Speed > 0;
        Percent = v.Total > 0 && v.State != JobState.Resolving ? $"{Progress:0}%" : "–";
        SizeText =
            v.State == JobState.Error ? v.Error ?? ""
            : v.Total > 0 ? $"{Format.Bytes(v.Completed)} / {Format.Bytes(v.Total)}"
            : "";
        RateText = moving
            ? $"{Format.Speed(v.Speed)} · {Format.Eta((double)(v.Total - v.Completed) / v.Speed)} left"
            : "";
        Details = v.State switch
        {
            JobState.Error => v.Error ?? "",
            _ when v.Total == 0 => "",
            _ when moving =>
                $"{Format.Bytes(v.Completed)} of {Format.Bytes(v.Total)}  ·  {RateText}",
            _ => $"{Format.Bytes(v.Completed)} of {Format.Bytes(v.Total)}",
        };
    }
}

/// <summary>
/// One game: every file added together into one folder.
/// </summary>
public partial class BatchViewModel(Batch batch) : ViewModelBase
{
    public Batch Batch { get; } = batch;
    public string Name => Batch.Name;
    public string Folder => Batch.Folder;

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    [ObservableProperty]
    public partial string Extract { get; set; } = "";

    [ObservableProperty]
    public partial bool HasFailed { get; set; }
}
