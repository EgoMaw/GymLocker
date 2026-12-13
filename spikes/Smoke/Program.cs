// Throwaway smoke run: scrape a FitGirl page, queue the first N parts, watch them download for a while, cancel.
// Usage: dotnet run -- [fitgirl-page] [files] [seconds]
using System.Text.Json;
using GymLocker.Core;
using GymLocker.Core.Browser;
using GymLocker.Core.Downloads;
using GymLocker.Core.Site;

// Read the user's browser choice, then point the config folder (queue.json, config.json, logs) at a
// temp dir before anything touches AppInfo, so a smoke run never lands in the real queue.
// The data folder (Camoufox, aria2c) stays real.
var realConfig = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "GymLocker",
    "config.json"
);
string? browserPath = null;
if (File.Exists(realConfig))
{
    using var doc = JsonDocument.Parse(File.ReadAllText(realConfig));
    if (doc.RootElement.TryGetProperty("browser_path", out var bp))
        browserPath = bp.GetString();
}
var configDir = Directory.CreateTempSubdirectory("fgdl-smoke-config-").FullName;
Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", configDir);
Environment.SetEnvironmentVariable("APPDATA", configDir);

var page = args.ElementAtOrDefault(0)
    ?? throw new ArgumentException("Usage: Smoke <fitgirl-page> [files] [seconds]");
var count = int.Parse(args.ElementAtOrDefault(1) ?? "2");
var seconds = int.Parse(args.ElementAtOrDefault(2) ?? "40");

var scraped = await Scraper.FetchAsync(page, CancellationToken.None);
Console.WriteLine(
    $"scraped {scraped.Links.Count} links, title '{scraped.Title}', game '{Links.GameTitleFromLinks(scraped.Links)}'"
);
var urls = scraped.Links.Take(count).ToList();

var browser = await BrowserSetup.CheckAsync(browserPath, CancellationToken.None);
if (browser is not BrowserCheck.Found found)
    throw new Exception($"no usable Camoufox: {browser.Message}");
var dir = Directory.CreateTempSubdirectory("fgdl-smoke-").FullName;
var settings = new Settings { ConcurrentFiles = count, ResolverWorkers = 2 };
await using var s = new Scheduler(settings) { BrowserExecutable = found.Executable };
s.Notice += n => Console.WriteLine($"[{n.Kind}] {n.Title} {n.Text}");
Snapshot? last = null;
s.Changed += snap => last = snap;
await s.AddBatchAsync(urls, new Batch(Links.BatchFolderName(urls, null), dir, false, false));

for (var t = 0; t < seconds; t += 5)
{
    await Task.Delay(5000);
    if (last is null)
        continue;
    var jobs = last.Jobs.ToList();
    Console.WriteLine(
        $"t={t + 5}s running={last.Running} speed={Format.Speed(jobs.Sum(j => j.Speed))} done={jobs.Count(j => j.State is JobState.Done)} failed={jobs.Count(j => j.State is JobState.Failed)}"
    );
    foreach (var j in jobs)
        Console.WriteLine(
            $"   {j.State, -40} {j.Status, -22} {Format.Bytes(j.Completed)}/{Format.Bytes(j.Total)} {j.FileName}"
        );
}
await s.CancelAllAsync();
await Task.Delay(1500);
Console.WriteLine(
    $"after cancel: running={last?.Running} states={string.Join(",", last!.Jobs.Select(j => j.State))}"
);
Console.WriteLine($"files: {string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName))}");
