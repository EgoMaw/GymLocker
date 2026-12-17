using GymLocker.Core;
using GymLocker.Core.Downloads;
using Tmds.DBus.Protocol;
#if WINDOWS
using System.Runtime.InteropServices;
#endif

namespace GymLocker.Views.Desktop;

/// <summary>
/// OS notifications and the tray check. Failures only log: the in-app toast already showed the notice.
/// </summary>
internal static class DesktopNotifications
{
    private const string Default = "default";

    private static readonly (NoticeActions Flag, string Label)[] Buttons =
    [
        (NoticeActions.Retry, "Retry"),
        (NoticeActions.Install, "Run program"),
        (NoticeActions.OpenFolder, "Open folder"),
    ];

    private static FreeDesktopNotifications? _linux;

    public static void Show(Notice notice, Action<NoticeActions> act, Action showWindow)
    {
        List<(string Key, string Label)> actions = [(Default, "Show")];
        foreach (var (flag, label) in Buttons)
            if (notice.Actions.HasFlag(flag))
                actions.Add((flag.ToString(), label));

        void OnAction(string key)
        {
            if (key == Default)
                showWindow();
            else if (Enum.TryParse<NoticeActions>(key, ignoreCase: false, out var action))
                act(action);
        }

#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            try
            {
                WindowsToasts.Show(notice, actions, OnAction);
            }
            catch (Exception e) when (e is COMException or IOException)
            {
                Log.Warn($"Desktop notification failed: {e.Message}");
            }
            return;
        }
#endif
        if (OperatingSystem.IsLinux())
            _ = ShowOnLinuxAsync(notice, actions, OnAction);
    }

    /// <summary>
    /// Whether a hidden window can come back from the tray. Plain GNOME has no tray host.
    /// </summary>
    public static async Task<bool> TrayAvailableAsync()
    {
        if (!OperatingSystem.IsLinux())
            return true;
        try
        {
            return await (_linux ??= new()).HasTrayHostAsync();
        }
        catch (Exception e) when (e is DBusExceptionBase or IOException)
        {
            Log.Warn($"Tray check failed: {e.Message}");
            return false;
        }
    }

    /// <summary>Removes what the OS keeps for our notifications (Windows: Start menu entry, history).</summary>
    public static void Forget()
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            WindowsToasts.Forget();
#endif
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task ShowOnLinuxAsync(
        Notice notice,
        IReadOnlyList<(string Key, string Label)> actions,
        Action<string> onAction
    )
    {
        try
        {
            await (_linux ??= new()).ShowAsync(notice, actions, onAction);
        }
        catch (Exception e) when (e is DBusExceptionBase or IOException)
        {
            Log.Warn($"Desktop notification failed: {e.Message}");
        }
    }
}
