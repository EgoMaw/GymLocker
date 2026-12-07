using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using GymLocker.ViewModels;

namespace GymLocker.Views;

public partial class GameCard : UserControl
{
    public GameCard() => InitializeComponent();

    private void GameTitle_DoubleTapped(object? sender, TappedEventArgs e) =>
        ((sender as Control)?.DataContext as BatchViewModel)?.StartRename();

    private void RenameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (
            e.Key is not (Key.Enter or Key.Escape)
            || (sender as Control)?.DataContext is not BatchViewModel game
        )
            return;
        e.Handled = true;
        game.FinishRename(e.Key == Key.Enter);
    }

    private void RenameBox_LostFocus(object? sender, FocusChangedEventArgs e) =>
        ((sender as Control)?.DataContext as BatchViewModel)?.FinishRename(true);

    private void RenameBox_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true } box)
        {
            box.Focus();
            box.SelectAll();
        }
    }
}
