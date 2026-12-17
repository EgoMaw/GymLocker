using System.Net.Sockets;
using System.Text;

namespace GymLocker.Core;

/// <summary>
/// One running app per user. A second launch hands its argument (a FitGirl page, or nothing) to the
/// first over a local socket and exits.
/// </summary>
public static class SingleInstance
{
    private static Socket? _listener;

    private static string SocketPath => Path.Combine(AppInfo.ConfigDir, "instance.sock");

    private static Socket Open() =>
        new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    /// <summary>True when a running app took the message.</summary>
    public static bool Send(string message)
    {
        try
        {
            using var socket = Open();
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            socket.Send(Encoding.UTF8.GetBytes(message));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public static void Listen(Action<string> onMessage)
    {
        try
        {
            Directory.CreateDirectory(AppInfo.ConfigDir);
            File.Delete(SocketPath); // left by an earlier run; nobody answered on it
            _listener = Open();
            _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            _listener.Listen();
        }
        catch (Exception e)
            when (e is SocketException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Can't listen for a second launch: {e.Message}");
            return;
        }
        _ = AcceptAsync(_listener, onMessage);
    }

    private static async Task AcceptAsync(Socket listener, Action<string> onMessage)
    {
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                using var client = await listener.AcceptAsync();
                var n = await client.ReceiveAsync(buffer);
                onMessage(Encoding.UTF8.GetString(buffer, 0, n));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // Stop closed the listener.
        }
    }

    public static void Stop()
    {
        _listener?.Dispose();
        _listener = null;
    }
}
