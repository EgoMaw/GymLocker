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

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(CanPause),
        nameof(CanResume),
        nameof(CanRetry),
        nameof(IsActive)
    )]
    public partial JobState State { get; set; }

    public bool CanPause => State == JobState.Downloading;
    public bool CanResume => State == JobState.Paused;
    public bool CanRetry => State is JobState.Error or JobState.Cancelled;
    public bool IsActive => State is JobState.Resolving or JobState.Downloading or JobState.Paused;

    public void Update(JobView v)
    {
        Batch = v.Batch;
        FileName = v.FileName;
        Game = v.Batch.Name;
        State = v.State;
        Status = v.Status;
        Progress =
            v.Total > 0 ? 100.0 * v.Completed / v.Total
            : v.State == JobState.Done ? 100
            : 0;
        Details = v.State switch
        {
            JobState.Error => v.Error ?? "",
            _ when v.Total == 0 => "",
            JobState.Downloading when v.Speed > 0 =>
                $"{Format.Bytes(v.Completed)} of {Format.Bytes(v.Total)}  ·  {Format.Speed(v.Speed)}  ·  ETA {Format.Eta((double)(v.Total - v.Completed) / v.Speed)}",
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
