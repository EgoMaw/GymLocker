using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GymLocker.Core.Downloads;

public sealed class Aria2Exception(string message) : Exception(message);

public sealed record Aria2Status(
    string Status,
    long Total,
    long Completed,
    long Speed,
    string? Error,
    int ErrorCode = 0
);

/// <summary>
/// aria2c daemon driven over JSON-RPC.
/// <para>
/// Tuning learned against fuckingfast.co: ONE connection per file by default. The host answers a
/// bounded range request with a Content-Range claiming the rest of the file, aria2 rejects it
/// ("Invalid range header"), so split pieces die. Throughput comes from many files at once.
/// No --lowest-speed-limit: it turns a temporary slowdown into a hard failure.
/// </para>
/// </summary>
public sealed partial class Aria2(
    int connectionsPerFile,
    int concurrentFiles,
    string? logPath = null
) : IAsyncDisposable
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:135.0) Gecko/20100101 Firefox/135.0";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _secret =
        "fgdl-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
    private Process? _proc;
    private int _port;

    public bool Exited => _proc is { HasExited: true };

    /// <summary>An RPC failure worth reporting or retrying, not a bug: aria2 said no, the connection failed, or it timed out.</summary>
    public static bool IsRpcFailure(Exception e) =>
        e is Aria2Exception or HttpRequestException or TaskCanceledException;

    public async Task StartAsync(CancellationToken ct)
    {
        if (_proc is not null)
            return;
        var exe = await EnsureBinaryAsync(ct);
        _port = FreePort();
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in Args())
            psi.ArgumentList.Add(a);
        _proc = Process.Start(psi) ?? throw new Aria2Exception("aria2c did not start");
        // Console output: stdout is progress plus the exit summary (info); stderr is real warnings.
        _proc.OutputDataReceived += (_, e) => LogOutput(e.Data);
        _proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                Log.Warn($"aria2c: {e.Data}");
        };
        _proc.BeginOutputReadLine();
        _proc.BeginErrorReadLine();
        Log.Info(
            $"aria2c started on port {_port}: {connectionsPerFile} connection(s)/file, {concurrentFiles} file(s) at once"
        );
        await WaitForRpcAsync(ct);
    }

    private IEnumerable<string> Args()
    {
        string[] args =
        [
            "--enable-rpc=true",
            $"--rpc-listen-port={_port}",
            $"--rpc-secret={_secret}",
            $"--max-connection-per-server={connectionsPerFile}",
            $"--split={connectionsPerFile}",
            "--min-split-size=4M",
            $"--max-concurrent-downloads={concurrentFiles}",
            "--disk-cache=64M",
            "--continue=true",
            "--auto-file-renaming=false",
            "--console-log-level=warn",
            "--summary-interval=0",
            "--no-conf=true",
            $"--user-agent={UserAgent}",
            "--referer=https://fuckingfast.co/",
            "--max-tries=5",
            "--retry-wait=3",
            "--connect-timeout=15",
            "--timeout=60",
            // Exit with us even if we crash before DisposeAsync.
            $"--stop-with-process={Environment.ProcessId}",
        ];
        return logPath is null ? args : [.. args, $"--log={logPath}", "--log-level=notice"];
    }

    private async Task WaitForRpcAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await CallAsync("aria2.getVersion");
                return;
            }
            catch (Exception e) when (IsRpcFailure(e))
            {
                last = e;
                await Task.Delay(200, ct);
            }
        }
        await DisposeAsync();
        throw new Aria2Exception($"aria2c RPC did not start in time: {last?.Message}");
    }

    private static void LogOutput(string? line)
    {
        // "[DL:3.0MiB][#1073f9 …]" and "[#14b275 80MiB/500MiB(16%) …]" readouts repeat every second;
        // the app shows that already.
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith('['))
            return;
        Log.Info($"aria2c: {line}");
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public Task<JsonNode?> CallAsync(string method, params JsonNode?[] args)
    {
        var parameters = new JsonArray(JsonValue.Create($"token:{_secret}"));
        foreach (var a in args)
            parameters.Add(a);
        return SendAsync(method, parameters);
    }

    private async Task<JsonNode?> SendAsync(string method, JsonArray parameters)
    {
        var body = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "fgdl",
            ["method"] = method,
            ["params"] = parameters,
        };
        // aria2 can't parse chunked bodies, so send a sized string instead of PostAsJsonAsync's stream.
        using var content = new StringContent(
            body.ToJsonString(),
            System.Text.Encoding.UTF8,
            "application/json"
        );
        using var resp = await Http.PostAsync($"http://127.0.0.1:{_port}/jsonrpc", content);
        var text = await resp.Content.ReadAsStringAsync();
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            // An error page or an empty body, not an aria2 reply.
            resp.EnsureSuccessStatusCode();
            throw new Aria2Exception("aria2 sent a reply that isn't JSON");
        }
        // aria2 reports an RPC error as HTTP 400 with a JSON body, so read the body before the status.
        if (json?["error"] is { } err)
            throw new Aria2Exception(err["message"]?.GetValue<string>() ?? err.ToJsonString());
        resp.EnsureSuccessStatusCode();
        return json?["result"];
    }

    /// <summary>
    /// With <paramref name="paused"/> it waits until unpaused: aria2.pauseAll only pauses what already
    /// exists, so new downloads would otherwise start anyway.
    /// </summary>
    public async Task<string> AddAsync(
        string url,
        string dir,
        string fileName,
        bool paused = false
    ) =>
        (
            await CallAsync(
                "aria2.addUri",
                new JsonArray(url),
                new JsonObject
                {
                    ["dir"] = dir,
                    ["out"] = fileName,
                    ["pause"] = paused ? "true" : "false",
                }
            )
        )!.GetValue<string>();

    /// <summary>0 lifts the limit.</summary>
    public Task SetSpeedLimitAsync(int mbps) =>
        CallAsync(
            "aria2.changeGlobalOption",
            new JsonObject { ["max-overall-download-limit"] = $"{mbps}M" }
        );

    public Task SetConcurrentFilesAsync(int files) =>
        CallAsync(
            "aria2.changeGlobalOption",
            new JsonObject { ["max-concurrent-downloads"] = $"{files}" }
        );

    private static JsonArray StatusKeys() =>
        new(
            "status",
            "totalLength",
            "completedLength",
            "downloadSpeed",
            "errorMessage",
            "errorCode"
        );

    /// <summary>One system.multicall for many gids, in order; a gid aria2 no longer knows comes back as null.</summary>
    public async Task<Aria2Status?[]> StatusManyAsync(IReadOnlyList<string> gids)
    {
        if (gids.Count == 0)
            return [];
        var calls = new JsonArray();
        foreach (var gid in gids)
            calls.Add(
                (JsonNode)
                    new JsonObject
                    {
                        ["methodName"] = "aria2.tellStatus",
                        // multicall itself takes no token; each inner call carries its own.
                        ["params"] = new JsonArray($"token:{_secret}", gid, StatusKeys()),
                    }
            );
        return ParseMulticall(
            (JsonArray)(await SendAsync("system.multicall", new JsonArray(calls)))!
        );
    }

    /// <summary>
    /// A multicall reply holds <c>[result]</c> per success or a <c>{code, message}</c> fault per failure.
    /// A fault (e.g. a gid aria2 no longer knows) becomes null, so one bad gid can't sink the rest.
    /// </summary>
    internal static Aria2Status?[] ParseMulticall(JsonArray results) =>
        results.Select(r => r is JsonArray { Count: 1 } ok ? ParseStatus(ok[0]!) : null).ToArray();

    private static Aria2Status ParseStatus(JsonNode r) =>
        new(
            r["status"]?.GetValue<string>() ?? "",
            Num(r["totalLength"]),
            Num(r["completedLength"]),
            Num(r["downloadSpeed"]),
            r["errorMessage"]?.GetValue<string>(),
            (int)Num(r["errorCode"])
        );

    private static long Num(JsonNode? n) =>
        long.TryParse(
            n?.GetValue<string>(),
            System.Globalization.CultureInfo.InvariantCulture,
            out var v
        )
            ? v
            : 0;

    /// <summary>
    /// Stops a download (gracefully, else forced) and drops its result: unpurged results grow ~10 MB
    /// per 1000 downloads. Best effort: a step fails harmlessly when the download is already gone.
    /// </summary>
    public async Task RemoveAsync(string gid)
    {
        foreach (
            var method in new[]
            {
                "aria2.remove",
                "aria2.forceRemove",
                "aria2.removeDownloadResult",
            }
        )
        {
            try
            {
                await CallAsync(method, gid);
            }
            catch (Exception e) when (IsRpcFailure(e)) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        var p = _proc;
        _proc = null;
        if (p is null)
            return;
        try
        {
            await CallAsync("aria2.shutdown");
        }
        catch (Exception e) when (IsRpcFailure(e)) { }
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await p.WaitForExitAsync(wait.Token);
        }
        catch (OperationCanceledException)
        {
            p.Kill();
        }
        p.Dispose();
    }
}
