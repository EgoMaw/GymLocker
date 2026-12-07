using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;

namespace GymLocker.ViewModels;

/// <summary>
/// One FitGirl extra (a voice language, bonus content, …) in the form, picked or left out.
/// </summary>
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

/// <summary>
/// An extra left out when a game was added, offered on the game card.
/// </summary>
public sealed record ExtraOffer(BatchViewModel Game, LinkGroup Group);

// The Extras section of the form: FitGirl's optional and language files, as toggles.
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
        var was = Extras.ToDictionary(c => c.Group.Key, c => c.Chosen, StringComparer.Ordinal);
        var groups = LinkGroups.Group(Links.ParseLinks(value).Links);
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

    /// <summary>
    /// Links of the extras left unchecked.
    /// </summary>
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

    /// <summary>
    /// Downloads an extra that was left out when the game was added, into the same game folder.
    /// </summary>
    [RelayCommand]
    private async Task AddExtraAsync(ExtraOffer offer)
    {
        if (!await EnsureReadyForAddAsync())
            return;
        Log.Info($"User added {offer.Group.Label} to {offer.Game.Name}");
        try
        {
            await _scheduler.AddBatchAsync(offer.Group.Urls, offer.Game.Batch);
        }
        catch (Exception e) when (e is Aria2Exception or IOException or HttpRequestException)
        {
            Log.Error("Starting the download engine failed", e);
            await _ui.ErrorReportAsync(
                "adding an extra to a game",
                $"{AppInfo.Name} couldn't start the download engine (aria2c or CamouBrowser). Install aria2 from your package manager, or check the log.",
                e.ToString()
            );
        }
    }
}
