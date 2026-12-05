using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;

namespace GymLocker.ViewModels;

public enum RowState
{
    Ok,
    Warn,
    Bad,
    Busy,
}

// First launch: the welcome card and its readiness checklist (browser, aria2, unzip tool, disk).
public partial class MainViewModel
{
    private const long LowDiskBytes = 60L << 30;

    private CancellationTokenSource? _setupCts;
    private Task? _setupTask;
    private BrowserCheck _browser = new(BrowserState.Missing, null, null, "Checking…");

    [ObservableProperty]
    public partial bool WelcomeOpen { get; set; }

    [ObservableProperty]
    public partial bool Ready { get; set; }

    [ObservableProperty]
    public partial string AddLabel { get; set; } = "Add to downloads";

    [ObservableProperty]
    public partial RowState BrowserRow { get; set; } = RowState.Busy;

    [ObservableProperty]
    public partial string BrowserText { get; set; } = "Checking…";

    [ObservableProperty]
    public partial bool SetupRunning { get; set; }

    [ObservableProperty]
    public partial double SetupProgress { get; set; }

    [ObservableProperty]
    public partial bool SetupProgressKnown { get; set; }

    [ObservableProperty]
    public partial string SetupProgressText { get; set; } = "";

    [ObservableProperty]
    public partial RowState Aria2Row { get; set; } = RowState.Busy;

    [ObservableProperty]
    public partial string Aria2Text { get; set; } = "Checking…";

    [ObservableProperty]
    public partial RowState UnzipRow { get; set; } = RowState.Busy;

    [ObservableProperty]
    public partial string UnzipText { get; set; } = "Checking…";

    [ObservableProperty]
    public partial bool UnzipMissing { get; set; }

    [ObservableProperty]
    public partial RowState DiskRow { get; set; } = RowState.Busy;

    [ObservableProperty]
    public partial string DiskText { get; set; } = "Checking…";

    public static string UnzipInstallCommand =>
        "sudo dnf install unrar    # or: sudo apt install unrar";

    /// <summary>
    /// Re-reads every row. Cheap except the browser's <c>--version</c> fallback.
    /// </summary>
    private async Task CheckReadinessAsync()
    {
        ApplyBrowser(await BrowserSetup.CheckAsync(Settings.BrowserPath, CancellationToken.None));
        CheckAria2();
        CheckUnzip();
        CheckDisk();
    }

    private void ApplyBrowser(BrowserCheck check)
    {
        _browser = check;
        BrowserRow = check.State switch
        {
            BrowserState.Ready => RowState.Ok,
            BrowserState.Untested => RowState.Warn,
            _ => RowState.Bad,
        };
        BrowserText =
            check.Usable && Settings.BrowserPath is not null
                ? $"{check.Message} Using yours at {check.Executable}."
                : check.Message;
        if (_scheduler is not null)
            _scheduler.BrowserExecutable = check.Usable ? check.Executable : null;
        UpdateReady();
    }

    private void CheckAria2()
    {
        var found = Aria2.FindBinary();
        Aria2Row = found is null ? RowState.Warn : RowState.Ok;
        Aria2Text = found is null
            ? "Not installed. Setup grabs it for you (8 MB)."
            : "Installed, ready.";
        UpdateReady();
    }

    private void CheckUnzip()
    {
        var tool = Extractor.FindTool();
        UnzipMissing = tool is null;
        UnzipRow = tool is null ? RowState.Warn : RowState.Ok;
        UnzipText = tool is null
            ? "Nothing to unzip with, so games stay as .rar files. Install unrar, then click Recheck:"
            : $"Ready, using {Path.GetFileName(tool)}.";
    }

    private void CheckDisk()
    {
        var free = FreeBytes(Destination);
        if (free is not { } bytes)
        {
            DiskRow = RowState.Warn;
            DiskText = "Couldn't check free space. Pick a Save to folder on the left.";
            return;
        }
        DiskRow = bytes < LowDiskBytes ? RowState.Warn : RowState.Ok;
        DiskText =
            bytes < LowDiskBytes
                ? $"Only {Format.Bytes(bytes)} free. Big games need 100 GB or more while unzipping."
                : $"{Format.Bytes(bytes)} free.";
    }

    /// <summary>
    /// Free space on the volume holding <paramref name="path"/> (or its nearest existing parent).
    /// </summary>
    private static long? FreeBytes(string path)
    {
        try
        {
            var dir = Path.GetFullPath(ExpandHome(path.Trim()));
            while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is { } parent)
                dir = parent;
            return new DriveInfo(dir).AvailableFreeSpace;
        }
        catch (Exception e)
            when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ExpandHome(string path) =>
        path.StartsWith('~')
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..]
            : path;

    private void UpdateReady()
    {
        Ready = _browser.Usable && !SetupRunning;
        AddLabel = SetupRunning ? "Waiting for setup…" : "Add to downloads";
    }

    partial void OnDestinationChanged(string value) => CheckDisk();

    // ------------------------------------------------------------------ commands

    /// <summary>
    /// Downloads the tested browser (and aria2 if missing) in the background.
    /// </summary>
    [RelayCommand]
    private Task DownloadBrowserAsync()
    {
        if (_setupTask is { IsCompleted: false })
            return _setupTask;
        Settings.BrowserPath = null;
        Settings.Save();
        return _setupTask = RunSetupAsync();
    }

    private async Task RunSetupAsync()
    {
        _setupCts = new CancellationTokenSource();
        var ct = _setupCts.Token;
        SetupRunning = true;
        SetupProgress = 0;
        SetupProgressKnown = false;
        SetupProgressText = "Starting…";
        BrowserRow = RowState.Busy;
        BrowserText = "Downloading Camoufox. You can add games while you wait.";
        UpdateReady();

        var started = DateTime.UtcNow;
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            var secs = Math.Max(0.5, (DateTime.UtcNow - started).TotalSeconds);
            var speed = p.Done / secs;
            SetupProgressKnown = p.Total > 0;
            SetupProgress = p.Total > 0 ? 100.0 * p.Done / p.Total : 0;
            SetupProgressText =
                p.Total > 0
                    ? $"{Format.Bytes(p.Done)} of {Format.Bytes(p.Total)} · {Format.Speed(speed)} · {Format.Eta((p.Total - p.Done) / speed)} left"
                    : $"{Format.Bytes(p.Done)} · {Format.Speed(speed)}";
        });

        var aria2 = Aria2.FindBinary() is null ? FetchAria2Async(ct) : Task.CompletedTask;
        try
        {
            await BrowserSetup.InstallAsync(progress, ct);
            SetupProgressText = "";
        }
        catch (OperationCanceledException)
        {
            SetupProgressText = "Download cancelled.";
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException)
        {
            Log.Error("Browser download failed", e);
            SetupProgressText =
                $"Download failed: {e.Message} Check your connection and try again.";
        }
        await aria2;
        SetupRunning = false;
        _setupCts.Dispose();
        _setupCts = null;
        ApplyBrowser(await BrowserSetup.CheckAsync(Settings.BrowserPath, CancellationToken.None));
        if (!_browser.Usable && SetupProgressText.Length > 0)
            BrowserText = SetupProgressText;
    }

    private async Task FetchAria2Async(CancellationToken ct)
    {
        Aria2Row = RowState.Busy;
        Aria2Text = "Downloading…";
        try
        {
            await Aria2.EnsureBinaryAsync(ct);
            CheckAria2();
        }
        catch (OperationCanceledException)
        {
            CheckAria2();
        }
        catch (Exception e) when (e is IOException or HttpRequestException or Aria2Exception)
        {
            Log.Error("aria2c download failed", e);
            Aria2Row = RowState.Bad;
            Aria2Text =
                $"Couldn't download it ({e.Message}). Install aria2 from your package manager instead.";
        }
    }

    [RelayCommand]
    private void CancelSetup() => _setupCts?.Cancel();

    /// <summary>
    /// Use a Camoufox the user already has: the binary itself or the folder holding it.
    /// </summary>
    [RelayCommand]
    private async Task PickBrowserAsync()
    {
        if (SetupRunning)
            return;
        if (await _ui.PickFileAsync("Choose camoufox-bin", Settings.BrowserPath) is not { } picked)
            return;
        var check = await BrowserSetup.CheckAsync(picked, CancellationToken.None);
        if (check.State == BrowserState.Missing)
        {
            await _ui.InfoAsync("That won't work", check.Message);
            return;
        }
        Settings.BrowserPath = check.Executable;
        Settings.Save();
        ApplyBrowser(check);
    }

    [RelayCommand]
    private Task RecheckAsync() => CheckReadinessAsync();

    [RelayCommand]
    private Task OpenSetupAsync()
    {
        WelcomeOpen = true;
        return CheckReadinessAsync();
    }

    [RelayCommand]
    private void CloseSetup() => WelcomeOpen = false;

    /// <summary>
    /// Add waits for a running setup, then needs a usable browser.
    /// </summary>
    private async Task<bool> EnsureReadyForAddAsync()
    {
        if (_setupTask is { IsCompleted: false } running)
            await running;
        if (_browser.Usable)
            return true;
        WelcomeOpen = true;
        await _ui.InfoAsync(
            "One more step",
            "GymLocker needs Camoufox to fetch download links. Download it on the right, or pick one you already have."
        );
        return false;
    }

    /// <summary>
    /// After the first game is queued: close the welcome card for good and explain resume/swap once.
    /// </summary>
    private void OnFirstGameAdded()
    {
        if (Settings.Onboarded)
            return;
        Settings.Onboarded = true;
        Settings.Save();
        WelcomeOpen = false;
        _ui.Toast(
            NoticeKind.Info,
            "Good to know: closing the app doesn't lose progress, and slow files switch to a faster server on their own."
        );
    }
}
