using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

/// <summary>
/// Plain explanation plus a copyable block for a GitHub issue.
/// </summary>
public partial class ErrorReportDialog : Window
{
    public ErrorReportDialog()
    {
        InitializeComponent();
        Title = $"{AppInfo.Name} — something went wrong";
    }

    public ErrorReportDialog(string doing, string message, string details)
        : this()
    {
        Message.Text = message;
        Report.Text =
            $"{Log.Environment}\n\nWhat I was doing: {doing}\n\n{message}\n\n"
            + $"--- technical details ---\n{(details.Length > 0 ? details : "(none)")}\n\n--- recent log ---\n{Log.Tail()}";
    }

    private async Task CopyReportAsync()
    {
        if (Clipboard is { } c)
            await c.SetTextAsync(Report.Text ?? "");
        Copy.Content = "Copied ✓";
    }

    private async void OnCopy(object? sender, RoutedEventArgs e) => await CopyReportAsync();

    private async void OnReport(object? sender, RoutedEventArgs e)
    {
        await CopyReportAsync();
        await DialogService.OpenAsync(this, AppInfo.IssuesUrl);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
