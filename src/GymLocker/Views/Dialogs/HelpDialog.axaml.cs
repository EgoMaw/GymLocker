using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

public partial class HelpDialog : Window
{
    public HelpDialog()
        : this([]) { }

    public HelpDialog(IReadOnlyList<(string Label, string Path)> folders)
    {
        InitializeComponent();
        Title = $"{AppInfo.Name} — help";
        AppNameText.Text = AppInfo.Name;
        VersionText.Text = $"Version {AppInfo.FullVersion}";
        AddFolderRows(folders);
    }

    /// <summary>
    /// One row per folder: name, path (trimmed, full on hover), Open.
    /// </summary>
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
            open.Click += async (_, _) =>
            {
                try
                {
                    Directory.CreateDirectory(path); // ours may not exist yet
                }
                catch (Exception e)
                    when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Log.Warn($"Can't open {path}: {e.Message}");
                    return;
                }
                await DialogService.OpenAsync(this, path);
            };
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

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
