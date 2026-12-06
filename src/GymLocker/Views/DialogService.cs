using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using GymLocker.Core;
using GymLocker.Core.Downloads;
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
        // Sit above the bottom button bar (Pause all, Cancel all) instead of over it.
        Margin = new Avalonia.Thickness(0, 0, 12, 72),
    };

    public async Task<bool> ConfirmAsync(string title, string message) =>
        await new MessageDialog(title, message, question: true).ShowDialog<bool?>(owner) == true;

    public async Task<(bool Ok, bool Checked)> ConfirmAsync(
        string title,
        string message,
        string checkbox
    )
    {
        var dialog = new MessageDialog(title, message, question: true, checkbox);
        return (await dialog.ShowDialog<bool?>(owner) == true, dialog.OptionChecked);
    }

    public Task InfoAsync(string title, string message) =>
        new MessageDialog(title, message, question: false).ShowDialog(owner);

    public Task ErrorReportAsync(string doing, string message, string details) =>
        new ErrorReportDialog(doing, message, details).ShowDialog(owner);

    public Task ShowHelpAsync(IReadOnlyList<(string Label, string Path)> folders) =>
        new HelpDialog(folders).ShowDialog(owner);

    public async Task<string?> PickFileAsync(string title, string? start)
    {
        var from = start is null
            ? null
            : await owner.StorageProvider.TryGetFolderFromPathAsync(
                Path.GetDirectoryName(start) ?? start
            );
        var picked = await owner.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions { Title = title, SuggestedStartLocation = from }
        );
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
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
                    _ => AppInfo.Name,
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
    /// A web link in the browser, anything else as a folder in the file manager. Folders are made
    /// first: ours may not exist yet (no log written, nothing downloaded).
    /// </summary>
    public static async Task OpenAsync(Window from, string pathOrUrl)
    {
        if (from.Launcher is not { } l)
            return;
        if (
            Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri)
            && uri.Scheme.StartsWith("http", StringComparison.Ordinal)
        )
        {
            await l.LaunchUriAsync(uri);
            return;
        }

        try
        {
            Directory.CreateDirectory(pathOrUrl);
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn($"Can't open {pathOrUrl}: {e.Message}");
            await new MessageDialog(
                "Failed to create folder",
                e.Message,
                question: false
            ).ShowDialog(from);
            return;
        }

        await l.LaunchDirectoryInfoAsync(new DirectoryInfo(pathOrUrl));
    }
}
