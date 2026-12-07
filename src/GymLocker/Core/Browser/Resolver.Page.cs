using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace GymLocker.Core.Browser;

internal sealed partial class Resolver
{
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
        private readonly ConcurrentDictionary<string, string> _requestUrls = new(
            StringComparer.Ordinal
        );
        private readonly TaskCompletionSource<string> _session = New<string>();
        private readonly TaskCompletionSource<string> _mainFrame = New<string>();
        private readonly TaskCompletionSource _domReady = New();
        private readonly TaskCompletionSource<string> _signed = New<string>();
        private volatile string? _sessionId;
        private volatile string? _mainFrameId;

        // Replaced when a navigation destroys the page's JS context; EvaluateAsync waits on the current one.
        private volatile TaskCompletionSource<string> _context = New<string>();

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
            var contextId = await _context.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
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
                    when _context.Task.IsCompletedSuccessfully
                        && p["executionContextId"]?.GetValue<string>() == _context.Task.Result:
                    _context = New<string>();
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
            var context = _context;
            if (context.Task.IsCompleted)
                _context = context = New<string>();
            context.TrySetResult(p["executionContextId"]!.GetValue<string>());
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
                BlockedCauses.Contains(p["cause"]?.GetValue<string>() ?? "", StringComparer.Ordinal)
                || AdHosts.Any(h => requestUrl.Contains(h, StringComparison.Ordinal))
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
