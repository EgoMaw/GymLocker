using Avalonia.Controls;
using Avalonia.Interactivity;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

public partial class HelpDialog : Window
{
    public HelpDialog()
    {
        InitializeComponent();
        Title = $"{AppInfo.Name} — help";
        AppNameText.Text = AppInfo.Name;
        VersionText.Text = $"Version {AppInfo.FullVersion}";
        FolderStep.Text =
            $"2.  Choose where to save it. {AppInfo.Name} makes a folder named after the game there.";
    }

    private async void OnLogs(object? sender, RoutedEventArgs e) =>
        await DialogService.OpenAsync(this, AppInfo.LogDir);

    private async void OnReport(object? sender, RoutedEventArgs e) =>
        await DialogService.OpenAsync(this, AppInfo.IssuesUrl);

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
