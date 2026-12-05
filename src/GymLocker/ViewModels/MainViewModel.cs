using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using Microsoft.Playwright;

namespace GymLocker.ViewModels;

/// <summary>
/// What the view model needs from the window: dialogs, pickers, toasts.
/// </summary>
public interface IUi
{
    Task<bool> ConfirmAsync(string title, string message);
    Task<(bool Ok, bool Checked)> ConfirmAsync(string title, string message, string checkbox);
    Task InfoAsync(string title, string message);
    Task ErrorReportAsync(string doing, string message, string details);
    Task<string?> PickFolderAsync(string start);
    Task<string?> PickFileAsync(string title, string? start);
    void Toast(NoticeKind kind, string message);
    Task OpenAsync(string pathOrUrl);
    Task ShowHelpAsync(IReadOnlyList<(string Label, string Path)> folders);
}

public partial class MainViewModel : ViewModelBase, IAsyncDisposable
{
    private readonly IUi _ui;
    private readonly Dictionary<int, JobViewModel> _rows = new();
    private readonly Dictionary<Batch, BatchViewModel> _batches = new();
    private readonly HashSet<int> _activeIds = [];
    private Scheduler? _scheduler;

    public Settings Settings { get; }

    public MainViewModel(IUi ui, Settings settings)
    {
        _ui = ui;
        Settings = settings;
        Destination = settings.Destination;
    }

    // ------------------------------------------------------------------ form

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

    public int Connections
    {
        get => Settings.ConnectionsPerFile;
        set => Settings.ConnectionsPerFile = value;
    }

    public int Concurrent
    {
        get => Settings.ConcurrentFiles;
        set => Settings.ConcurrentFiles = value;
    }

    public int Resolvers
    {
        get => Settings.ResolverWorkers;
        set => Settings.ResolverWorkers = value;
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

    [RelayCommand]
    private async Task BrowseHookAsync()
    {
        if (await _ui.PickFileAsync("Choose a program to run when done", DefaultHook) is { } path)
            DefaultHook = path;
    }

    [RelayCommand]
    private void ClearHook() => DefaultHook = null;

    // ------------------------------------------------------------------ dashboard

    public ObservableCollection<JobViewModel> AllJobs { get; } = [];
    public ObservableCollection<JobViewModel> ActiveJobs { get; } = [];
    public ObservableCollection<BatchViewModel> Games { get; } = [];

    [ObservableProperty]
    public partial string Speed { get; set; } = Format.Speed(0);

    [ObservableProperty]
    public partial string Peak { get; set; } = "peak –";

    [ObservableProperty]
    public partial string Eta { get; set; } = "--:--";

    [ObservableProperty]
    public partial string Files { get; set; } = "0/0";

    [ObservableProperty]
    public partial string FilesNote { get; set; } = "–";

    [ObservableProperty]
    public partial string Downloaded { get; set; } = Format.Bytes(0);

    [ObservableProperty]
    public partial bool Running { get; set; }

    [ObservableProperty]
    public partial bool Paused { get; set; }

    [ObservableProperty]
    public partial bool Empty { get; set; } = true;

    [ObservableProperty]
    public partial string SpeedTestLabel { get; set; } = "Test my connection";

    /// <summary>
    /// Right-side tab: 0 Active, 1 All files, 2 Games.
    /// </summary>
    [ObservableProperty]
    public partial int ViewTab { get; set; }

    /// <summary>
    /// True while closing: the window shows a "stopping downloads" overlay until shutdown finishes.
    /// </summary>
    [ObservableProperty]
    public partial bool ShuttingDown { get; set; }

    // ------------------------------------------------------------------ startup / shutdown

    /// <summary>
    /// Brings back the saved download list, then checks what's ready. Nothing downloads by itself:
    /// the browser is only fetched when the user clicks Download in the welcome card.
    /// </summary>
    public async Task StartAsync()
    {
        Log.Info($"{Log.Environment} starting");
        Peak = $"peak {Format.Speed(Settings.PeakSpeedBps)}";
        var scheduler = CreateScheduler();
        await CheckReadinessAsync();
        if (!Settings.Onboarded && UnzipMissing)
            AutoExtract = false; // first run without an unzip tool: don't promise an unzip that will fail
        WelcomeOpen = !Settings.Onboarded || !_browser.Usable;
        if (scheduler.RestoredUnfinished == 0)
            return;
        // Unfinished games and nothing to set up: land where Resume / retry lives.
        if (!WelcomeOpen && Aria2Row == RowState.Ok)
            ViewTab = 2;
        _ui.Toast(
            NoticeKind.Info,
            $"{scheduler.RestoredUnfinished} file(s) didn't finish last time. Click Resume / retry on the game to continue."
        );
    }

    public async ValueTask DisposeAsync()
    {
        ShuttingDown = true;
        _setupCts?.Cancel();
        Settings.Save();
        if (_scheduler is not null)
            await _scheduler.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private Scheduler CreateScheduler()
    {
        _scheduler = new Scheduler(Settings);
        _scheduler.Changed += s => Dispatcher.UIThread.Post(() => Apply(s));
        _scheduler.Notice += (k, m) => Dispatcher.UIThread.Post(() => _ui.Toast(k, m));
        return _scheduler;
    }

    // ------------------------------------------------------------------ commands

    [RelayCommand]
    private async Task FetchAsync()
    {
        var url = FitGirlUrl.Trim();
        if (!Links.IsFitGirlPage(url))
        {
            await _ui.InfoAsync(
                "Not a FitGirl page",
                "Paste a FitGirl game page address."
            );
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
        catch (Exception e)
            when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            FetchNote = "";
            Log.Error("Fetching FitGirl page failed", e);
            await _ui.ErrorReportAsync(
                "fetching links from a FitGirl page",
                $"{AppInfo.Name} couldn't get the download links from that page. {e.Message}\n\n"
                    + "Make sure the address is a FitGirl game page (not the homepage or an 'upcoming' post) and that you are online.",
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
                    ? "Click Fetch links first, or switch to Paste links."
                    : "Paste at least one fuckingfast.co link."
            );
            return;
        }

        if (string.IsNullOrWhiteSpace(Destination))
        {
            await _ui.InfoAsync("No folder", "Choose where to save the game.");
            return;
        }

        string folder;
        try
        {
            var root = ExpandHome(Destination.Trim());
            folder = Links.GameFolder(root, Links.BatchFolderName(urls, Subfolder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _ui.InfoAsync("Can't use that folder", e.Message);
            return;
        }

        Settings.Destination = Destination.Trim();
        Settings.Save(); // also saved on close; saving here keeps the folder choice if the app crashes mid-download

        if (_scheduler is not { } scheduler || !await EnsureReadyForAddAsync())
            return;
        try
        {
            var r = await scheduler.AddBatchAsync(
                urls,
                new Batch(Path.GetFileName(folder), folder, AutoExtract, DeleteAfter, DefaultHook)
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
        }
        catch (Exception e)
            when (e is Aria2Exception or IOException or HttpRequestException or PlaywrightException)
        {
            Log.Error("Starting the download engine failed", e);
            await _ui.ErrorReportAsync(
                "starting the downloads",
                $"{AppInfo.Name} couldn't start its download engine (aria2c or CamouBrowser). Install aria2 from your package manager, or check the log.",
                e.ToString()
            );
            return;
        }

        FitGirlUrl = LinksText = Subfolder = FetchNote = "";
        SourceTab = 0;
        OnFirstGameAdded();
        if (skipped > 0)
            _ui.Toast(
                NoticeKind.Info,
                $"Skipped {skipped} line(s) that weren't fuckingfast links."
            );
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        if (_scheduler is null)
            return;
        Log.Info(Paused ? "User resumed all" : "User paused all");
        if (Paused)
            await _scheduler.ResumeAllAsync();
        else
            await _scheduler.PauseAllAsync();
    }

    [RelayCommand]
    private async Task CancelAllAsync()
    {
        if (_scheduler is null || !Running)
            return;
        if (
            await _ui.ConfirmAsync(
                "Cancel all downloads?",
                "Partial files are kept, so adding the same links again resumes where they stopped."
            )
        )
        {
            Log.Info("User cancelled all downloads");
            await _scheduler.CancelAllAsync();
        }
    }

    [RelayCommand]
    private Task ClearFinishedAsync() => _scheduler?.ClearFinishedAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task PauseAsync(JobViewModel job) =>
        _scheduler?.PauseAsync(job.Id) ?? Task.CompletedTask;

    [RelayCommand]
    private Task ResumeAsync(JobViewModel job) =>
        _scheduler?.ResumeAsync(job.Id) ?? Task.CompletedTask;

    [RelayCommand]
    private Task RetryAsync(JobViewModel job) =>
        _scheduler?.RetryAsync(job.Id) ?? Task.CompletedTask;

    [RelayCommand]
    private async Task RetryFailedAsync(BatchViewModel game)
    {
        if (_scheduler is null)
            return;
        var failed = AllJobs.Where(j => j.CanRetry && j.Batch == game.Batch).ToList();
        Log.Info($"User retried {failed.Count} file(s) in {game.Name}");
        foreach (var j in failed)
            await _scheduler.RetryAsync(j.Id);
    }

    [RelayCommand]
    private Task OpenFolderAsync(BatchViewModel game) => _ui.OpenAsync(game.Folder);

    [RelayCommand]
    private async Task RemoveGameAsync(BatchViewModel game)
    {
        if (_scheduler is null)
            return;
        var (ok, delete) = await _ui.ConfirmAsync(
            $"Remove \"{game.Name}\"?",
            "Downloads for this game stop. The unzipped game is never touched.",
            "Also delete the downloaded .rar files"
        );
        if (ok)
            await _scheduler.RemoveBatchAsync(game.Batch, delete);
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
    private Task OpenSaveToAsync() => OpenCreatingAsync(ExpandHome(Destination.Trim()));

    [RelayCommand]
    private Task HelpAsync() => _ui.ShowHelpAsync(Folders());

    /// <summary>
    /// Every folder the app reads or writes, for the Help dialog's open buttons.
    /// </summary>
    private static List<(string Label, string Path)> Folders()
    {
        var folders = new List<(string, string)>
        {
            ("Settings and Queue", AppInfo.ConfigDir),
            ("Logs", AppInfo.LogDir),
            ("App Data", AppInfo.DataDir),
        };
        return folders;
    }

    /// <summary>
    /// Our folders may not exist yet (no log written, nothing downloaded): make them, then open.
    /// </summary>
    private Task OpenCreatingAsync(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return _ui.InfoAsync("Can't open that folder", e.Message);
        }

        return _ui.OpenAsync(dir);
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
                    + "That is what your line can do to a fast server. If fuckingfast downloads are much slower, "
                    + "the host is the bottleneck, and swapping slow files helps. If they match, your line is already maxed."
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
                "Partial files are kept and resume when you add the same links again."
            )
            : Task.FromResult(true);

    // ------------------------------------------------------------------ snapshot

    /// <summary>
    /// Per-game totals gathered in the same pass as the rows.
    /// </summary>
    private sealed class GameTally
    {
        public int Count,
            Done,
            Failed,
            Stopped;

        public double ProgressSum;
        public long Completed;
    }

    private void Apply(Snapshot s)
    {
        var seen = new HashSet<int>(s.Jobs.Count);
        var tallies = new Dictionary<Batch, GameTally>();
        foreach (var v in s.Jobs)
        {
            seen.Add(v.Id);
            if (!_rows.TryGetValue(v.Id, out var row))
            {
                _rows[v.Id] = row = new JobViewModel(v.Id);
                AllJobs.Add(row);
            }

            row.Update(v);
            if (row.IsActive && _activeIds.Add(v.Id))
                ActiveJobs.Add(row);
            else if (!row.IsActive && _activeIds.Remove(v.Id))
                ActiveJobs.Remove(row);

            if (!tallies.TryGetValue(v.Batch, out var t))
                tallies[v.Batch] = t = new GameTally();
            t.Count++;
            t.Completed += v.Completed;
            t.ProgressSum += row.Progress;
            switch (v.State)
            {
                case JobState.Done:
                    t.Done++;
                    break;
                case JobState.Error:
                    t.Failed++;
                    break;
                case JobState.Cancelled:
                    t.Stopped++;
                    break;
            }
        }

        foreach (var gone in _rows.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            AllJobs.Remove(_rows[gone]);
            if (_activeIds.Remove(gone))
                ActiveJobs.Remove(_rows[gone]);
            _rows.Remove(gone);
        }

        foreach (var (batch, t) in tallies)
        {
            if (!_batches.TryGetValue(batch, out var game))
            {
                _batches[batch] = game = new BatchViewModel(batch);
                Games.Add(game);
            }

            game.Progress = t.ProgressSum / t.Count;
            game.Summary =
                $"{t.Done}/{t.Count} files"
                + (t.Failed > 0 ? $" · {t.Failed} failed" : "")
                + (t.Stopped > 0 ? $" · {t.Stopped} stopped" : "")
                + $" · {Format.Bytes(t.Completed)}";
            game.HasFailed = t.Failed + t.Stopped > 0;
            game.Extract = batch.ExtractStatus ?? (batch.AutoExtract ? "Unzips when finished" : "");
        }

        foreach (var gone in _batches.Keys.Where(b => !tallies.ContainsKey(b)).ToList())
        {
            Games.Remove(_batches[gone]);
            _batches.Remove(gone);
        }

        Running = s.Running;
        Paused = s.Paused;
        Empty = s.Jobs.Count == 0;
        Speed = Format.Speed(s.Speed);
        Peak = $"peak {Format.Speed(s.PeakSpeed)}";
        Downloaded = Format.Bytes(s.Downloaded);
        Files = $"{s.Done}/{s.Jobs.Count}";
        FilesNote = s.Failed > 0 ? $"{s.Failed} failed" : $"{s.Resolved} started";
        Eta = EstimateEta(s);
    }

    /// <summary>
    /// Unresolved files have no size yet, so estimate from the average finished file.
    /// </summary>
    private static string EstimateEta(Snapshot s)
    {
        var done = s.Jobs.Where(j => j.State == JobState.Done).ToList();
        if (done.Count == 0 || s.Speed <= 0)
            return "--:--";
        var avg = done.Average(j => (double)j.Total);
        var remaining = s.Jobs.Count(j =>
            j.State is not (JobState.Done or JobState.Error or JobState.Cancelled)
        );
        var partial = s.Jobs.Where(j => j.State != JobState.Done).Sum(j => j.Completed);
        return Format.Eta(Math.Max(0, avg * remaining - partial) / s.Speed);
    }
}
