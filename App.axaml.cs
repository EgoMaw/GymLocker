using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using GymLocker.Core;
using GymLocker.ViewModels;
using GymLocker.Views;

namespace GymLocker;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            window.Attach(new MainViewModel(window, Settings.Load()));
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
