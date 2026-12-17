using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;

namespace GymLocker.ViewModels;

public partial class ExtraChoice(LinkGroup group, bool chosen) : ObservableObject
{
    public LinkGroup Group { get; } = group;

    /// <summary>"Japanese voices" → "Japanese": the Voices heading already says what it is.</summary>
    public string ShortLabel =>
        Group.Label.EndsWith(" voices", StringComparison.Ordinal) ? Group.Label[..^7] : Group.Label;

    public string Detail => Group.Urls.Count == 1 ? "1 file" : $"{Group.Urls.Count} files";

    [ObservableProperty]
    public partial bool Chosen { get; set; } = chosen;
}

public partial class MainViewModel
{
    [ObservableProperty]
    public partial bool HasExtras { get; set; }

    [ObservableProperty]
    public partial bool HasLanguages { get; set; }

    [ObservableProperty]
    public partial bool HasOptionals { get; set; }

    [ObservableProperty]
    public partial string ExtrasSummary { get; set; } = "";

    public ObservableCollection<ExtraChoice> Languages { get; } = [];
    public ObservableCollection<ExtraChoice> Optionals { get; } = [];

    private IEnumerable<ExtraChoice> Extras => Languages.Concat(Optionals);

    partial void OnLinksTextChanged(string value)
    {
        var groups = LinkGroups.Group(Links.ParseLinks(value).Links);
        // Most keystrokes don't touch an extra's links: keep the toggles as they are.
        if (
            groups
                .Where(g => g.Kind != LinkKind.Main)
                .SelectMany(g => g.Urls)
                .SequenceEqual(Extras.SelectMany(c => c.Group.Urls), StringComparer.Ordinal)
        )
            return;
        var was = Extras.ToDictionary(c => c.Group.Key, c => c.Chosen, StringComparer.Ordinal);
        // English voices start on: most players want them and the installer may need one language.
        Fill(Languages, groups.Where(g => g.Kind == LinkKind.Language), was, g =>
            g.Key.StartsWith("english", StringComparison.Ordinal)
        );
        Fill(Optionals, groups.Where(g => g.Kind == LinkKind.Optional), was, _ => false);
        HasLanguages = Languages.Count > 0;
        HasOptionals = Optionals.Count > 0;
        HasExtras = HasLanguages || HasOptionals;
        UpdateExtrasSummary();
    }

    private void Fill(
        ObservableCollection<ExtraChoice> target,
        IEnumerable<LinkGroup> groups,
        Dictionary<string, bool> was,
        Func<LinkGroup, bool> byDefault
    )
    {
        target.Clear();
        foreach (var g in groups)
        {
            var choice = new ExtraChoice(g, was.TryGetValue(g.Key, out var on) ? on : byDefault(g));
            choice.PropertyChanged += (_, _) => UpdateExtrasSummary();
            target.Add(choice);
        }
    }

    private void UpdateExtrasSummary()
    {
        var all = Extras.ToList();
        ExtrasSummary = $"{all.Count(c => c.Chosen)} of {all.Count} extras";
    }

    private List<string> SkippedExtras() =>
        [.. Extras.Where(c => !c.Chosen).SelectMany(c => c.Group.Urls)];

    /// <summary>
    /// Takes the unchecked extras out of <paramref name="urls"/> and returns them; null, after
    /// telling the user, when nothing is left to download.
    /// </summary>
    private async Task<List<string>?> LeaveOutExtrasAsync(List<string> urls)
    {
        var extras = SkippedExtras();
        urls.RemoveAll(extras.Contains);
        if (urls.Count > 0)
            return extras;
        await _ui.InfoAsync("Nothing to download", "Turn on at least one extra.");
        return null;
    }

    [RelayCommand]
    private Task ToggleExtraAsync(GameExtra extra) =>
        extra.Has ? RemoveExtraAsync(extra) : AddExtraAsync(extra);

    private async Task RemoveExtraAsync(GameExtra extra)
    {
        var downloaded = extra.Game.Files.Any(f =>
            f.Progress > 0 && extra.Group.Urls.Contains(f.Url, StringComparer.Ordinal)
        );
        if (
            downloaded
            && !await _ui.ConfirmAsync(
                $"Remove {extra.Group.Label}?",
                "The downloaded files for this extra are deleted."
            )
        )
        {
            extra.Refresh();
            return;
        }
        Log.Info($"User removed {extra.Group.Label} from {extra.Game.Name}");
        await _scheduler.RemoveFilesAsync(extra.Game.Id, extra.Group.Urls);
    }

    private async Task AddExtraAsync(GameExtra extra)
    {
        if (!await EnsureReadyForAddAsync())
        {
            extra.Refresh();
            return;
        }
        Log.Info($"User added {extra.Group.Label} to {extra.Game.Name}");
        var added = await StartingEngineAsync("adding an extra to a game", () =>
            _scheduler.AddBatchAsync(extra.Group.Urls, extra.Game.Batch)
        );
        if (!added)
            extra.Refresh();
    }
}
