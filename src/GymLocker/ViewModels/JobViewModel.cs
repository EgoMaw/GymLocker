using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;

namespace GymLocker.ViewModels;

/// <summary>
/// One file row, updated in place from each scheduler snapshot.
/// </summary>
public partial class JobViewModel(int id) : ObservableObject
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
        nameof(IsResolving)
    )]
    public partial JobState State { get; set; }

    public bool CanPause => State == JobState.Downloading;
    public bool CanResume => State == JobState.Paused;
    public bool CanRetry => State is JobState.Error or JobState.Cancelled;
    public bool IsActive => State is JobState.Resolving or JobState.Downloading or JobState.Paused;
    public bool IsResolving => State == JobState.Resolving;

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
        var moving = v is { State: JobState.Downloading, Speed: > 0 };
        Percent = v.Total > 0 && v.State != JobState.Resolving ? $"{Progress:0}%" : "–";
        SizeText = v.Total > 0 ? $"{Format.Bytes(v.Completed)} / {Format.Bytes(v.Total)}" : "";
        RateText = moving
            ? $"{Format.Speed(v.Speed)} · {Format.TimeLeft(v.Total - v.Completed, v.Speed)}"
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
public partial class BatchViewModel(Batch batch) : ObservableObject
{
    public Batch Batch { get; } = batch;
    public string Name => Batch.Name;

    [ObservableProperty]
    public partial bool Renaming { get; set; }

    [ObservableProperty]
    public partial string Draft { get; set; } = "";

    [RelayCommand]
    public void StartRename()
    {
        Draft = Name;
        Renaming = true;
    }

    public async Task FinishRenameAsync(bool save)
    {
        if (!Renaming)
            return;
        Renaming = false;
        if (save && !string.IsNullOrWhiteSpace(Draft) && Draft.Trim() != Name)
        {
            await Owner.RenameGameAsync(this, Draft.Trim());
            OnPropertyChanged(nameof(Name));
        }
    }

    public string Folder => Batch.Folder;
    public System.Collections.ObjectModel.ObservableCollection<JobViewModel> Files { get; } = [];

    /// <summary>
    /// Flyout menus live outside the ListBox, so they reach the main view model through this.
    /// </summary>
    public required MainViewModel Owner { get; init; }

    /// <summary>
    /// Like <see cref="Hook"/>, saved with the queue on the next tick.
    /// </summary>
    public bool AutoExtract
    {
        get => Batch.AutoExtract;
        set
        {
            Batch.AutoExtract = value;
            OnPropertyChanged();
            if (Batch.ExtractStatus is null)
                Extract = value ? "Extracts when finished" : "";
        }
    }

    public bool DeleteAfter
    {
        get => Batch.DeleteAfter;
        set
        {
            Batch.DeleteAfter = value;
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    [ObservableProperty]
    public partial string Extract { get; set; } = "";

    [ObservableProperty]
    public partial bool HasFailed { get; set; }

    /// <summary>
    /// Saved with the queue on the next tick, since the scheduler hashes it.
    /// </summary>
    public string? Hook
    {
        get => Batch.Hook;
        set
        {
            Batch.Hook = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HookName));
        }
    }

    public bool HookWindow
    {
        get => Batch.HookWindow;
        set
        {
            Batch.HookWindow = value;
            OnPropertyChanged();
        }
    }

    public string? HookName => Hook is null ? null : Path.GetFileName(Hook);

    [RelayCommand]
    private void ClearHook() => Hook = null;
}
