using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace GymLocker.Core.Browser;

internal sealed class JugglerException(string message) : Exception(message);

/// <summary>
/// One headless Camoufox and its Juggler pipe (the Firefox protocol Playwright uses), without
/// Playwright or Node. Messages are JSON, each ended by a NUL byte.
/// </summary>
internal sealed class Juggler : IAsyncDisposable
{
    private readonly Process _proc;
    private readonly Stream _toBrowser;
    private readonly Stream _fromBrowser;
    private readonly string _profile;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Task _reader;
    private int _nextId;
    private int _disposed;

    /// <summary>Events: method, params, sessionId. Raised on the pipe reader; must not block.</summary>
    public Action<string, JsonNode, string?>? OnEvent { get; set; }

    private Juggler(Process proc, Stream toBrowser, Stream fromBrowser, string profile)
    {
        _proc = proc;
        _toBrowser = toBrowser;
        _fromBrowser = fromBrowser;
        _profile = profile;
        _reader = Task.Run(ReadLoopAsync);
    }

    private static int _cleaned;

    public static async Task<Juggler> LaunchAsync(string exe, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _cleaned, 1) == 0)
            DeleteStaleProfiles(Path.GetTempPath());
        var profile = Directory.CreateTempSubdirectory($"{AppInfo.Name}-camoufox-").FullName;
        string[] args =
        [
            "-no-remote",
            "-headless",
            "-profile",
            profile,
            "-juggler-pipe",
            "-silent",
        ];
        var (proc, toBrowser, fromBrowser) = OperatingSystem.IsWindows()
            ? StartWindows(exe, args)
            : StartUnix(exe, args);

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Output ends when the browser dies: fail then with what it said, not after the 30 s wait.
        var said = new ConcurrentQueue<string>();
        DataReceivedEventHandler watch = (_, e) =>
        {
            if (ready.Task.IsCompleted)
                return;
            if (e.Data is null)
                ready.TrySetException(
                    new JugglerException(
                        $"CamouBrowser closed while starting: {string.Join(" | ", said.TakeLast(5))}"
                    )
                );
            else if (e.Data.Contains("Juggler listening to the pipe", StringComparison.Ordinal))
                ready.TrySetResult();
            else if (e.Data.Length > 0)
                said.Enqueue(e.Data);
        };
        proc.ErrorDataReceived += watch;
        proc.BeginErrorReadLine();
        if (OperatingSystem.IsWindows())
        {
            proc.OutputDataReceived += watch;
            proc.BeginOutputReadLine();
        }
        var juggler = new Juggler(proc, toBrowser, fromBrowser, profile);
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            return juggler;
        }
        catch
        {
            await juggler.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Profiles left behind when the app was killed before it could close its browsers.
    /// </summary>
    // shortcut: "stale" means untouched for a day, so a second running instance keeps its live
    // profiles (a browser is recycled every 25 resolves). Check Firefox's profile lock if that's too loose.
    internal static void DeleteStaleProfiles(string tempDir)
    {
        var cutoff = DateTime.UtcNow - TimeSpan.FromDays(1);
        foreach (var dir in Directory.EnumerateDirectories(tempDir, $"{AppInfo.Name}-camoufox-*"))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) >= cutoff)
                    continue;
                Directory.Delete(dir, true);
                Log.Info($"Deleted old CamouBrowser profile {dir}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Couldn't delete old CamouBrowser profile {dir}: {e.Message}");
            }
        }
    }

    // .NET can't hand a child extra fds, so a shell moves our stdin to its fd 3 and its fd 4 to our
    // stdout, and sends the browser's own stdout to stderr.
    private static (Process, Stream, Stream) StartUnix(string exe, string[] args)
    {
        var psi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("exec \"$0\" \"$@\" 3<&0 4>&1 0</dev/null 1>&2");
        psi.ArgumentList.Add(exe);
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        var proc = Process.Start(psi) ?? throw new JugglerException("CamouBrowser did not start");
        return (proc, proc.StandardInput.BaseStream, proc.StandardOutput.BaseStream);
    }

    // On Windows, Juggler reads its pipe handles from PW_PIPE_READ / PW_PIPE_WRITE. Only this browser
    // inherits them (InheritedHandles): a handle another child also held would hide this one's death.
    private static (Process, Stream, Stream) StartWindows(string exe, string[] args)
    {
        var toBrowser = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
        var fromBrowser = new AnonymousPipeServerStream(
            PipeDirection.In,
            HandleInheritability.None
        );
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            InheritedHandles = [toBrowser.ClientSafePipeHandle, fromBrowser.ClientSafePipeHandle],
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["PW_PIPE_READ"] = toBrowser.GetClientHandleAsString();
        psi.Environment["PW_PIPE_WRITE"] = fromBrowser.GetClientHandleAsString();
        var proc = Process.Start(psi) ?? throw new JugglerException("CamouBrowser did not start");
        toBrowser.DisposeLocalCopyOfClientHandle();
        fromBrowser.DisposeLocalCopyOfClientHandle();
        return (proc, toBrowser, fromBrowser);
    }

    public async Task<JsonNode?> SendAsync(
        string method,
        JsonObject? parameters = null,
        string? sessionId = null,
        CancellationToken ct = default
    )
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _pending[id] = tcs;
        var message = new JsonObject
        {
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters ?? new JsonObject(),
        };
        if (sessionId is not null)
            message["sessionId"] = sessionId;
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\0");

        await _writeLock.WaitAsync(ct);
        try
        {
            await _toBrowser.WriteAsync(bytes, ct);
            await _toBrowser.FlushAsync(ct);
        }
        catch (IOException e)
        {
            _pending.TryRemove(id, out _);
            throw new JugglerException($"CamouBrowser pipe closed: {e.Message}");
        }
        finally
        {
            _writeLock.Release();
        }
        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        try
        {
            int n;
            while ((n = await _fromBrowser.ReadAsync(buffer)) > 0)
            {
                var start = 0;
                for (
                    var i = Array.IndexOf(buffer, (byte)0, 0, n);
                    i >= 0;
                    i = Array.IndexOf(buffer, (byte)0, start, n - start)
                )
                {
                    message.Write(buffer, start, i - start);
                    Dispatch(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                    message.SetLength(0);
                    start = i + 1;
                }
                message.Write(buffer, start, n - start);
            }
        }
        catch (IOException) { }
        foreach (var tcs in _pending.Values)
            tcs.TrySetException(new JugglerException("CamouBrowser closed"));
    }

    private void Dispatch(string text)
    {
        // A bad message or a throwing handler must not stop the reader: every later reply would be lost.
        try
        {
            if (JsonNode.Parse(text) is not JsonObject msg)
                return;
            var sessionId = msg["sessionId"]?.GetValue<string>();
            if (msg["id"] is not { } idNode)
            {
                RaiseEvent(msg, sessionId);
                return;
            }
            if (!_pending.TryGetValue(idNode.GetValue<int>(), out var tcs))
                return;
            if (msg["error"] is { } error)
            {
                tcs.TrySetException(
                    new JugglerException(
                        error["message"]?.GetValue<string>() ?? error.ToJsonString()
                    )
                );
                return;
            }
            tcs.TrySetResult(msg["result"]);
        }
        catch (Exception e)
        {
            Log.Warn($"Juggler message skipped: {e.Message}");
        }
    }

    private void RaiseEvent(JsonObject msg, string? sessionId)
    {
        if (msg["method"]?.GetValue<string>() is not { } method)
            return;
        OnEvent?.Invoke(method, msg["params"] ?? new JsonObject(), sessionId);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        // Juggler never answers Browser.close; wait for the process to exit instead.
        _ = SendAsync("Browser.close").ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        await _proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        if (!_proc.HasExited)
            _proc.Kill(true);
        await _reader.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        _toBrowser.Dispose();
        _fromBrowser.Dispose();
        _proc.Dispose();
        _writeLock.Dispose();
        try
        {
            Directory.Delete(_profile, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
