using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GymLocker.Core;
using GymLocker.ViewModels;
using GymLocker.Views.Dialogs;

namespace GymLocker.Views;

/// <summary>
/// Everything the view model asks of the UI: dialogs, the folder picker, toasts, opening links.
/// </summary>
public sealed class DialogService(Window owner) : IUi
{
    private readonly WindowNotificationManager _toasts = new(owner)
    {
        Position = NotificationPosition.BottomRight,
        MaxItems = 3,
    };

    public async Task<bool> ConfirmAsync(string title, string message) =>
        await new MessageDialog(title, message, question: true).ShowDialog<bool?>(owner) == true;

    public Task InfoAsync(string title, string message) =>
        new MessageDialog(title, message, question: false).ShowDialog(owner);

    public Task ErrorReportAsync(string doing, string message, string details) =>
        new ErrorReportDialog(doing, message, details).ShowDialog(owner);

    public Task ShowHelpAsync() => new HelpDialog().ShowDialog(owner);

    /// <summary>
    /// Modal progress while `install` runs. Returns false when it failed or was cancelled.
    /// </summary>
    public async Task<bool> RunSetupAsync(
        Func<IProgress<(long Done, long Total)>, CancellationToken, Task> install
    )
    {
        using var cts = new CancellationTokenSource();
        var dialog = new SetupDialog();
        dialog.CancelRequested += cts.Cancel;
        var shown = dialog.ShowDialog(owner);
        var ok = false;
        try
        {
            await install(dialog.Progress, cts.Token);
            ok = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException)
        {
            Log.Error("First-time setup failed", e);
            Dispatcher.UIThread.Post(() =>
                _ = InfoAsync(
                    "Setup failed",
                    $"Couldn't download the browser: {e.Message}\n\nCheck your connection and try again."
                )
            );
        }
        dialog.Close();
        await shown;
        return ok;
    }

    public async Task<string?> PickFolderAsync(string start)
    {
        var from = await owner.StorageProvider.TryGetFolderFromPathAsync(start);
        var picked = await owner.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "Choose where to save games",
                SuggestedStartLocation = from,
            }
        );
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public void Toast(NoticeKind kind, string message) =>
        _toasts.Show(
            new Notification(
                kind switch
                {
                    NoticeKind.Success => "Done",
                    NoticeKind.Error => "Problem",
                    _ => "GymLocker",
                },
                message,
                kind switch
                {
                    NoticeKind.Success => NotificationType.Success,
                    NoticeKind.Error => NotificationType.Error,
                    _ => NotificationType.Information,
                },
                TimeSpan.FromSeconds(6)
            )
        );

    public Task OpenAsync(string pathOrUrl) => OpenAsync(owner, pathOrUrl);

    /// <summary>
    /// A web link in the browser, anything else as a folder in the file manager.
    /// </summary>
    public static async Task OpenAsync(TopLevel from, string pathOrUrl)
    {
        if (from.Launcher is not { } l)
            return;
        if (
            Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri)
            && uri.Scheme.StartsWith("http", StringComparison.Ordinal)
        )
            await l.LaunchUriAsync(uri);
        else
            await l.LaunchDirectoryInfoAsync(new DirectoryInfo(pathOrUrl));
    }
}
