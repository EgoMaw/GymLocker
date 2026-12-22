using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;
using GymLocker.Core.Unpack;

namespace GymLocker.ViewModels;

public interface IUi
{
    Task<bool> ConfirmAsync(string title, string message);
    Task<(bool Ok, bool Checked)> ConfirmAsync(string title, string message, string checkbox);
    Task InfoAsync(string title, string message);
    Task ErrorReportAsync(string doing, string message, string details);
    Task<string?> PickFolderAsync(string start);
    Task<string?> PickFileAsync(string title, string? start);

    void Toast(NoticeKind kind, string message);

    /// <summary>In-app toast, plus a desktop notification while the window isn't active.</summary>
    void Notify(Notice notice, Action<NoticeActions> act);
    Task OpenAsync(string pathOrUrl);

    Task ShowHelpAsync(
        IReadOnlyList<(string Label, string Path)> folders,
        UpdateCheck.Release? update
    );
    Task ShowUpdateAsync(UpdateCheck.Release update);
    void Quit();
}

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IUi _ui;
    private readonly Scheduler _scheduler;

    public Settings Settings { get; }

    public MainViewModel(IUi ui, Settings settings)
    {
        _ui = ui;
        Settings = settings;
        Destination = settings.Destination;
        _scheduler = new Scheduler(settings);
        _scheduler.Changed += s => Dispatcher.UIThread.Post(() => Apply(s));
        _scheduler.Notice += n => Dispatcher.UIThread.Post(() => OnNotice(n));
    }

    /// 0 = FitGirl page, 1 = paste links.
    [ObservableProperty]
    public partial int SourceTab { get; set; }

    [ObservableProperty]
    public partial string FitGirlUrl { get; set; } = "";

    [ObservableProperty]
    public partial string LinksText { get; set; } = "";

    [ObservableProperty]
    public partial string Destination { get; set; }

    [ObservableProperty]
    public partial string Subfolder { get; set; } = "";

    [ObservableProperty]
    public partial string FetchNote { get; set; } = "";

    public int[] ConnectionChoices { get; } = [1, 2, 4, 8, 16];
    public int[] ConcurrentChoices { get; } = [2, 4, 6, 8, 12, 16];
    public int[] ResolverChoices { get; } = [1, 2, 3, 4];

    /// <summary>
    /// MB/s; 0 is no limit. Never null: the box spins from an empty value to its maximum, so a
    /// cleared box is put back to 0.
    /// </summary>
    public decimal? SpeedLimit
    {
        get => Settings.SpeedLimitMbps;
        set
        {
            Settings.SpeedLimitMbps = (int)(value ?? 0);
            _ = _scheduler.SetSpeedLimitAsync();
            if (value is null)
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SpeedLimit)));
        }
    }

    /// <summary>Names a Speed setting changed mid-download that only the next engine start picks up.</summary>
    [ObservableProperty]
    public partial string SpeedNote { get; set; } = "";

    partial void OnRunningChanged(bool value) => SpeedNote = "";

    public int Connections
    {
        get => Settings.ConnectionsPerFile;
        set
        {
            Settings.ConnectionsPerFile = value;
            if (Running)
                SpeedNote = "Connections per file changes when downloads next start.";
        }
    }

    public int Concurrent
    {
        get => Settings.ConcurrentFiles;
        set
        {
            Settings.ConcurrentFiles = value;
            _ = _scheduler.SetConcurrentFilesAsync();
        }
    }

    public int Resolvers
    {
        get => Settings.ResolverWorkers;
        set
        {
            Settings.ResolverWorkers = value;
            if (Running)
                SpeedNote = "Link resolvers change when downloads next start.";
        }
    }

    public bool AutoReresolve
    {
        get => Settings.AutoReresolve;
        set => Settings.AutoReresolve = value;
    }

    public bool AutoExtract
    {
        get => Settings.AutoExtract;
        set
        {
            Settings.AutoExtract = value;
            OnPropertyChanged();
        }
    }

    public bool DeleteAfter
    {
        get => Settings.DeleteArchivesAfter;
        set => Settings.DeleteArchivesAfter = value;
    }

    public string? DefaultHook
    {
        get => Settings.DefaultHook;
        set
        {
            Settings.DefaultHook = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            OnPropertyChanged();
        }
    }

    public bool ShowHookWindow
    {
        get => Settings.ShowHookWindow;
        set => Settings.ShowHookWindow = value;
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    [RelayCommand]
    private async Task BrowseHookAsync()
    {
        if (await _ui.PickFileAsync("Choose a program to run when done", DefaultHook) is { } path)
            DefaultHook = path;
    }

    [RelayCommand]
    private void ClearHook() => DefaultHook = null;

    /// <summary>
    /// Brings back the saved download list, then checks what's ready. Nothing downloads by itself:
    /// the browser is only fetched when the user clicks Download in the welcome card.
    /// </summary>
    public async Task StartAsync()
    {
        Log.Info($"{Log.Environment} starting");
        if (Settings.CheckForUpdates)
            _ = CheckForUpdateAsync();
        Peak = $"peak {Format.Speed(Settings.PeakSpeedBps)}";
        await CheckReadinessAsync();
        if (!Settings.Onboarded && ExtractMissing)
            AutoExtract = false; // first run without an extract tool: don't promise an extract that will fail
        WelcomeOpen = !Settings.Onboarded || !_browser.Usable;
        if (_scheduler.RestoredUnfinished == 0)
            return;
        // Unfinished games and nothing to set up: land where Resume / retry lives.
        if (!WelcomeOpen && Aria2Row == RowState.Ok)
            ViewTab = 1;
        var left = _scheduler.RestoredUnfinished;
        _ui.Toast(
            NoticeKind.Info,
            $"{left} file{(left == 1 ? "" : "s")} didn't finish last time. Click Retry all to continue."
        );
    }

    /// <summary>A page from the command line or a second launch; empty when there was none.</summary>
    public void OpenPage(string url)
    {
        if (url.Length == 0)
            return;
        FitGirlUrl = url;
        SourceTab = 0;
        if (FetchCommand.CanExecute(null)) // a fetch may be running
            FetchCommand.Execute(null);
    }

    /// <summary>Runs a command that may start the engine. False after telling the user it couldn't.</summary>
    private async Task<bool> StartingEngineAsync(string doing, Func<Task> act)
    {
        try
        {
            await act();
            return true;
        }
        catch (Exception e)
            when (e
                    is Aria2Exception
                        or IOException
                        or HttpRequestException
                        or OperationCanceledException
                        or System.ComponentModel.Win32Exception
            )
        {
            Log.Error("Starting the download engine failed", e);
            await _ui.ErrorReportAsync(
                doing,
                "Couldn't start downloading. Check the log.",
                e.ToString()
            );
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        ShuttingDown = true;
        _setupCts?.Cancel();
        Settings.Save();
        await _scheduler.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    [RelayCommand]
    private async Task FetchAsync()
    {
        var url = FitGirlUrl.Trim();
        if (!Links.IsFitGirlPage(url))
        {
            await _ui.InfoAsync("Not a FitGirl page", "Paste a FitGirl game page address.");
            return;
        }

        FetchNote = "Fetching…";
        Log.Info($"Fetching links from {url}");
        try
        {
            var r = await Scraper.FetchAsync(url, CancellationToken.None);
            LinksText = string.Join('\n', r.Links);
            Subfolder = Links.GameTitleFromLinks(r.Links) ?? r.Title ?? "";
            FetchNote = $"{r.Links.Count} links found";
            Log.Info($"Fetched {r.Links.Count} links, title \"{r.Title}\"");
            SourceTab = 1;
        }
        catch (InvalidOperationException e)
        {
            FetchNote = "";
            Log.Warn($"No links on {url}: {e.Message}");
            await _ui.InfoAsync(
                "No links found",
                "That page has no download links. Use a game page, not the homepage or an 'upcoming' post."
            );
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            FetchNote = "";
            Log.Error("Fetching FitGirl page failed", e);
            await _ui.ErrorReportAsync(
                "fetching links from a FitGirl page",
                $"{AppInfo.Name} couldn't open that page. Check that you are online, then try again.",
                e.ToString()
            );
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await _ui.PickFolderAsync(Destination) is { } dir)
            Destination = dir;
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        var (urls, skipped) = Links.ParseLinks(LinksText);
        if (urls.Count == 0)
        {
            await _ui.InfoAsync(
                "No links",
                SourceTab == 0
                    ? "Click Fetch links first, or switch to Links."
                    : "Paste at least one fuckingfast.co link."
            );
            return;
        }
        if (await LeaveOutExtrasAsync(urls) is not { } extras)
            return;
        if (await PrepareFolderAsync(urls) is not { } folder || !await EnsureReadyForAddAsync())
            return;
        var added = await StartingEngineAsync("starting the downloads", async () =>
        {
            var r = await _scheduler.AddBatchAsync(
                urls,
                new Batch(
                    Path.GetFileName(folder),
                    folder,
                    AutoExtract,
                    DeleteAfter,
                    DefaultHook,
                    ShowHookWindow
                ),
                extras
            );
            Log.Info(
                $"Added {Path.GetFileName(folder)}: {r.Queued} new, {r.Requeued} re-queued, {r.Skipped} already listed, {skipped} bad line(s)"
            );
            if (r.Skipped > 0)
                _ui.Toast(
                    NoticeKind.Info,
                    r.Queued + r.Requeued == 0
                        ? "All of those links are already in the list."
                        : $"{r.Skipped} link(s) were already in the list and were skipped."
                );
        });
        if (!added)
            return;

        FitGirlUrl = LinksText = Subfolder = FetchNote = "";
        SourceTab = 0;
        OnFirstGameAdded();
        if (skipped > 0)
            _ui.Toast(
                NoticeKind.Info,
                $"Skipped {skipped} line(s) that weren't fuckingfast.co links."
            );
    }

    /// <summary>
    /// The game's folder, made inside Save to, or null after telling the user what's wrong.
    /// </summary>
    private async Task<string?> PrepareFolderAsync(IReadOnlyList<string> urls)
    {
        if (string.IsNullOrWhiteSpace(Destination))
        {
            await _ui.InfoAsync("No folder", "Choose where to save the game.");
            return null;
        }
        try
        {
            var folder = Links.GameFolder(
                ExpandHome(Destination.Trim()),
                Links.BatchFolderName(urls, Subfolder)
            );
            Settings.Destination = Destination.Trim();
            Settings.Save(); // also saved on close; saving here keeps the folder choice if the app crashes mid-download
            return folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _ui.InfoAsync("Can't use that folder", e.Message);
            return null;
        }
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        Log.Info(Paused ? "User resumed all" : "User paused all");
        if (Paused)
            await _scheduler.ResumeAllAsync();
        else
            await _scheduler.PauseAllAsync();
    }

    [RelayCommand]
    private async Task CancelAllAsync()
    {
        if (!Running)
            return;
        if (
            await _ui.ConfirmAsync(
                "Cancel all downloads?",
                "Partial files are kept. Click Retry all to continue later."
            )
        )
        {
            Log.Info("User cancelled all downloads");
            await _scheduler.CancelAllAsync();
        }
    }

    [RelayCommand]
    private Task ClearFinishedAsync() => _scheduler.ClearFinishedAsync();

    [RelayCommand]
    private Task PauseAsync(JobViewModel job) => _scheduler.PauseAsync(job.Id);

    [RelayCommand]
    private Task ResumeAsync(JobViewModel job) => _scheduler.ResumeAsync(job.Id);

    [RelayCommand]
    private Task RetryAsync(JobViewModel job) => RetryingAsync(() => _scheduler.RetryAsync(job.Id));

    [RelayCommand]
    private Task RetryFailedAsync(BatchViewModel game)
    {
        var failed = game.Files.Where(j => j.CanRetry).ToList();
        Log.Info($"User retried {failed.Count} file(s) in {game.Name}");
        return RetryingAsync(async () =>
        {
            foreach (var j in failed)
                await _scheduler.RetryAsync(j.Id);
        });
    }

    [RelayCommand]
    private Task RetryAllAsync()
    {
        Log.Info("User retried every stopped or failed file");
        return RetryingAsync(_scheduler.RetryAllAsync);
    }

    private async Task RetryingAsync(Func<Task> retry)
    {
        if (await EnsureReadyForAddAsync())
            await StartingEngineAsync("retrying the downloads", retry);
    }

    [RelayCommand]
    private Task OpenFolderAsync(BatchViewModel game) => _ui.OpenAsync(game.Folder);

    [RelayCommand]
    private Task DownloadFirstAsync(BatchViewModel game)
    {
        Log.Info($"User moved {game.Name} to the front");
        return _scheduler.DownloadFirstAsync(game.Id);
    }

    [RelayCommand]
    private async Task RemoveGameAsync(BatchViewModel game)
    {
        var (ok, delete) = await _ui.ConfirmAsync(
            $"Remove \"{game.Name}\"?",
            "Are you sure you want to remove this game? Any unfinished downloads may be lost.",
            "Also delete the downloaded .rar files"
        );
        if (ok)
            await _scheduler.RemoveGameAsync(game.Id, delete);
    }

    [RelayCommand]
    private async Task PickGameHookAsync(BatchViewModel game)
    {
        if (
            await _ui.PickFileAsync("Choose a program to run when done", game.Batch.Hook) is
            { } path
        )
            game.Hook = path;
    }

    [RelayCommand]
    private async Task ExtractNowAsync(BatchViewModel game)
    {
        if (Extractor.FindTool() is null)
        {
            await _ui.InfoAsync("Can't extract", "No extract tool found. See Setup.");
            return;
        }

        Log.Info($"User extracted {game.Name}");
        await _scheduler.ExtractNowAsync(game.Id);
    }

    [RelayCommand]
    private Task RunHookNowAsync(BatchViewModel game) => _scheduler.RunHookNowAsync(game.Id);

    public Task UpdateGameAsync(int id, Batch batch) => _scheduler.UpdateGameAsync(id, _ => batch);

    [RelayCommand]
    private Task OpenSaveToAsync() => _ui.OpenAsync(ExpandHome(Destination.Trim()));

    [RelayCommand]
    private Task HelpAsync() => _ui.ShowHelpAsync(Folders(), _update);

    [RelayCommand]
    private async Task RemoveAppDataAsync()
    {
        if (
            !await _ui.ConfirmAsync(
                "Remove app data?",
                $"Downloaded games stay. {AppInfo.Name} closes after."
            )
        )
            return;
        Log.Info("User removed app data");
        RemoveDataOnExit = true;
        _ui.Quit();
    }

    /// <summary>Set by Remove app data: the window deletes it after shutting down.</summary>
    public bool RemoveDataOnExit { get; private set; }

    private void OnNotice(Notice n)
    {
        if (n.Game is { } id)
            _ui.Notify(n, action => Act(id, action));
        else
            _ui.Toast(n.Kind, n.Text);
    }

    // Through the commands, so failures surface the same way as from the game card buttons.
    private void Act(int id, NoticeActions action)
    {
        if (!_batches.TryGetValue(id, out var game))
            return;
        IRelayCommand<BatchViewModel>? command = action switch
        {
            NoticeActions.Retry => RetryFailedCommand,
            NoticeActions.Install => RunHookNowCommand,
            NoticeActions.OpenFolder => OpenFolderCommand,
            _ => null,
        };
        command?.Execute(game);
    }

    public void NoteHiddenInTray() =>
        _ui.Notify(
            new Notice(
                NoticeKind.Info,
                $"Still {(Running ? "downloading" : "extracting")}. {AppInfo.Name} is in the tray."
            ),
            _ => { }
        );

    /// <summary>Downloading or extracting: closing hides to the tray, quitting asks first.</summary>
    public bool Busy => Running || Extracting is not null;

    private UpdateCheck.Release? _update;

    private async Task CheckForUpdateAsync()
    {
        try
        {
            _update = await UpdateCheck.NewerAsync(CancellationToken.None);
        }
        catch (Exception e)
            when (e
                    is HttpRequestException
                        or OperationCanceledException
                        or JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
            )
        {
            Log.Warn($"Update check failed: {e.Message}");
            return;
        }
        if (_update is { } u)
        {
            Log.Info($"Update available: {u.Version}");
            await _ui.ShowUpdateAsync(u);
        }
    }

    private static List<(string Label, string Path)> Folders()
    {
        var folders = new List<(string, string)>
        {
            ("Settings and queue", AppInfo.ConfigDir),
            ("Logs", AppInfo.LogDir),
            ("App data", AppInfo.DataDir),
        };
        return folders;
    }

    [RelayCommand]
    private async Task SpeedTestAsync()
    {
        SpeedTestLabel = "Testing…";
        try
        {
            var (peak, avg) = await SpeedTest.RunAsync(
                new Progress<long>(bps => SpeedTestLabel = $"Testing… {Format.Speed(bps)}"),
                CancellationToken.None
            );
            Log.Info($"Speed test: peak {Format.Speed(peak)}, average {Format.Speed(avg)}");
            await _ui.InfoAsync(
                "Connection test",
                $"Peak {Format.Speed(peak)}, average {Format.Speed(avg)} from Cloudflare.\n\n"
                    + "This is your internet's top speed. If downloads are much slower, the file host may be the bottleneck."
            );
        }
        catch (Exception e) when (e is Aria2Exception or IOException or HttpRequestException)
        {
            Log.Warn($"Speed test failed: {e.Message}");
            await _ui.InfoAsync("Connection test failed", e.Message);
        }
        finally
        {
            SpeedTestLabel = "Test my connection";
        }
    }

    public Task<bool> ConfirmQuitAsync() =>
        Running
            ? _ui.ConfirmAsync(
                "Quit while downloading?",
                "Partial files are kept. Click Retry all next time to continue."
            )
        : Extracting is not null
            ? _ui.ConfirmAsync(
                "Quit while extracting?",
                "Quitting now will stop the extraction. You can restart it later."
            )
        : Task.FromResult(true);
}
