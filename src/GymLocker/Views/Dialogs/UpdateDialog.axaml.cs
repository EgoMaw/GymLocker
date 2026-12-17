using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using GymLocker.Core;

namespace GymLocker.Views.Dialogs;

public partial class UpdateDialog : Window
{
    private readonly string _url = "";

    public UpdateDialog() => InitializeComponent();

    public UpdateDialog(UpdateCheck.Release update)
        : this()
    {
        _url = update.Url;
        Title = Heading.Text = $"{AppInfo.Name} {update.Version} is available";
        foreach (var section in update.Notes)
        {
            if (section.Title.Length > 0)
                Notes.Children.Add(
                    new TextBlock
                    {
                        Classes = { "section" },
                        Text = section.Title,
                        Margin = new Thickness(0, 6, 0, 0),
                    }
                );
            Notes.Children.Add(
                new TextBlock { Text = section.Text, TextWrapping = TextWrapping.Wrap }
            );
        }
    }

    private async void OnDownload(object? sender, RoutedEventArgs e)
    {
        await DialogService.OpenAsync(this, _url);
        Close();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
