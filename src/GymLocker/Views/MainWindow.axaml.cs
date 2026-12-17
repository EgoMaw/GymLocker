using Avalonia.Controls;
using GymLocker.Core;
using GymLocker.ViewModels;
using GymLocker.Views.Desktop;
using GymLocker.Views.Dialogs;

namespace GymLocker.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private bool _closing;
    private bool _shutDown;
    private bool _toldAboutTray;

    public MainWindow() => InitializeComponent();

    public void Attach(MainViewModel vm, string page)
    {
        _vm = vm;
        DataContext = vm;
        Width = vm.Settings.WindowWidth;
        Height = vm.Settings.WindowHeight;
        // Opened fires again each time the window comes back from the tray.
        async void OnFirstOpen(object? sender, EventArgs e)
        {
            Opened -= OnFirstOpen;
            await vm.StartAsync();
            vm.OpenPage(page);
        }
        Opened += OnFirstOpen;
    }

    public void ToggleFromTray()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
            Hide();
        else
            DialogService.Reveal(this);
    }

    /// <summary>Quit from the tray. The window comes up only when there's work to confirm.</summary>
    public void Quit()
    {
        if (_vm?.Busy == true)
            DialogService.Reveal(this);
        Close();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_shutDown || _vm is null)
            return;
        e.Cancel = true; // close again once shutdown has finished
        if (_closing)
            return;
        if (
            !e.IsProgrammatic
            && e.CloseReason == WindowCloseReason.WindowClosing
            && _vm.Busy
            && await DesktopNotifications.TrayAvailableAsync()
        )
        {
            Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                _vm.NoteHiddenInTray();
            }
            return;
        }
        if (!_vm.RemoveDataOnExit && !await _vm.ConfirmQuitAsync())
            return;
        _closing = true;
        _vm.Settings.WindowWidth = Width;
        _vm.Settings.WindowHeight = Height;
        await _vm.DisposeAsync();
        if (_vm.RemoveDataOnExit)
            await RemoveAppDataAsync();
        _shutDown = true;
        Close();
    }

    // After shutdown: nothing writes settings, the queue or logs any more.
    private async Task RemoveAppDataAsync()
    {
        try
        {
            DesktopNotifications.Forget();
            AppInfo.DeleteData();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await new MessageDialog(
                "Couldn't remove everything",
                $"{e.Message}\n\nDelete these folders by hand:\n{AppInfo.ConfigDir}\n{AppInfo.DataDir}",
                question: false
            ).ShowDialog(this);
        }
    }
}
