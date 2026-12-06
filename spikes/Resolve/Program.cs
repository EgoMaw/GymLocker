// Throwaway spike: can Playwright .NET drive Camoufox through the fuckingfast flow?
// Usage: dotnet run -- <camoufox-bin> <url> [launch-options.json]
// Without the json: bare Camoufox. With it: the env and prefs from Python camoufox's launch_options().
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

var exe = args[0];
var url = args[1];
var env = new Dictionary<string, string>();
foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
    env[(string)e.Key] = (string)e.Value!;
var prefs = new Dictionary<string, object>();
if (args.Length > 2)
{
    using var doc = JsonDocument.Parse(File.ReadAllText(args[2]));
    foreach (var p in doc.RootElement.GetProperty("env").EnumerateObject())
        env[p.Name] = p.Value.GetString()!;
    foreach (var p in doc.RootElement.GetProperty("firefox_user_prefs").EnumerateObject())
        prefs[p.Name] = p.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => p.Value.GetInt32(),
            _ => p.Value.GetString()!,
        };
}

using var pw = await Playwright.CreateAsync();
var sw = Stopwatch.StartNew();
await using var browser = await pw.Firefox.LaunchAsync(
    new()
    {
        ExecutablePath = exe,
        Headless = true,
        Env = env,
        FirefoxUserPrefs = prefs,
    }
);
Console.WriteLine($"launched {browser.Version} in {sw.ElapsedMilliseconds} ms");
var page = await browser.NewPageAsync();
string? signed = null;
await page.RouteAsync("**/*", async r =>
{
    var req = r.Request;
    if (req.ResourceType is "image" or "media" or "font" || req.Url.Contains("dl.fuckingfast.co"))
        await r.AbortAsync();
    else
        await r.ContinueAsync();
});
page.Response += (_, resp) =>
{
    if (!resp.Url.TrimEnd('/').EndsWith("/go"))
        return;
    Console.WriteLine($"/go -> {resp.Status}");
    if (resp.Headers.TryGetValue("hx-redirect", out var hx))
        signed = hx;
};
await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60_000 });
await page.WaitForTimeoutAsync(2500);
Console.WriteLine($"title: {await page.TitleAsync()}");
await page.EvaluateAsync("window.open = function(){ return null; }");
await page.ClickAsync("a.link-button", new() { Timeout = 30_000 });
await page.WaitForTimeoutAsync(1200);
await page.ClickAsync("a.link-button", new() { Timeout = 30_000 });
for (var i = 0; i < 100 && signed is null; i++)
    await page.WaitForTimeoutAsync(200);
Console.WriteLine(
    signed is null
        ? "FAIL: no hx-redirect"
        : $"OK in {sw.ElapsedMilliseconds} ms: {signed[..Math.Min(48, signed.Length)]}..."
);
