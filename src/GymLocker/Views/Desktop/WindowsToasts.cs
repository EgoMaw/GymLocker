#if WINDOWS
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;
using Avalonia.Threading;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using Windows.UI.Notifications;
using XmlDocument = Windows.Data.Xml.Dom.XmlDocument;

namespace GymLocker.Views.Desktop;

/// <summary>
/// WinRT toasts for an unpackaged exe: Windows shows them only for an app ID that a Start menu
/// shortcut carries, so the first toast (re)writes that shortcut.
/// </summary>
/// <remarks>
/// Clicks are handled while the app runs. Errors can't stay on screen: the "reminder" scenario
/// needs background activation, which needs a COM activator. See .omp/todo/windows-app-notifications.md.
/// </remarks>
[SupportedOSPlatform("windows10.0.17763.0")]
internal static class WindowsToasts
{
    private static readonly string AppId = $"EgoMaw.{AppInfo.Name}";
    private static ToastNotifier? _notifier;

    private static string ShortcutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            $"{AppInfo.Name}.lnk"
        );

    public static void Show(
        Notice notice,
        IReadOnlyList<(string Key, string Label)> actions,
        Action<string> onAction
    )
    {
        _notifier ??= Register();
        var xml = new XmlDocument();
        xml.LoadXml(ToastXml(notice, actions));
        var toast = new ToastNotification(xml) { Group = "games" };
        if (notice.Game is { } game)
            toast.Tag = game.ToString(CultureInfo.InvariantCulture); // same tag replaces in place
        toast.Activated += (_, args) =>
        {
            if (args is ToastActivatedEventArgs a)
                Dispatcher.UIThread.Post(() => onAction(a.Arguments));
        };
        _notifier.Show(toast);
    }

    /// <summary>Removes the shortcut and the Action Center history.</summary>
    public static void Forget()
    {
        File.Delete(ShortcutPath);
        try
        {
            ToastNotificationManager.History.Clear(AppId);
        }
        catch (COMException e)
        {
            Log.Warn($"Clearing notification history failed: {e.Message}");
        }
    }

    private static ToastNotifier Register()
    {
        StartMenuShortcut.Write(ShortcutPath, Environment.ProcessPath!, AppId);
        return ToastNotificationManager.CreateToastNotifier(AppId);
    }

    private static string ToastXml(Notice notice, IReadOnlyList<(string Key, string Label)> actions)
    {
        var toast = new XElement(
            "toast",
            new XAttribute("launch", "default"),
            new XElement(
                "visual",
                new XElement(
                    "binding",
                    new XAttribute("template", "ToastGeneric"),
                    new XElement("text", notice.Title ?? AppInfo.Name),
                    new XElement("text", notice.Text)
                )
            )
        );
        if (notice.Kind == NoticeKind.Error)
            toast.Add(new XAttribute("duration", "long"));
        var buttons = actions.Where(a => a.Key != "default").ToList();
        if (buttons.Count > 0)
            toast.Add(
                new XElement(
                    "actions",
                    buttons.Select(b => new XElement(
                        "action",
                        new XAttribute("content", b.Label),
                        new XAttribute("arguments", b.Key),
                        new XAttribute("activationType", "foreground")
                    ))
                )
            );
        return toast.ToString(SaveOptions.DisableFormatting);
    }
}
#endif
