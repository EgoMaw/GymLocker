using Avalonia.Controls;
using Avalonia.Interactivity;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

public partial class HelpDialog : Window
{
    public HelpDialog()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppInfo.Version}";
    }

    private async void OnLogs(object? sender, RoutedEventArgs e) =>
        await DialogService.OpenAsync(this, AppInfo.LogDir);

    private async void OnReport(object? sender, RoutedEventArgs e) =>
        await DialogService.OpenAsync(this, AppInfo.IssuesUrl);

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
