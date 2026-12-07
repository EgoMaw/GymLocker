using System.Diagnostics;
using System.Text.Json.Nodes;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;

namespace GymLocker.Core.Browser;

internal sealed class ResolveException(string message) : Exception(message);

internal sealed record Resolved(string SignedUrl, string FileName);

internal union ResolveOutcome(Resolved, JobState.Failed);

/// <summary>
/// Turns a fuckingfast file page into a signed direct link with one headless Camoufox:
/// load the page, click DOWNLOAD twice, and read
/// <c>hx-redirect</c> off the page's own <c>/f/&lt;id&gt;/go</c> response.
/// </summary>
internal sealed partial class Resolver(string executable) : IAsyncDisposable
{
    // Firefox creeps up in memory over a long batch; a clean restart keeps it flat.
    private const int RecycleAfter = 25;

    private const int Retries = 1;

    private Juggler? _browser;
    private int _uses;

    /// <summary>
    /// A signed link, or why there is none. Throws only <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<ResolveOutcome> ResolveAsync(string url, CancellationToken ct)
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
        return new JobState.Failed($"resolve failed after retries: {last?.Message}");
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

    private async Task<Resolved> ResolveOnceAsync(string url, CancellationToken ct)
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
            return new(signed, name);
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
}
