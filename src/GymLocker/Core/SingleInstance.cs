using System.Net.Sockets;
using System.Text;

namespace GymLocker.Core;

/// <summary>
/// One running app per user: the first holds a lock file. A second launch hands its argument (a
/// FitGirl page, or nothing) to the first over a local socket and exits.
/// </summary>
public static class SingleInstance
{
    private static FileStream? _lock;
    private static Socket? _listener;

    private static string SocketPath => Path.Combine(AppInfo.ConfigDir, "instance.sock");

    private static Socket Open() =>
        new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    /// <summary>False when another instance is running. The system drops the lock if this one dies.</summary>
    public static bool Claim()
    {
        try
        {
            Directory.CreateDirectory(AppInfo.ConfigDir);
            _lock = new FileStream(
                Path.Combine(AppInfo.ConfigDir, "instance.lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // no lock possible; better two windows than none
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Retries for 3 s: the instance holding the lock may still be starting.</summary>
    public static void Send(string message)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var socket = Open();
                socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
                socket.Send(Encoding.UTF8.GetBytes(message));
                return;
            }
            catch (SocketException)
            {
                Thread.Sleep(300);
            }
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
        _lock?.Dispose();
        _lock = null;
    }
}
