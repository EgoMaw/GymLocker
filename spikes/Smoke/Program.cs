// Throwaway smoke run: scrape a FitGirl page, queue the first N parts, watch them download for a while, cancel.
// Usage: dotnet run -- [fitgirl-page] [files] [seconds]
using GymLocker.Core;

var page = args.ElementAtOrDefault(0) ?? throw new ArgumentException("Usage: Smoke <fitgirl-page> [files] [seconds]");
var count = int.Parse(args.ElementAtOrDefault(1) ?? "2");
var seconds = int.Parse(args.ElementAtOrDefault(2) ?? "40");

var scraped = await Scraper.FetchAsync(page, CancellationToken.None);
Console.WriteLine(
    $"scraped {scraped.Links.Count} links, title '{scraped.Title}', game '{Links.GameTitleFromLinks(scraped.Links)}'"
);
var urls = scraped.Links.Take(count).ToList();

var browser = await BrowserSetup.CheckAsync(Settings.Load().BrowserPath, CancellationToken.None);
if (!browser.Usable)
    throw new Exception($"no usable Camoufox: {browser.Message}");
var dir = Directory.CreateTempSubdirectory("fgdl-smoke-").FullName;
var settings = new Settings { ConcurrentFiles = count, ResolverWorkers = 2 };
await using var s = new Scheduler(settings) { BrowserExecutable = browser.Executable };
s.Notice += (k, m) => Console.WriteLine($"[{k}] {m}");
Snapshot? last = null;
s.Changed += snap => last = snap;
await s.AddBatchAsync(urls, new Batch(Links.BatchFolderName(urls, null), dir, false, false));

for (var t = 0; t < seconds; t += 5)
{
    await Task.Delay(5000);
    if (last is null)
        continue;
    Console.WriteLine(
        $"t={t + 5}s running={last.Running} speed={Format.Speed(last.Speed)} done={last.Done} failed={last.Failed}"
    );
    foreach (var j in last.Jobs)
        Console.WriteLine(
            $"   {j.State, -11} {j.Status, -22} {Format.Bytes(j.Completed)}/{Format.Bytes(j.Total)} {j.FileName} {j.Error}"
        );
}
await s.CancelAllAsync();
await Task.Delay(1500);
Console.WriteLine(
    $"after cancel: running={last?.Running} states={string.Join(",", last!.Jobs.Select(j => j.State))}"
);
Console.WriteLine($"files: {string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName))}");
