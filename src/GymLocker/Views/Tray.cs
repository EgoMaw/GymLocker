using Avalonia;
using Avalonia.Controls;
using GymLocker.Core;
using GymLocker.ViewModels;

namespace GymLocker.Views;

/// <summary>
/// Tray icon with status, a line per game, and the window and download controls. NativeMenu raises
/// no opening event on Linux or Windows, so lines follow the dashboard ticks and change only when
/// their text does (each change rebuilds the whole menu on Linux).
/// </summary>
internal sealed class Tray : IDisposable
{
    private readonly MainViewModel _vm;
    private readonly TrayIcon _icon;
    private readonly NativeMenu _menu = new();
    private readonly NativeMenuItem _status = new() { IsEnabled = false };
    private readonly NativeMenuItem _pause;
    private readonly List<NativeMenuItem> _games = [];

    public Tray(Application app, MainWindow window, MainViewModel vm)
    {
        _vm = vm;
        _pause = new NativeMenuItem { Command = vm.PauseAllCommand };
        var show = new NativeMenuItem($"Show {AppInfo.Name}");
        show.Click += (_, _) => DialogService.Reveal(window);
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => window.Quit();
        _menu.Items.Add(_status);
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(show);
        _menu.Items.Add(_pause);
        _menu.Items.Add(
            new NativeMenuItem("Open downloads folder") { Command = vm.OpenSaveToCommand }
        );
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(quit);
        _icon = new TrayIcon { Icon = window.Icon, Menu = _menu };
        _icon.Clicked += (_, _) => window.ToggleFromTray();
        TrayIcon.SetIcons(app, [_icon]);
        vm.Applied += Refresh;
        Refresh();
    }

    public void Dispose()
    {
        _vm.Applied -= Refresh;
        _icon.Dispose();
    }

    private void Refresh()
    {
        var left = _vm.Games.Where(g => g.Progress < 100).ToList();
        var pace = _vm.Paused ? "Paused" : _vm.Speed;
        var percent = left.Count == 0 ? 100 : left.Average(g => g.Progress);
        Set(
            _status,
            _vm.Running ? (_vm.Paused ? pace : $"Downloading · {pace}")
                : _vm.Extracting is { } name ? $"Extracting · {name}"
                : "Idle"
        );
        _icon.ToolTipText =
            _vm.Running
                ? $"{AppInfo.Name} · {left.Count} game{(left.Count == 1 ? "" : "s")} · {pace} · {percent:0}%"
            : _vm.Extracting is { } game ? $"{AppInfo.Name} · Extracting · {game}"
            : $"{AppInfo.Name} · Idle";
        Set(_pause, _vm.Paused ? "Resume all" : "Pause all");
        _pause.IsEnabled = _vm.Running;

        // Game lines sit between the status line and the first separator.
        while (_games.Count < _vm.Games.Count)
        {
            var line = new NativeMenuItem { IsEnabled = false };
            _menu.Items.Insert(1 + _games.Count, line);
            _games.Add(line);
        }
        while (_games.Count > _vm.Games.Count)
        {
            _menu.Items.Remove(_games[^1]);
            _games.RemoveAt(_games.Count - 1);
        }
        for (var i = 0; i < _games.Count; i++)
            Set(_games[i], Line(_vm.Games[i]));
    }

    private static string Line(BatchViewModel game) =>
        game.Progress < 100 ? $"{game.Name} · {game.Progress:0}%"
        : game.Extract.StartsWith("Extracting", StringComparison.Ordinal)
            ? $"{game.Name} · Extracting"
        : $"{game.Name} · Done";

    private static void Set(NativeMenuItem item, string header)
    {
        if (!string.Equals(item.Header, header, StringComparison.Ordinal))
            item.Header = header;
    }
}
