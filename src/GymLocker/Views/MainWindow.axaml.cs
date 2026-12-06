using Avalonia.Controls;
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
}
