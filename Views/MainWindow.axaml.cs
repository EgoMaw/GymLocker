using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using GymLocker.Core;
using GymLocker.ViewModels;

namespace GymLocker.Views;

public partial class MainWindow : Window, IUi
{
    private readonly WindowNotificationManager _toasts;
    private MainViewModel? _vm;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        _toasts = new WindowNotificationManager(this) { Position = NotificationPosition.BottomRight, MaxItems = 3 };
    }

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        Width = vm.Settings.WindowWidth;
        Height = vm.Settings.WindowHeight;
        Opened += async (_, _) => await vm.StartAsync();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || _vm is null) return;
        e.Cancel = true; // close again once shutdown has finished
        if (!await _vm.ConfirmQuitAsync()) return;
        _closing = true;
        _vm.Settings.WindowWidth = Width;
        _vm.Settings.WindowHeight = Height;
        await _vm.DisposeAsync();
        Close();
    }

    public Task<bool> ConfirmAsync(string title, string message) => Dialogs.ConfirmAsync(this, title, message);
    public Task InfoAsync(string title, string message) => Dialogs.InfoAsync(this, title, message);
    public Task ErrorReportAsync(string doing, string message, string details) => Dialogs.ErrorReportAsync(this, doing, message, details);
    public Task ShowHelpAsync() => Dialogs.HelpAsync(this);

    public Task<bool> RunSetupAsync(Func<IProgress<(long Done, long Total)>, CancellationToken, Task> install) =>
        Dialogs.SetupAsync(this, install);

    public async Task<string?> PickFolderAsync(string start)
    {
        var from = await StorageProvider.TryGetFolderFromPathAsync(start);
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to save games",
            SuggestedStartLocation = from,
        });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public void Toast(NoticeKind kind, string message) => _toasts.Show(new Notification(
        kind switch { NoticeKind.Success => "Done", NoticeKind.Error => "Problem", _ => "GymLocker" },
        message,
        kind switch { NoticeKind.Success => NotificationType.Success, NoticeKind.Error => NotificationType.Error, _ => NotificationType.Information },
        TimeSpan.FromSeconds(6)));

    public void Open(string pathOrUrl) => Dialogs.Open(this, pathOrUrl);
}
