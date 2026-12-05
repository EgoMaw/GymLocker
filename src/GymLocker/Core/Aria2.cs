using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace GymLocker.Core;

public sealed class Aria2Exception(string message) : Exception(message);

/// <summary>
/// One aria2.tellStatus result.
/// </summary>
public sealed record Aria2Status(
    string Status,
    long Total,
    long Completed,
    long Speed,
    string? Error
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
public sealed class Aria2(int connectionsPerFile, int concurrentFiles, string? logPath = null)
    : IAsyncDisposable
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:135.0) Gecko/20100101 Firefox/135.0";
    private const string LinuxBuildUrl =
        "https://github.com/abcfy2/aria2-static-build/releases/download/1.37.0/aria2-x86_64-linux-musl_static.zip";
    private const string LinuxBuildSha256 =
        "e0a09b12ef67f35f8a8e4fdddbec851d235b7c31da549d0578bff459032b499a";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _secret =
        "fgdl-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
    private Process? _proc;
    private int _port;

    /// <summary>
    /// An RPC call that failed in a way worth reporting or retrying, not a bug: aria2 said no,
    /// the connection failed, or the request timed out.
    /// </summary>
    public static bool IsRpcFailure(Exception e) =>
        e is Aria2Exception or HttpRequestException or TaskCanceledException;

    /// <summary>
    /// aria2c already on this machine: bundled, else on PATH, else our earlier download. No network.
    /// </summary>
    public static string? FindBinary()
    {
        var bundled = Path.Combine(AppInfo.VendorDir, "aria2c");
        if (File.Exists(bundled))
            return bundled;
        if (Tools.Which("aria2c") is { } found)
            return found;
        var downloaded = Path.Combine(AppInfo.DataDir, "aria2c");
        return File.Exists(downloaded) ? downloaded : null;
    }

    /// <summary>
    /// aria2c: <see cref="FindBinary"/>, else a static build downloaded once into the data dir.
    /// </summary>
    public static async Task<string> EnsureBinaryAsync(CancellationToken ct)
    {
        if (FindBinary() is { } existing)
            return existing;
        var target = Path.Combine(AppInfo.DataDir, "aria2c");

        Log.Info("Downloading aria2c");
        Directory.CreateDirectory(AppInfo.DataDir);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var data = await AppInfo.Downloads.GetByteArrayAsync(LinuxBuildUrl, timeout.Token);
        var got = Convert.ToHexStringLower(SHA256.HashData(data));
        if (got != LinuxBuildSha256)
            throw new Aria2Exception(
                $"aria2c download is corrupt (sha256 {got}, expected {LinuxBuildSha256})."
            );
        using var zip = new ZipArchive(new MemoryStream(data));
        var entry = zip.Entries.FirstOrDefault(e => e.Name == "aria2c")
            ?? throw new Aria2Exception("aria2c not found in downloaded archive");
        entry.ExtractToFile(target, true);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, File.GetUnixFileMode(target) | UnixFileMode.UserExecute);
        return target;
    }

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
        };
        string[] args =
        [
            "--enable-rpc=true",
            $"--rpc-listen-port={_port}",
            $"--rpc-secret={_secret}",
            "--rpc-listen-all=false",
            "--rpc-allow-origin-all=false",
            $"--max-connection-per-server={connectionsPerFile}",
            $"--split={connectionsPerFile}",
            "--min-split-size=4M",
            $"--max-concurrent-downloads={concurrentFiles}",
            "--disk-cache=64M",
            "--continue=true",
            "--auto-file-renaming=false",
            "--allow-overwrite=false",
            "--check-certificate=true",
            "--console-log-level=warn",
            "--summary-interval=0",
            "--no-conf=true",
            $"--user-agent={UserAgent}",
            "--referer=https://fuckingfast.co/",
            "--max-tries=5",
            "--retry-wait=3",
            "--connect-timeout=15",
            "--timeout=60",
            // Exit with us even if we crash before StopAsync.
            $"--stop-with-process={Environment.ProcessId}",
        ];
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        if (logPath is not null)
        {
            psi.ArgumentList.Add($"--log={logPath}");
            psi.ArgumentList.Add("--log-level=notice");
        }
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

    private Task<JsonNode?> CallAsync(string method, params JsonNode?[] args)
    {
        var parameters = new JsonArray { $"token:{_secret}" };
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
        var json = await resp.Content.ReadFromJsonAsync<JsonNode>();
        if (json?["error"] is { } err)
            throw new Aria2Exception(err["message"]?.GetValue<string>() ?? err.ToJsonString());
        resp.EnsureSuccessStatusCode();
        return json?["result"];
    }

    public async Task<string> AddAsync(string url, string dir, string fileName) =>
        (
            await CallAsync(
                "aria2.addUri",
                new JsonArray(url),
                new JsonObject { ["dir"] = dir, ["out"] = fileName }
            )
        )!.GetValue<string>();

    private static JsonArray StatusKeys() =>
        new("status", "totalLength", "completedLength", "downloadSpeed", "errorMessage");

    public async Task<Aria2Status> StatusAsync(string gid) =>
        ParseStatus((await CallAsync("aria2.tellStatus", gid, StatusKeys()))!);

    /// <summary>
    /// Status of many downloads in one request (system.multicall), in the order given.
    /// A gid aria2 no longer knows comes back as null.
    /// </summary>
    public async Task<Aria2Status?[]> StatusManyAsync(IReadOnlyList<string> gids)
    {
        if (gids.Count == 0)
            return [];
        var calls = new JsonArray();
        foreach (var gid in gids)
            calls.Add(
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
            r["errorMessage"]?.GetValue<string>()
        );

    private static long Num(JsonNode? n) => long.TryParse(n?.GetValue<string>(), out var v) ? v : 0;

    public Task PauseAsync(string gid) => CallAsync("aria2.pause", gid);

    public Task UnpauseAsync(string gid) => CallAsync("aria2.unpause", gid);

    public Task PauseAllAsync() => CallAsync("aria2.pauseAll");

    public Task UnpauseAllAsync() => CallAsync("aria2.unpauseAll");

    /// <summary>
    /// aria2 keeps stopped results until purged; unpurged they grow ~10 MB per 1000 downloads.
    /// </summary>
    public async Task PurgeAsync(string gid)
    {
        try
        {
            await CallAsync("aria2.removeDownloadResult", gid);
        }
        catch (Aria2Exception) { }
    }

    public async Task RemoveAsync(string gid)
    {
        foreach (var m in new[] { "aria2.remove", "aria2.forceRemove" })
        {
            try
            {
                await CallAsync(m, gid);
                break;
            }
            catch (Aria2Exception) { }
        }
        await PurgeAsync(gid);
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

public static class Tools
{
    /// <summary>
    /// First executable named `name` on PATH.
    /// </summary>
    public static string? Which(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name))
            .FirstOrDefault(File.Exists);
}
