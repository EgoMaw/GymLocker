using System.Diagnostics;
using Microsoft.Playwright;

namespace GymLocker.Core;

public sealed class ResolveException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Turns a fuckingfast file page into a signed direct link with one headless Camoufox:
/// load the page, click DOWNLOAD twice, and read
/// <c>hx-redirect</c> off the page's own <c>/f/&lt;id&gt;/go</c> response.
/// </summary>
public sealed class Resolver(IPlaywright playwright, string executable) : IAsyncDisposable
{
    // Firefox creeps up in memory over a long batch; a clean restart keeps it flat.
    private const int RecycleAfter = 25;

    private const int Retries = 1;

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

    private IBrowser? _browser;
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
                    $"Resolve failed ({attempt + 1}/{Retries + 1}), restarting Camoufox: {e.Message}"
                );
                await CloseBrowserAsync();
                await Task.Delay(2000, ct);
            }
        }
        throw new ResolveException($"resolve failed after retries: {last?.Message}", last);
    }

    private async Task<IBrowser> BrowserAsync()
    {
        if (_browser is not null && _uses >= RecycleAfter)
        {
            Log.Info($"Recycling Camoufox after {_uses} resolves");
            await CloseBrowserAsync();
        }
        if (_browser is null)
        {
            _browser = await playwright.Firefox.LaunchAsync(
                new() { ExecutablePath = executable, Headless = true }
            );
            _uses = 0;
        }
        return _browser;
    }

    private async Task<(string, string)> ResolveOnceAsync(string url, CancellationToken ct)
    {
        var browser = await BrowserAsync();
        _uses++;
        var started = Stopwatch.StartNew();
        // A fresh context per page, like Python's new_page: no cookies carry over between files.
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        // Playwright's page calls take no token; closing the browser is what makes them return at once.
        await using var stop = ct.Register(() => _ = CloseBrowserAsync());
        string? signed = null;

        await page.RouteAsync("**/*", async route =>
        {
            var req = route.Request;
            try
            {
                // Only a response header is needed: skip heavy assets (memory) and ads. Never let the
                // browser fetch the signed link itself, or it starts a second download next to aria2's.
                if (
                    req.ResourceType is "image" or "media" or "font"
                    || AdHosts.Any(req.Url.Contains)
                    || req.Url.Contains("dl.fuckingfast.co")
                )
                    await route.AbortAsync();
                else
                    await route.ContinueAsync();
            }
            catch (PlaywrightException)
            {
                // The page navigated mid-flight; nothing to answer.
            }
        });
        page.Response += (_, resp) =>
        {
            if (
                resp.Url.TrimEnd('/').EndsWith("/go", StringComparison.Ordinal)
                && resp.Url.Contains("/f/", StringComparison.Ordinal)
                && resp.Headers.TryGetValue("hx-redirect", out var hx)
            )
                signed = hx;
        };

        await page.GotoAsync(
            url.Split('#', 2)[0],
            new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60_000 }
        );
        await Task.Delay(2500, ct);
        var title = await page.TitleAsync();
        await page.EvaluateAsync("window.open = function(){ return null; }");
        await page.ClickAsync("a.link-button", new() { Timeout = 30_000 });
        await Task.Delay(1200, ct);
        await page.ClickAsync("a.link-button", new() { Timeout = 30_000 });

        var sw = Stopwatch.StartNew();
        while (signed is null && sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(200, ct);
        }
        if (signed is null)
            throw new ResolveException("no hx-redirect header captured after 20s");
        var name = Links.PickFileName(url, title);
        Log.Info(
            $"Resolved {Links.FileId(url)} ({name}) in {started.ElapsedMilliseconds} ms, browser use {_uses}/{RecycleAfter}"
        );
        return (new Uri(new Uri(url), signed).AbsoluteUri, name);
    }

    private async Task CloseBrowserAsync()
    {
        var b = Interlocked.Exchange(ref _browser, null); // the cancel callback and dispose can race here
        if (b is null)
            return;
        try
        {
            await b.CloseAsync();
        }
        catch (PlaywrightException) { }
    }

    public async ValueTask DisposeAsync() => await CloseBrowserAsync();
}
