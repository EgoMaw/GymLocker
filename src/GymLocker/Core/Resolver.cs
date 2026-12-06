using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace GymLocker.Core;

public sealed class ResolveException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Turns a fuckingfast file page into a signed direct link with one headless Camoufox:
/// load the page, click DOWNLOAD twice, and read
/// <c>hx-redirect</c> off the page's own <c>/f/&lt;id&gt;/go</c> response.
/// </summary>
public sealed class Resolver(string executable) : IAsyncDisposable
{
    // Firefox creeps up in memory over a long batch; a clean restart keeps it flat.
    private const int RecycleAfter = 25;

    private const int Retries = 1;

    private Juggler? _browser;
    private int _uses;

    public async Task<(string SignedUrl, string FileName)> ResolveAsync(
        string url,
        CancellationToken ct
    )
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= Retries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await ResolveOnceAsync(url, ct);
            }
            catch (Exception e)
                when (ct.IsCancellationRequested && e is not OperationCanceledException)
            {
                // Shutdown closed the browser under a running page call: that's a stop, not a failure.
                throw new OperationCanceledException(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                last = e;
                Log.Warn(
                    $"Resolve failed ({attempt + 1}/{Retries + 1}), restarting CamouBrowser: {e.Message}"
                );
                await CloseBrowserAsync();
                await Task.Delay(2000, ct);
            }
        }
        throw new ResolveException($"resolve failed after retries: {last?.Message}", last);
    }

    private async Task<Juggler> BrowserAsync(CancellationToken ct)
    {
        if (_browser is not null && _uses >= RecycleAfter)
        {
            Log.Info($"Recycling CamouBrowser after {_uses} resolves");
            await CloseBrowserAsync();
        }
        if (_browser is null)
        {
            _browser = await Juggler.LaunchAsync(executable, ct);
            await _browser.SendAsync(
                "Browser.enable",
                new JsonObject
                {
                    ["attachToDefaultContext"] = false,
                    ["userPrefs"] = new JsonArray(),
                },
                ct: ct
            );
            _uses = 0;
        }
        return _browser;
    }

    private async Task<(string, string)> ResolveOnceAsync(string url, CancellationToken ct)
    {
        var browser = await BrowserAsync(ct);
        _uses++;
        var started = Stopwatch.StartNew();
        // Closing the browser is what makes a running page call return at once.
        await using var stop = ct.Register(() => _ = CloseBrowserAsync());
        // A fresh context per page, like Python's new_page: no cookies carry over between files.
        var context = (
            await browser.SendAsync(
                "Browser.createBrowserContext",
                new JsonObject { ["removeOnDetach"] = true },
                ct: ct
            )
        )!["browserContextId"]!.GetValue<string>();
        try
        {
            var page = await Page.OpenAsync(browser, context, ct);
            await page.GotoAsync(url.Split('#', 2)[0], ct);
            await Task.Delay(2500, ct);
            var title = (await page.EvaluateAsync("document.title", ct))?.GetValue<string>() ?? "";
            await page.EvaluateAsync("window.open = function(){ return null; }; true", ct);
            await page.ClickAsync("a.link-button", ct);
            await Task.Delay(1200, ct);
            await page.ClickAsync("a.link-button", ct);

            var signed = await page
                .Signed.WaitAsync(TimeSpan.FromSeconds(20), ct)
                .ContinueWith(
                    t => t.IsCompletedSuccessfully ? t.Result : null,
                    TaskScheduler.Default
                );
            ct.ThrowIfCancellationRequested();
            if (signed is null)
                throw new ResolveException("no hx-redirect header captured after 20s");
            var name = Links.PickFileName(url, title);
            Log.Info(
                $"Resolved {Links.FileId(url)} ({name}) in {started.ElapsedMilliseconds} ms, browser use {_uses}/{RecycleAfter}"
            );
            return (signed, name);
        }
        finally
        {
            browser.OnEvent = null;
            if (!ct.IsCancellationRequested)
                await browser
                    .SendAsync(
                        "Browser.removeBrowserContext",
                        new JsonObject { ["browserContextId"] = context },
                        ct: CancellationToken.None
                    )
                    .ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        }
    }

    private async Task CloseBrowserAsync()
    {
        var b = Interlocked.Exchange(ref _browser, null); // the cancel callback and dispose can race here
        if (b is not null)
            await b.DisposeAsync();
    }

    public async ValueTask DisposeAsync() => await CloseBrowserAsync();

    /// <summary>
    /// One page in its own context: the Juggler session, main frame and JS context, request
    /// interception, and the signed link once the <c>/go</c> response shows up.
    /// </summary>
    private sealed class Page
    {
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

        private readonly Juggler _juggler;
        private readonly ConcurrentDictionary<string, string> _requestUrls = new();
        private readonly TaskCompletionSource<string> _session = New<string>();
        private readonly TaskCompletionSource<string> _mainFrame = New<string>();
        private readonly TaskCompletionSource _domReady = New();
        private readonly TaskCompletionSource<string> _signed = New<string>();
        private volatile string? _sessionId;
        private volatile string? _mainFrameId;
        private volatile string? _mainContextId;

        public Task<string> Signed => _signed.Task;

        private Page(Juggler juggler) => _juggler = juggler;

        private static TaskCompletionSource<T> New<T>() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static TaskCompletionSource New() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static async Task<Page> OpenAsync(
            Juggler juggler,
            string context,
            CancellationToken ct
        )
        {
            var page = new Page(juggler);
            juggler.OnEvent = page.Handle;
            await juggler.SendAsync(
                "Browser.setDefaultViewport",
                new JsonObject
                {
                    ["browserContextId"] = context,
                    ["viewport"] = new JsonObject
                    {
                        ["viewportSize"] = new JsonObject { ["width"] = 1280, ["height"] = 720 },
                    },
                },
                ct: ct
            );
            await juggler.SendAsync(
                "Browser.newPage",
                new JsonObject { ["browserContextId"] = context },
                ct: ct
            );
            var timeout = TimeSpan.FromSeconds(15);
            page._sessionId = await page._session.Task.WaitAsync(timeout, ct);
            await page._mainFrame.Task.WaitAsync(timeout, ct);
            await page.SendAsync(
                "Network.setRequestInterception",
                new() { ["enabled"] = true },
                ct
            );
            await page.SendAsync("Page.setCacheDisabled", new() { ["cacheDisabled"] = true }, ct);
            return page;
        }

        private Task<JsonNode?> SendAsync(
            string method,
            JsonObject parameters,
            CancellationToken ct
        ) => _juggler.SendAsync(method, parameters, _sessionId, ct);

        public async Task GotoAsync(string url, CancellationToken ct)
        {
            await SendAsync(
                "Page.navigate",
                new() { ["url"] = url, ["frameId"] = _mainFrameId },
                ct
            );
            await _domReady.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
        }

        public async Task<JsonNode?> EvaluateAsync(string expression, CancellationToken ct)
        {
            var until = Stopwatch.StartNew();
            while (_mainContextId is null && until.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(50, ct);
            if (_mainContextId is not { } contextId)
                throw new TimeoutException("no page JS context");
            var result = await SendAsync(
                "Runtime.evaluate",
                new()
                {
                    ["expression"] = expression,
                    ["returnByValue"] = true,
                    ["executionContextId"] = contextId,
                },
                ct
            );
            if (result?["exceptionDetails"] is { } ex)
                throw new ResolveException($"page script failed: {ex.ToJsonString()}");
            return result?["result"]?["value"];
        }

        /// <summary>
        /// Real input at page coordinates, the way Playwright's Firefox mouse does it: scroll the
        /// element into view, take its centre, then move, press and release.
        /// </summary>
        public async Task ClickAsync(string selector, CancellationToken ct)
        {
            var script = $$"""
                (() => {
                  const el = document.querySelector({{JsonValue.Create(selector).ToJsonString()}});
                  if (!el) return null;
                  el.scrollIntoView({ block: 'center', inline: 'center' });
                  const r = el.getBoundingClientRect();
                  if (r.width === 0 || r.height === 0) return null;
                  return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
                })()
                """;
            var waited = Stopwatch.StartNew();
            JsonNode? point;
            while ((point = await EvaluateAsync(script, ct)) is null)
            {
                if (waited.Elapsed > TimeSpan.FromSeconds(30))
                    throw new TimeoutException($"{selector} never showed up");
                await Task.Delay(250, ct);
            }
            var x = (int)Math.Floor(point["x"]!.GetValue<double>());
            var y = (int)Math.Floor(point["y"]!.GetValue<double>());
            foreach (
                var (type, buttons) in new[] { ("mousemove", 0), ("mousedown", 1), ("mouseup", 0) }
            )
                await SendAsync(
                    "Page.dispatchMouseEvent",
                    new()
                    {
                        ["type"] = type,
                        ["button"] = 0,
                        ["buttons"] = buttons,
                        ["x"] = x,
                        ["y"] = y,
                        ["modifiers"] = 0,
                        ["clickCount"] = type == "mousemove" ? 0 : 1,
                    },
                    ct
                );
        }

        private void Handle(string method, JsonNode p, string? sessionId)
        {
            if (method == "Browser.attachedToTarget")
            {
                // One page per context: the first attach is ours.
                var attached = p["sessionId"]!.GetValue<string>();
                _sessionId ??= attached;
                _session.TrySetResult(attached);
                return;
            }
            if (sessionId is null || sessionId != _sessionId)
                return;
            switch (method)
            {
                case "Page.frameAttached" when p["parentFrameId"] is null:
                    _mainFrameId ??= p["frameId"]!.GetValue<string>();
                    _mainFrame.TrySetResult(_mainFrameId);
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
                        && p["frameId"]?.GetValue<string>() == _mainFrameId:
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
            if (aux?["frameId"]?.GetValue<string>() != _mainFrameId)
                return;
            if (!string.IsNullOrEmpty(aux?["name"]?.GetValue<string>()))
                return; // an isolated world, not the page's own
            _mainContextId = p["executionContextId"]!.GetValue<string>();
        }

        // Only a response header is needed: skip heavy assets (memory) and ads. Never let the
        // browser fetch the signed link itself, or it starts a second download next to aria2's.
        private async Task OnRequestAsync(JsonNode p)
        {
            var requestId = p["requestId"]!.GetValue<string>();
            var requestUrl = p["url"]!.GetValue<string>();
            _requestUrls[requestId] = requestUrl;
            if (p["isIntercepted"]?.GetValue<bool>() != true)
                return;
            var block =
                BlockedCauses.Contains(p["cause"]?.GetValue<string>() ?? "")
                || AdHosts.Any(requestUrl.Contains)
                || requestUrl.Contains("dl.fuckingfast.co", StringComparison.Ordinal);
            try
            {
                if (block)
                    await SendAsync(
                        "Network.abortInterceptedRequest",
                        new() { ["requestId"] = requestId, ["errorCode"] = "failed" },
                        CancellationToken.None
                    );
                else
                    await SendAsync(
                        "Network.resumeInterceptedRequest",
                        new() { ["requestId"] = requestId },
                        CancellationToken.None
                    );
            }
            catch (Exception e) when (e is JugglerException or ObjectDisposedException)
            {
                // The page navigated or closed mid-flight; nothing to answer.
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
    }
}
