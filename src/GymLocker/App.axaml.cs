using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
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
            var vm = new MainViewModel(new DialogService(window), Settings.Load());
            window.Attach(vm, desktop.Args?.FirstOrDefault() ?? "");
            var tray = new Tray(this, window, vm);
            SingleInstance.Listen(page =>
                Dispatcher.UIThread.Post(() =>
                {
                    DialogService.Reveal(window);
                    vm.OpenPage(page);
                })
            );
            desktop.Exit += (_, _) =>
            {
                tray.Dispose();
                SingleInstance.Stop();
            };
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
