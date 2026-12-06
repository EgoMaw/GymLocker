// Throwaway spike: resolve one fuckingfast link by talking Juggler (Playwright's Firefox protocol)
// to Camoufox directly, with no Node and no Playwright package.
// Usage: dotnet run -- <camoufox-bin> <fuckingfast-url>
//
// Protocol facts, taken from Playwright 1.62's coreBundle.js (server/firefox/*):
// - Launch: camoufox-bin -no-remote -headless -profile <dir> -juggler-pipe -silent
// - The browser reads commands on fd 3 and writes replies/events on fd 4: JSON, each message ends with \0.
// - Stderr prints "Juggler listening to the pipe" when ready.
// - Messages: {id, method, params, sessionId?}; replies {id, result|error}; events {method, params, sessionId?}.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

var exe = args[0];
var url = args[1];

var profile = Directory.CreateTempSubdirectory("fgdl-juggler-").FullName;
await using var juggler = await Juggler.LaunchAsync(exe, profile);
var sw = Stopwatch.StartNew();

var info = await juggler.SendAsync("Browser.getInfo");
Console.WriteLine($"browser: {info?["version"]} ({info?["userAgent"]})");
await juggler.SendAsync(
    "Browser.enable",
    new JsonObject { ["attachToDefaultContext"] = false, ["userPrefs"] = new JsonArray() }
);

var page = new PageState { Juggler = juggler };
juggler.OnEvent = page.Handle;

var context = await juggler.SendAsync(
    "Browser.createBrowserContext",
    new JsonObject { ["removeOnDetach"] = true }
);
var contextId = context!["browserContextId"]!.GetValue<string>();

// Same context setup Playwright 1.62 sends before Browser.newPage (from a DEBUG=pw:protocol log).
foreach (
    var (method, extra) in new (string, JsonObject)[]
    {
        ("Browser.setInitScripts", new() { ["scripts"] = new JsonArray() }),
        (
            "Browser.setDownloadOptions",
            new() { ["downloadOptions"] = new JsonObject { ["behavior"] = "cancel" } }
        ),
        (
            "Browser.setDefaultViewport",
            new()
            {
                ["viewport"] = new JsonObject
                {
                    ["viewportSize"] = new JsonObject { ["width"] = 1280, ["height"] = 720 },
                    ["deviceScaleFactor"] = 1,
                    ["isMobile"] = false,
                },
            }
        ),
        ("Browser.setColorScheme", new() { ["colorScheme"] = "light" }),
        ("Browser.setReducedMotion", new() { ["reducedMotion"] = "no-preference" }),
        ("Browser.setForcedColors", new() { ["forcedColors"] = "none" }),
        ("Browser.setContrast", new() { ["contrast"] = "no-preference" }),
    }
)
{
    extra["browserContextId"] = contextId;
    await juggler.SendAsync(method, extra);
    Console.WriteLine($"  ok {method}");
}
var newPage = await juggler.SendAsync(
    "Browser.newPage",
    new JsonObject { ["browserContextId"] = contextId }
);
var targetId = newPage!["targetId"]!.GetValue<string>();
var session = await page.WaitForSessionAsync(targetId, TimeSpan.FromSeconds(15));
await page.WaitForMainFrameAsync(TimeSpan.FromSeconds(15));
Console.WriteLine($"page ready: session {session}, frame {page.MainFrameId}");

await juggler.SendAsync(
    "Network.setRequestInterception",
    new JsonObject { ["enabled"] = true },
    session
);
await juggler.SendAsync(
    "Page.setCacheDisabled",
    new JsonObject { ["cacheDisabled"] = true },
    session
);

await juggler.SendAsync(
    "Page.navigate",
    new JsonObject { ["url"] = url.Split('#', 2)[0], ["frameId"] = page.MainFrameId },
    session
);
await page.WaitForDomContentLoadedAsync(TimeSpan.FromSeconds(60));
await Task.Delay(2500);

var title = await page.EvaluateAsync("document.title");
Console.WriteLine($"title: {title}");
await page.EvaluateAsync("window.open = function(){ return null; }; true");

await page.ClickAsync("a.link-button", TimeSpan.FromSeconds(30));
await Task.Delay(1200);
await page.ClickAsync("a.link-button", TimeSpan.FromSeconds(30));

var signed = await page.WaitForSignedLinkAsync(TimeSpan.FromSeconds(20));
Console.WriteLine(
    signed is null
        ? $"FAIL: no hx-redirect after {sw.ElapsedMilliseconds} ms ({page.GoStatus ?? "no /go response"})"
        : $"OK in {sw.ElapsedMilliseconds} ms: {signed[..Math.Min(48, signed.Length)]}..."
);

Directory.Delete(profile, true);

/// <summary>
/// One Camoufox process and its Juggler pipe.
/// </summary>
sealed class Juggler : IAsyncDisposable
{
    private readonly Process _proc;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Task _reader;
    private int _nextId;

    public Action<string, JsonNode?, string?>? OnEvent { get; set; }

    private Juggler(Process proc)
    {
        _proc = proc;
        _reader = Task.Run(ReadLoopAsync);
    }

    /// <summary>
    /// .NET can't hand a child extra file descriptors, so a shell moves our stdin to its fd 3 and
    /// its fd 4 to our stdout, then sends the browser's own stdout to stderr.
    /// </summary>
    public static async Task<Juggler> LaunchAsync(string exe, string profile)
    {
        var psi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        string[] args =
        [
            "-c",
            "exec \"$0\" \"$@\" 3<&0 4>&1 0</dev/null 1>&2",
            exe,
            "-no-remote",
            "-headless",
            "-profile",
            profile,
            "-juggler-pipe",
            "-silent",
        ];
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("camoufox did not start");

        var ready = new TaskCompletionSource();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
                return;
            Console.Error.WriteLine($"[camoufox] {e.Data}");
            if (e.Data.Contains("Juggler listening to the pipe", StringComparison.Ordinal))
                ready.TrySetResult();
        };
        proc.BeginErrorReadLine();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return new Juggler(proc);
    }

    public async Task<JsonNode?> SendAsync(
        string method,
        JsonObject? parameters = null,
        string? sessionId = null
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
        await _writeLock.WaitAsync();
        try
        {
            await _proc.StandardInput.BaseStream.WriteAsync(bytes);
            await _proc.StandardInput.BaseStream.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }
        return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    private async Task ReadLoopAsync()
    {
        var stream = _proc.StandardOutput.BaseStream;
        var buffer = new byte[64 * 1024];
        var pending = new MemoryStream();
        int n;
        while ((n = await stream.ReadAsync(buffer)) > 0)
        {
            var start = 0;
            for (var i = 0; i < n; i++)
            {
                if (buffer[i] != 0)
                    continue;
                pending.Write(buffer, start, i - start);
                Dispatch(Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length));
                pending.SetLength(0);
                start = i + 1;
            }
            pending.Write(buffer, start, n - start);
        }
        foreach (var tcs in _pending.Values)
            tcs.TrySetException(new IOException("Juggler pipe closed"));
    }

    private void Dispatch(string text)
    {
        var msg = JsonNode.Parse(text);
        if (msg is null)
            return;
        var sessionId = msg["sessionId"]?.GetValue<string>();

        if (msg["id"] is not { } idNode)
        {
            OnEvent?.Invoke(msg["method"]!.GetValue<string>(), msg["params"], sessionId);
            return;
        }
        if (!_pending.TryRemove(idNode.GetValue<int>(), out var tcs))
            return;
        if (msg["error"] is { } error)
        {
            tcs.TrySetException(
                new InvalidOperationException($"Juggler error: {error.ToJsonString()}")
            );
            return;
        }
        tcs.TrySetResult(msg["result"]);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await SendAsync("Browser.close").WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidOperationException)
        { }
        if (!_proc.HasExited)
            _proc.Kill(true);
        await _reader.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
        _proc.Dispose();
    }
}

/// <summary>
/// What the spike tracks about its one page: session, main frame, main-world JS context,
/// request URLs for interception, and the /go response.
/// </summary>
sealed class PageState
{
    // Same blocking as Core/Resolver.cs: heavy assets, ads, and the signed file itself.
    private static readonly string[] BlockedCauses =
    [
        "TYPE_IMAGE",
        "TYPE_IMAGESET",
        "TYPE_MEDIA",
        "TYPE_FONT",
    ];
    private static readonly string[] AdHosts =
    [
        "c8yq5.sbs",
        "doubleclick.net",
        "googlesyndication",
        "googletagmanager",
        ".sbs/?tag=",
        "adservice",
        "adnxs",
    ];

    private readonly ConcurrentDictionary<string, string> _sessions = new();
    private readonly ConcurrentDictionary<string, string> _requestUrls = new();
    private readonly TaskCompletionSource _domReady = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly TaskCompletionSource<string> _signed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    public Juggler? Juggler { get; set; }
    public string? Session { get; set; }
    public string? MainFrameId { get; private set; }
    public string? GoStatus { get; private set; }
    private string? _mainContextId;

    public void Handle(string method, JsonNode? p, string? sessionId)
    {
        if (p is null)
            return;
        if (method == "Browser.attachedToTarget")
        {
            var attached = p["sessionId"]!.GetValue<string>();
            _sessions[p["targetInfo"]!["targetId"]!.GetValue<string>()] = attached;
            // One page only: claim its session now, so its first events (frame, JS context) aren't dropped.
            Session ??= attached;
            // Juggler holds the page (and the Browser.newPage reply) until the client sets init scripts.
            _ = Juggler!.SendAsync(
                "Page.setInitScripts",
                new JsonObject
                {
                    ["scripts"] = new JsonArray(
                        new JsonObject
                        {
                            ["script"] = "(() => {})();",
                            ["worldName"] = "__utility_world__",
                        }
                    ),
                },
                attached
            );
            return;
        }
        if (sessionId is null || sessionId != Session)
            return;

        switch (method)
        {
            case "Page.frameAttached" when p["parentFrameId"] is null:
                MainFrameId ??= p["frameId"]!.GetValue<string>();
                break;
            case "Runtime.executionContextCreated":
                OnContextCreated(p);
                break;
            case "Runtime.executionContextDestroyed"
                when p["executionContextId"]?.GetValue<string>() == _mainContextId:
                _mainContextId = null;
                break;
            case "Page.eventFired"
                when p["name"]?.GetValue<string>() == "DOMContentLoaded"
                    && p["frameId"]?.GetValue<string>() == MainFrameId:
                _domReady.TrySetResult();
                break;
            case "Network.requestWillBeSent":
                _ = OnRequestAsync(p);
                break;
            case "Network.responseReceived":
                OnResponse(p);
                break;
        }
    }

    private void OnContextCreated(JsonNode p)
    {
        var aux = p["auxData"];
        if (aux?["frameId"]?.GetValue<string>() != MainFrameId)
            return;
        if (!string.IsNullOrEmpty(aux?["name"]?.GetValue<string>()))
            return; // utility world, not the page's own
        _mainContextId = p["executionContextId"]!.GetValue<string>();
    }

    private async Task OnRequestAsync(JsonNode p)
    {
        var requestId = p["requestId"]!.GetValue<string>();
        var requestUrl = p["url"]!.GetValue<string>();
        _requestUrls[requestId] = requestUrl;
        if (p["isIntercepted"]?.GetValue<bool>() != true)
            return;

        var cause = p["cause"]?.GetValue<string>() ?? "";
        var block =
            BlockedCauses.Contains(cause)
            || AdHosts.Any(requestUrl.Contains)
            || requestUrl.Contains("dl.fuckingfast.co", StringComparison.Ordinal);
        try
        {
            if (block)
                await Juggler!.SendAsync(
                    "Network.abortInterceptedRequest",
                    new JsonObject { ["requestId"] = requestId, ["errorCode"] = "failed" },
                    Session
                );
            else
                await Juggler!.SendAsync(
                    "Network.resumeInterceptedRequest",
                    new JsonObject { ["requestId"] = requestId },
                    Session
                );
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine($"[route] {requestUrl}: {e.Message}"); // request already gone, usually a navigation
        }
    }

    private void OnResponse(JsonNode p)
    {
        if (!_requestUrls.TryGetValue(p["requestId"]!.GetValue<string>(), out var responseUrl))
            return;
        if (
            !responseUrl.TrimEnd('/').EndsWith("/go", StringComparison.Ordinal)
            || !responseUrl.Contains("/f/", StringComparison.Ordinal)
        )
            return;
        GoStatus = $"/go -> {p["status"]}";
        Console.WriteLine(GoStatus);
        var hx = p["headers"]
            ?.AsArray()
            .FirstOrDefault(h =>
                string.Equals(
                    h?["name"]?.GetValue<string>(),
                    "hx-redirect",
                    StringComparison.OrdinalIgnoreCase
                )
            );
        if (hx?["value"]?.GetValue<string>() is not { } value)
            return;
        _signed.TrySetResult(new Uri(new Uri(responseUrl), value).AbsoluteUri);
    }

    public async Task<string> WaitForSessionAsync(string targetId, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (_sessions.TryGetValue(targetId, out var s))
                return s;
            await Task.Delay(50);
        }
        throw new TimeoutException("page session never attached");
    }

    public async Task WaitForMainFrameAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (MainFrameId is null && DateTime.UtcNow < until)
            await Task.Delay(50);
        if (MainFrameId is null)
            throw new TimeoutException("main frame never attached");
    }

    public Task WaitForDomContentLoadedAsync(TimeSpan timeout) => _domReady.Task.WaitAsync(timeout);

    public async Task<string?> WaitForSignedLinkAsync(TimeSpan timeout)
    {
        try
        {
            return await _signed.Task.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public async Task<JsonNode?> EvaluateAsync(string expression)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (_mainContextId is null && DateTime.UtcNow < until)
            await Task.Delay(50);
        if (_mainContextId is not { } contextId)
            throw new TimeoutException("no main-world execution context");

        var result = await Juggler!.SendAsync(
            "Runtime.evaluate",
            new JsonObject
            {
                ["expression"] = expression,
                ["returnByValue"] = true,
                ["executionContextId"] = contextId,
            },
            Session
        );
        if (result?["exceptionDetails"] is { } ex)
            throw new InvalidOperationException($"evaluate threw: {ex.ToJsonString()}");
        return result?["result"]?["value"];
    }

    /// <summary>
    /// Juggler clicks are real input at page coordinates: scroll the element into view, take its
    /// centre, then move, press and release, the way Playwright's FF mouse does it.
    /// </summary>
    public async Task ClickAsync(string selector, TimeSpan timeout)
    {
        var script = $$"""
            (() => {
              const el = document.querySelector({{System.Text.Json.Nodes.JsonValue.Create(
                selector
            )!.ToJsonString()}});
              if (!el) return null;
              el.scrollIntoView({ block: 'center', inline: 'center' });
              const r = el.getBoundingClientRect();
              if (r.width === 0 || r.height === 0) return null;
              return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
            })()
            """;
        var until = DateTime.UtcNow + timeout;
        JsonNode? point = null;
        while (point is null && DateTime.UtcNow < until)
        {
            point = await EvaluateAsync(script);
            if (point is null)
                await Task.Delay(250);
        }
        if (point is null)
            throw new TimeoutException($"{selector} never became visible");

        var x = (int)Math.Floor(point["x"]!.GetValue<double>());
        var y = (int)Math.Floor(point["y"]!.GetValue<double>());
        await Mouse("mousemove", x, y, button: 0, buttons: 0);
        await Mouse("mousedown", x, y, button: 0, buttons: 1);
        await Mouse("mouseup", x, y, button: 0, buttons: 0);
    }

    private Task<JsonNode?> Mouse(string type, int x, int y, int button, int buttons)
    {
        var p = new JsonObject
        {
            ["type"] = type,
            ["button"] = button,
            ["buttons"] = buttons,
            ["x"] = x,
            ["y"] = y,
            ["modifiers"] = 0,
        };
        if (type != "mousemove")
            p["clickCount"] = 1;
        return Juggler!.SendAsync("Page.dispatchMouseEvent", p, Session);
    }
}
