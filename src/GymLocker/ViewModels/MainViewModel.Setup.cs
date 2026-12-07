using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GymLocker.Core;
using GymLocker.Core.Browser;
using GymLocker.Core.Downloads;
using GymLocker.Core.Unpack;

namespace GymLocker.ViewModels;

public enum RowState
{
    Ok,
    Warn,
    Bad,
    Busy,
}

// First launch: the welcome card and its readiness checklist (browser, aria2, extract tool, disk).
public partial class MainViewModel
{
    private const long LowDiskBytes = 60L << 30;

    private CancellationTokenSource? _setupCts;
    private Task? _setupTask;
    private BrowserCheck _browser = new BrowserCheck.Missing("Checking…");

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
    public partial RowState ExtractRow { get; set; } = RowState.Busy;

    [ObservableProperty]
    public partial string ExtractText { get; set; } = "Checking…";

    [ObservableProperty]
    public partial bool ExtractMissing { get; set; }

    [ObservableProperty]
    public partial RowState DiskRow { get; set; } = RowState.Busy;

    [ObservableProperty]
    public partial string DiskText { get; set; } = "Checking…";

    public static string ExtractInstallCommand =>
        OperatingSystem.IsWindows()
            ? "https://www.7-zip.org    # or: https://www.win-rar.com"
            : "sudo apt install unrar    # or: sudo dnf install unrar";
#pragma warning disable CA1822 // instance on purpose: compiled XAML bindings read it from the DataContext
    public string AppName => AppInfo.Name;
#pragma warning restore CA1822

    /// <summary>
    /// Re-reads every row. Cheap except the browser's <c>--version</c> fallback.
    /// </summary>
    private async Task CheckReadinessAsync()
    {
        ApplyBrowser(await BrowserSetup.CheckAsync(Settings.BrowserPath, CancellationToken.None));
        CheckAria2();
        CheckExtract();
        CheckDisk();
        Log.Info(
            $"Readiness: browser {_browser}, aria2 {Aria2.FindBinary() ?? "missing"}, "
                + $"extract {Extractor.FindTool() ?? "missing"}, disk \"{DiskText}\""
        );
    }

    /// <summary>The user chose their own browser, so there's nothing for us to download.</summary>
    [ObservableProperty]
    public partial bool UsingPickedBrowser { get; set; }

    private void ApplyBrowser(BrowserCheck check)
    {
        _browser = check;
        BrowserRow = check switch
        {
            BrowserCheck.Found { Tested: true } => RowState.Ok,
            BrowserCheck.Found => RowState.Warn,
            BrowserCheck.Missing => RowState.Bad,
        };
        UsingPickedBrowser = Settings.BrowserPath is not null;
        var found = check as BrowserCheck.Found;
        BrowserText =
            found is not null && UsingPickedBrowser
                ? $"{check.Message} Using selected CamouBrowser at {found.Executable}."
                : check.Message;
        _scheduler.BrowserExecutable = found?.Executable;
        UpdateReady();
    }

    private void CheckAria2()
    {
        var found = Aria2.FindBinary();
        Aria2Row = found is null ? RowState.Warn : RowState.Ok;
        Aria2Text = found is null
            ? $"Not installed. {AppInfo.Name} will automatically download it."
            : "Installed and ready.";
        UpdateReady();
    }

    private void CheckExtract()
    {
        var tool = Extractor.FindTool();
        ExtractMissing = tool is null;
        ExtractRow = tool is null ? RowState.Warn : RowState.Ok;
        ExtractText = tool is null
            ? OperatingSystem.IsWindows()
                ? "No extract tool found. Install 7-Zip or WinRAR, then click Recheck:"
                : "No unrar tool found, optionally install unrar/WinRAR, then click Recheck:"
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
                ? $"Only {Format.Bytes(bytes)} free. Big games need 100 GB or more while extracting."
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
        BrowserText = "Downloading CamouBrowser. You can add games while you wait.";
        Log.Info(
            "Setup started: downloading CamouBrowser"
                + (Aria2.FindBinary() is null ? " and aria2" : "")
        );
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
                    ? $"{Format.Bytes(p.Done)} of {Format.Bytes(p.Total)} · {Format.Speed(speed)} · {Format.TimeLeft(p.Total - p.Done, speed)}"
                    : $"{Format.Bytes(p.Done)} · {Format.Speed(speed)}";
        });

        var aria2 = Aria2.FindBinary() is null ? FetchAria2Async(ct) : Task.CompletedTask;
        try
        {
            await BrowserSetup.InstallAsync(progress, ct);
            SetupProgressText = "";
            Log.Info(
                $"Setup: CamouBrowser downloaded in {(DateTime.UtcNow - started).TotalSeconds:0} s"
            );
        }
        catch (OperationCanceledException)
        {
            SetupProgressText = "Download cancelled.";
            Log.Info("Setup cancelled by the user");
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
            var path = await Aria2.EnsureBinaryAsync(ct);
            Log.Info($"Setup: aria2c ready at {path}");
            CheckAria2();
        }
        catch (OperationCanceledException)
        {
            Log.Info("Setup: aria2c download cancelled");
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
        if (
            await _ui.PickFileAsync($"Choose {BrowserSetup.ExeName}", Settings.BrowserPath)
            is not { } picked
        )
            return;
        Log.Info($"User picked browser: {picked}");
        var check = await BrowserSetup.CheckAsync(picked, CancellationToken.None);
        if (check is not BrowserCheck.Found found)
        {
            Log.Warn($"Picked browser rejected: {check.Message}");
            await _ui.InfoAsync("Bad Browser used", check.Message);
            return;
        }
        Settings.BrowserPath = found.Executable;
        Settings.Save();
        ApplyBrowser(check);
    }

    [RelayCommand]
    private async Task ClearBrowserPathAsync()
    {
        if (SetupRunning)
            return;
        Log.Info("User cleared the picked browser");
        Settings.BrowserPath = null;
        Settings.Save();
        ApplyBrowser(await BrowserSetup.CheckAsync(null, CancellationToken.None));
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
        Log.Warn("Add blocked: no usable CamouBrowser");
        WelcomeOpen = true;
        await _ui.InfoAsync(
            "One more step",
            $"{AppInfo.Name} needs CamouBrowser to fetch download links. Download it on the right, or pick one you already have."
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
            "Good to know: closing the app doesn't lose progress, and slow files switch to a faster server automatically."
        );
    }
}
