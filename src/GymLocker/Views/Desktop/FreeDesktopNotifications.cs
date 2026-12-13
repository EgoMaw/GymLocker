using System.Runtime.Versioning;
using Avalonia.Platform;
using GymLocker.Core;
using GymLocker.Core.Downloads;
using Tmds.DBus.Protocol;

namespace GymLocker.Views.Desktop;

/// <summary>
/// org.freedesktop.Notifications over the session bus. Used from the UI thread only; signal
/// handlers come back on it too.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class FreeDesktopNotifications
{
    private const string Service = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";

    private readonly DBusConnection _bus = DBusConnection.Session;
    private readonly Dictionary<uint, (int? Game, Action<string> Act)> _open = [];
    private readonly Dictionary<int, uint> _byGame = [];
    private readonly string _icon = WriteIcon();
    private Task? _watching;

    public async Task ShowAsync(
        Notice notice,
        IReadOnlyList<(string Key, string Label)> actions,
        Action<string> onAction
    )
    {
        _watching ??= WatchAsync();
        await _watching;
        uint replaces = notice.Game is { } g && _byGame.TryGetValue(g, out var old) ? old : 0;
        var id = await _bus.CallMethodAsync(
            NotifyMessage(notice, replaces, actions),
            static (m, _) => m.GetBodyReader().ReadUInt32()
        );
        _open.Remove(replaces);
        _open[id] = (notice.Game, onAction);
        if (notice.Game is { } game)
            _byGame[game] = id;
    }

    /// <summary>Whether a StatusNotifierItem host runs, so a hidden window can come back.</summary>
    public Task<bool> HasTrayHostAsync() =>
        _bus.CallMethodAsync(NameHasOwnerMessage("org.kde.StatusNotifierWatcher"), static (m, _) =>
            m.GetBodyReader().ReadBool()
        );

    private async Task WatchAsync()
    {
        // Sender left open: the bus sends signals from the server's unique name.
        await _bus.WatchSignalAsync(
            null,
            ObjectPath,
            Service,
            "ActionInvoked",
            static (m, _) =>
            {
                var r = m.GetBodyReader();
                return (Id: r.ReadUInt32(), Key: r.ReadString());
            },
            n =>
            {
                if (n.HasValue && _open.TryGetValue(n.Value.Id, out var open))
                    open.Act(n.Value.Key);
            },
            ObserverFlags.None
        );
        await _bus.WatchSignalAsync(
            null,
            ObjectPath,
            Service,
            "NotificationClosed",
            static (m, _) => m.GetBodyReader().ReadUInt32(),
            n =>
            {
                if (n.HasValue)
                    Closed(n.Value);
            },
            ObserverFlags.None
        );
    }

    private void Closed(uint id)
    {
        if (
            _open.Remove(id, out var open)
            && open.Game is { } game
            && _byGame.TryGetValue(game, out var current)
            && current == id
        )
            _byGame.Remove(game);
    }

    private MessageBuffer NotifyMessage(
        Notice notice,
        uint replaces,
        IReadOnlyList<(string Key, string Label)> actions
    )
    {
        using var w = _bus.GetMessageWriter();
        w.WriteMethodCallHeader(
            destination: Service,
            path: ObjectPath,
            @interface: Service,
            member: "Notify",
            signature: "susssasa{sv}i"
        );
        w.WriteString(AppInfo.Name);
        w.WriteUInt32(replaces);
        w.WriteString(_icon);
        w.WriteString(notice.Title ?? AppInfo.Name);
        w.WriteString(EscapeMarkup(notice.Text));
        var list = w.WriteArrayStart(DBusType.String);
        foreach (var (key, label) in actions)
        {
            w.WriteString(key);
            w.WriteString(label);
        }
        w.WriteArrayEnd(list);
        var hints = w.WriteDictionaryStart();
        w.WriteDictionaryEntryStart();
        w.WriteString("urgency");
        // Critical (2) stays until dismissed.
        w.WriteVariant(VariantValue.Byte(notice.Kind == NoticeKind.Error ? (byte)2 : (byte)1));
        w.WriteDictionaryEnd(hints);
        w.WriteInt32(-1);
        return w.CreateMessage();
    }

    private MessageBuffer NameHasOwnerMessage(string name)
    {
        using var w = _bus.GetMessageWriter();
        w.WriteMethodCallHeader(
            destination: "org.freedesktop.DBus",
            path: "/org/freedesktop/DBus",
            @interface: "org.freedesktop.DBus",
            member: "NameHasOwner",
            signature: "s"
        );
        w.WriteString(name);
        return w.CreateMessage();
    }

    // Servers that advertise body-markup parse the body as a small XML subset.
    private static string EscapeMarkup(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    // The server needs the icon as a file; ours is an embedded asset.
    private static string WriteIcon()
    {
        var path = Path.Combine(AppInfo.DataDir, "icon.png");
        if (!File.Exists(path))
        {
            using var src = AssetLoader.Open(new Uri("avares://GymLocker/Assets/icon.png"));
            using var dst = File.Create(path);
            src.CopyTo(dst);
        }
        return new Uri(path).AbsoluteUri;
    }
}
