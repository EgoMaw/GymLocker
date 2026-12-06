using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using GymLocker.Core;
using GymLocker.ViewModels;

namespace GymLocker.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private bool _closing;

    public MainWindow() => InitializeComponent();

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        Width = vm.Settings.WindowWidth;
        Height = vm.Settings.WindowHeight;
        Opened += async (_, _) => await vm.StartAsync();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || _vm is null)
            return;
        e.Cancel = true; // close again once shutdown has finished
        if (!await _vm.ConfirmQuitAsync())
            return;
        _closing = true;
        _vm.Settings.WindowWidth = Width;
        _vm.Settings.WindowHeight = Height;
        await _vm.DisposeAsync();
        Close();
    }

    private void GameTitle_DoubleTapped(object? sender, TappedEventArgs e) =>
        ((sender as Control)?.DataContext as BatchViewModel)?.StartRename();

    private async void RenameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (
            e.Key is not (Key.Enter or Key.Escape)
            || (sender as Control)?.DataContext is not BatchViewModel game
        )
            return;
        e.Handled = true;
        await game.FinishRenameAsync(e.Key == Key.Enter);
    }

    private async void RenameBox_LostFocus(object? sender, FocusChangedEventArgs e)
    {
        if ((sender as Control)?.DataContext is BatchViewModel game)
            await game.FinishRenameAsync(true);
    }

    private void RenameBox_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true } box)
        {
            box.Focus();
            box.SelectAll();
        }
    }
}
