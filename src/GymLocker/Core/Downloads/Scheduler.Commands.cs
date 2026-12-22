using GymLocker.Core.Site;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.Core.Downloads;

public sealed partial class Scheduler
{
    public sealed record AddResult(int Queued, int Requeued, int Skipped);

    /// <summary>
    /// Queues a game's links. A folder already listed reuses that game; a listed link is skipped, or
    /// re-queued if failed or stopped, so nothing downloads twice. <paramref name="skipped"/> are extras
    /// left out, remembered so the game can offer them later. Throws if aria2 can't start.
    /// </summary>
    public Task<AddResult> AddBatchAsync(
        IReadOnlyList<string> urls,
        Batch batch,
        IReadOnlyList<string>? skipped = null
    ) =>
        Do(async () =>
        {
            var game = _games.Find(g => SameFolder(g.Batch.Folder, batch.Folder))
                ?? new Game(++_nextId, batch);
            var known = Jobs.ToDictionary(j => Links.FileId(j.Url), StringComparer.Ordinal);
            List<Job> fresh = [];
            List<Job> again = [];
            foreach (var (i, url) in urls.Index())
            {
                if (!known.TryGetValue(Links.FileId(url), out var job))
                {
                    fresh.Add(
                        known[Links.FileId(url)] = new(
                            ++_nextId,
                            game,
                            url,
                            Links.GuessName(url, i)
                        )
                    );
                }
                else if (job.State is Failed or Stopped)
                {
                    again.Add(job);
                }
            }
            game.Skipped =
            [
                .. game
                    .Skipped.Union(skipped ?? [], StringComparer.Ordinal)
                    .Except(urls, StringComparer.Ordinal),
            ];
            if (fresh.Count + again.Count > 0)
            {
                _engine ??= await StartEngineAsync();
                if (!_games.Contains(game))
                    _games.Add(game);
                game.Jobs.AddRange(fresh);
                fresh.ForEach(Requeue); // new files in a finished game: extract and the hook run again
                again.ForEach(Requeue);
            }
            var result = new AddResult(
                fresh.Count,
                again.Count,
                urls.Count - fresh.Count - again.Count
            );
            Log.Info($"Add into {game.Batch.Folder}: {result}");
            return result;
        });

    private static bool SameFolder(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.Ordinal
        );

    private static void Requeue(Job job)
    {
        job.State = new Queued();
        job.Retries = 0;
        job.Game.Settled = false;
        job.Game.ExtractStatus = null;
    }

    public Task PauseAllAsync() =>
        OnEngine(async e =>
        {
            await e.Aria2.CallAsync("aria2.pauseAll");
            _paused = true;
        });

    public Task ResumeAllAsync() =>
        OnEngine(async e =>
        {
            await e.Aria2.CallAsync("aria2.unpauseAll");
            _paused = false;
        });

    public Task SetSpeedLimitAsync() =>
        OnEngine(e => e.Aria2.SetSpeedLimitAsync(_settings.SpeedLimitMbps));

    public Task SetConcurrentFilesAsync() =>
        OnEngine(e =>
        {
            e.Slots = _settings.ConcurrentFiles + e.Resolvers.Count;
            return e.Aria2.SetConcurrentFilesAsync(_settings.ConcurrentFiles);
        });

    public Task PauseAsync(int id) =>
        OnEngine(e =>
            Find(id)?.State is Downloading d
                ? e.Aria2.CallAsync("aria2.pause", d.Gid)
                : Task.CompletedTask
        );

    public Task ResumeAsync(int id) =>
        OnEngine(e =>
            Find(id)?.State is Paused p
                ? e.Aria2.CallAsync("aria2.unpause", p.Gid)
                : Task.CompletedTask
        );

    private Task OnEngine(Func<Engine, Task> step) =>
        Do(async () =>
        {
            try
            {
                if (_engine is { } e)
                    await step(e);
            }
            catch (Exception ex) when (Aria2.IsRpcFailure(ex))
            {
                Notice?.Invoke(new Notice(NoticeKind.Error, ex.Message));
            }
        });

    private Job? Find(int id) => Jobs.FirstOrDefault(j => j.Id == id);

    public Task RetryAsync(int id) =>
        Do(async () =>
        {
            if (Find(id) is not { State: Failed or Stopped } job)
                return;
            _engine ??= await StartEngineAsync();
            Requeue(job);
        });

    public Task RetryAllAsync() =>
        Do(async () =>
        {
            var jobs = Jobs.Where(j => j.State is Failed or Stopped).ToList();
            if (jobs.Count == 0)
                return;
            _engine ??= await StartEngineAsync();
            jobs.ForEach(Requeue);
        });

    public Task CancelAllAsync() =>
        Do(async () =>
        {
            foreach (var job in Jobs.Where(j => !j.State.Terminal).ToList())
                await StopAsync(job);
        });

    private async Task StopAsync(Job job)
    {
        if (job.State is InAria2 a && _engine is { } e)
            await DropAsync(e, job, a.Gid);
        job.State = new Stopped("Cancelled");
    }

    public Task ClearFinishedAsync() =>
        Do(() =>
        {
            _games.RemoveAll(g =>
                g.Settled && !g.ExtractPending && g.Jobs.All(j => j.State is Done)
            );
            return Task.CompletedTask;
        });

    /// <summary>With <paramref name="deleteFiles"/>, the downloaded archives and .aria2 files go too; the extracted game never does.</summary>
    public Task RemoveGameAsync(int id, bool deleteFiles) =>
        Do(async () =>
        {
            if (_games.Find(g => g.Id == id) is not { } game)
                return;
            game.Removed = true;
            _games.Remove(game);
            foreach (var job in game.Jobs.Where(j => !j.State.Terminal))
                await StopAsync(job);
            Log.Info(
                $"Removed {game.Batch.Name} ({game.Jobs.Count} file(s)), delete files: {deleteFiles}"
            );
            if (deleteFiles)
                DeleteDownloads(game.Batch.Folder, game.Jobs);
        });

    private static void DeleteDownloads(string folder, IEnumerable<Job> jobs)
    {
        foreach (var name in jobs.SelectMany(j => new[] { j.FileName, j.FileName + ".aria2" }))
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Deleting {name} failed: {e.Message}");
            }
        }
    }

    /// <summary>Takes files out of a game (an extra turned off) and remembers them as skipped so they can be added later.</summary>
    public Task RemoveFilesAsync(int id, IReadOnlyList<string> urls) =>
        Do(async () =>
        {
            if (_games.Find(g => g.Id == id) is not { } game)
                return;
            var drop = urls.ToHashSet(StringComparer.Ordinal);
            var jobs = game.Jobs.Where(j => drop.Contains(j.Url)).ToList();
            foreach (var job in jobs.Where(j => !j.State.Terminal))
                await StopAsync(job);
            game.Jobs.RemoveAll(jobs.Contains);
            game.Skipped = [.. game.Skipped.Union(urls, StringComparer.Ordinal)];
            DeleteDownloads(game.Batch.Folder, jobs);
            Log.Info($"Removed {jobs.Count} file(s) from {game.Batch.Name}");
        });

    public Task UpdateGameAsync(int id, Func<Batch, Batch> change) =>
        OnGame(id, g => g.Batch = change(g.Batch));

    public Task ExtractNowAsync(int id) => OnGame(id, g => ExtractLater(g, runHook: false));

    /// <summary>Queued files start in list order. Files already downloading keep going.</summary>
    public Task DownloadFirstAsync(int id) => OnGame(id, g =>
        {
            _games.Remove(g);
            _games.Insert(0, g);
        });

    public Task RunHookNowAsync(int id) => OnGame(id, g => StartHook(g.Id, g.Batch, "off"));

    private Task OnGame(int id, Action<Game> act) =>
        Do(() =>
        {
            if (_games.Find(g => g.Id == id) is { } game)
                act(game);
            return Task.CompletedTask;
        });
}
