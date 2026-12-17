using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

public partial class HelpDialog : Window
{
    private readonly UpdateCheck.Release? _update;

    public HelpDialog()
        : this([], null) { }

    public HelpDialog(
        IReadOnlyList<(string Label, string Path)> folders,
        UpdateCheck.Release? update
    )
    {
        InitializeComponent();
        _update = update;
        Title = $"{AppInfo.Name} — help";
        AppNameText.Text = AppInfo.Name;
        VersionText.Text = $"Version {AppInfo.FullVersion}";
        if (update is not null)
        {
            VersionText.Text += " ·";
            UpdateLink.Content = $"Update to {update.Version}";
            UpdateLink.IsVisible = true;
        }
        TrayText.Text =
            $"•  Closing hides {AppInfo.Name} in the tray while downloading or extracting. Quit from the tray menu.";
        RemoveStep1.Text = OperatingSystem.IsWindows()
            ? "1.  Click Remove app data. Settings, queue, logs, CamouBrowser, aria2 and the Start menu entry are deleted."
            : "1.  Click Remove app data. Settings, queue, logs, CamouBrowser and aria2 are deleted.";
        RemoveStep2.Text = $"2.  Delete the {AppInfo.Name} folder. Downloaded games stay.";
        AddFolderRows(folders);
    }

    private void AddFolderRows(IReadOnlyList<(string Label, string Path)> folders)
    {
        for (var i = 0; i < folders.Count; i++)
        {
            var (label, path) = folders[i];
            FolderRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var shown = new TextBlock
            {
                Text = ShortenHome(path),
                Opacity = 0.65,
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.PrefixCharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(shown, path);
            var open = new Button { Content = "Open", Padding = new Avalonia.Thickness(10, 2) };
            open.Click += async (_, _) => await DialogService.OpenAsync(this, path);
            Grid.SetRow(name, i);
            Grid.SetRow(shown, i);
            Grid.SetColumn(shown, 1);
            Grid.SetRow(open, i);
            Grid.SetColumn(open, 2);
            FolderRows.Children.Add(name);
            FolderRows.Children.Add(shown);
            FolderRows.Children.Add(open);
        }
    }

    private static string ShortenHome(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    private async void OnReport(object? sender, RoutedEventArgs e) =>
        await DialogService.OpenAsync(this, AppInfo.IssuesUrl);

    private async void OnUpdate(object? sender, RoutedEventArgs e) =>
        await new UpdateDialog(_update!).ShowDialog(this);

    private void OnClose(object? sender, RoutedEventArgs e) => Close(false);

    private void OnRemove(object? sender, RoutedEventArgs e) => Close(true);
}
