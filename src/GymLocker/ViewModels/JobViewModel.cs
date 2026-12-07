using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using static GymLocker.Core.Downloads.JobState;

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
        FileName = v.FileName;
        var part = v.FileName.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
        ShortName = part > 0 ? v.FileName[(part + 1)..] : v.FileName;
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
}

/// <summary>
/// One game: every file added together into one folder. Option changes go to the scheduler; the
/// next snapshot confirms them.
/// </summary>
public partial class BatchViewModel(int id, Batch batch) : ObservableObject
{
    public int Id { get; } = id;

    /// <summary>
    /// Flyout menus live outside the ListBox, so they reach the main view model through this.
    /// </summary>
    public required MainViewModel Owner { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(Name),
        nameof(Folder),
        nameof(AutoExtract),
        nameof(DeleteAfter),
        nameof(Hook),
        nameof(HookName),
        nameof(HookWindow)
    )]
    public partial Batch Batch { get; set; } = batch;

    public string Name => Batch.Name;
    public string Folder => Batch.Folder;
    public string? HookName => Hook is null ? null : Path.GetFileName(Hook);
    public ObservableCollection<JobViewModel> Files { get; } = [];
    public ObservableCollection<ExtraOffer> Extras { get; } = [];

    [ObservableProperty]
    public partial bool HasExtras { get; set; }

    public bool AutoExtract
    {
        get => Batch.AutoExtract;
        set => Change(Batch with { AutoExtract = value });
    }

    public bool DeleteAfter
    {
        get => Batch.DeleteAfter;
        set => Change(Batch with { DeleteAfter = value });
    }

    public string? Hook
    {
        get => Batch.Hook;
        set => Change(Batch with { Hook = value });
    }

    public bool HookWindow
    {
        get => Batch.HookWindow;
        set => Change(Batch with { HookWindow = value });
    }

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    [ObservableProperty]
    public partial string Extract { get; set; } = "";

    [ObservableProperty]
    public partial bool HasFailed { get; set; }

    [ObservableProperty]
    public partial bool Renaming { get; set; }

    [ObservableProperty]
    public partial string Draft { get; set; } = "";

    private void Change(Batch next)
    {
        if (next == Batch)
            return;
        Batch = next;
        _ = Owner.UpdateGameAsync(Id, next);
    }

    [RelayCommand]
    private void ClearHook() => Hook = null;

    [RelayCommand]
    public void StartRename()
    {
        Draft = Name;
        Renaming = true;
    }

    public void FinishRename(bool save)
    {
        if (!Renaming)
            return;
        Renaming = false;
        if (save && !string.IsNullOrWhiteSpace(Draft) && Draft.Trim() != Name)
        {
            Log.Info($"User renamed {Name} to {Draft.Trim()}");
            Change(Batch with { Name = Draft.Trim() });
        }
    }
}
