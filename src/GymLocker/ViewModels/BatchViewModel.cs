using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.ViewModels;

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
    public ObservableCollection<GameExtra> Extras { get; } = [];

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

    private static readonly string[] SectionTitles =
    [
        "Needs attention",
        "Downloading",
        "Queued",
        "Done",
    ];
    private IReadOnlyList<string> _skipped = [];
    private List<string> _fileUrls = [];

    [ObservableProperty]
    public partial JobViewModel? Selected { get; set; }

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
    public void UpdateExtras(IReadOnlyList<JobView> files, IReadOnlyList<string> skipped)
    {
        if (
            ReferenceEquals(skipped, _skipped)
            && files.Select(f => f.Url).SequenceEqual(_fileUrls, StringComparer.Ordinal)
        )
            return;
        _skipped = skipped;
        _fileUrls = [.. files.Select(f => f.Url)];
        Extras.Clear();
        foreach (
            var group in LinkGroups
                .Group(_fileUrls.Concat(skipped))
                .Where(g => g.Kind != LinkKind.Main)
        )
            Extras.Add(new(this, group, has: !group.Urls.Any(skipped.Contains)));
        HasExtras = Extras.Count > 0;
    }
}

public sealed record FileSection(string Title, IReadOnlyList<JobViewModel> Files);

/// <summary>
/// One extra on a game card: on when the game has its files, off when it was left out or removed.
/// </summary>
public sealed partial class GameExtra(BatchViewModel game, LinkGroup group, bool has)
    : ObservableObject
{
    public BatchViewModel Game { get; } = game;
    public LinkGroup Group { get; } = group;

    [ObservableProperty]
    public partial bool Has { get; set; } = has;

    public void Refresh() => OnPropertyChanged(nameof(Has));
}
