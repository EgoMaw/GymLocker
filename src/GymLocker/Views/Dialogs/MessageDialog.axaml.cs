using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GymLocker.Views.Dialogs;

/// <summary>
/// A question (Yes/No) or a notice (OK). Closes with true for Yes/OK.
/// </summary>
public partial class MessageDialog : Window
{
    public MessageDialog() => InitializeComponent();

    public MessageDialog(string title, string message, bool question, string? option = null)
        : this()
    {
        Title = title;
        Heading.Text = title;
        Body.Text = message;
        No.IsVisible = question;
        Yes.Content = question ? "Yes" : "OK";
        Option.IsVisible = option is not null;
        Option.Content = option;
    }

    public bool OptionChecked => Option.IsChecked == true;

    private void OnYes(object? sender, RoutedEventArgs e) => Close(true);

    private void OnNo(object? sender, RoutedEventArgs e) => Close(false);
}
