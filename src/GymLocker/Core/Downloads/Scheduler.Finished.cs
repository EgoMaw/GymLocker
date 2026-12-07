using GymLocker.Core.Unpack;
using static GymLocker.Core.Downloads.JobState;

namespace GymLocker.Core.Downloads;

public sealed partial class Scheduler
{
    private void SettleGames()
    {
        foreach (var game in _games.Where(g => !g.Settled && g.Jobs.All(j => j.State.Terminal)))
        {
            game.Settled = true;
            var done = game.Jobs.Count(j => j.State is Done);
            var failed = game.Jobs.Count(j => j.State is Failed);
            if (done == 0 || game.Jobs.Any(j => j.State is Stopped))
                continue;
            Log.Info($"Batch {game.Batch.Name} finished: {done} ok, {failed} failed");
            var extract = game.Batch.AutoExtract && Extractor.FindTool() is not null;
            Notice?.Invoke(
                failed == 0 ? NoticeKind.Success : NoticeKind.Info,
                failed == 0
                    ? $"{game.Batch.Name}: all {done} files downloaded{(extract ? ". Extracting now…" : ".")}"
                    : $"{game.Batch.Name}: {done} downloaded, {failed} failed. Retry the failed ones."
            );
            if (extract)
                ExtractLater(game, runHook: failed == 0);
            else if (failed == 0)
                StartHook(game.Batch, "off");
        }
    }

    private void ExtractLater(Game game, bool runHook) =>
        _extracting = _extracting
            .ContinueWith(_ => ExtractAsync(game, runHook), TaskScheduler.Default)
            .Unwrap();

    // Off the loop: extraction takes minutes. Game state goes through Ask/Post.
    private async Task ExtractAsync(Game game, bool runHook)
    {
        if (Extractor.FindTool() is not { } tool)
            return;
        var sets = Extractor.FirstVolumes(game.Batch.Folder);
        int ok = 0;
        int fail = 0;
        foreach (var (i, set) in sets.Index())
        {
            var (removed, batch) = await Ask(() => (game.Removed, game.Batch));
            if (removed)
                return;
            var prefix = $"Extracting [{i + 1}/{sets.Count}] {Path.GetFileName(set)}";
            SetExtractStatus(game, prefix);
            try
            {
                await Extractor.ExtractAsync(
                    tool,
                    set,
                    batch.Folder,
                    pct => SetExtractStatus(game, $"{prefix} · {pct}%"),
                    _life.Token
                );
                ok++;
                if (batch.DeleteAfter)
                    Extractor.DeleteSet(set);
            }
            catch (IOException e)
            {
                fail++;
                Log.Error($"Extract failed for {Path.GetFileName(set)}", e);
            }
        }
        var (gone, last) = await Ask(() => (game.Removed, game.Batch));
        Log.Info($"Extraction of {last.Name}: {ok} ok, {fail} failed");
        SetExtractStatus(
            game,
            fail == 0 ? "Extracted, ready to install" : $"Extracted {ok} set(s), {fail} failed"
        );
        Notice?.Invoke(
            fail == 0 ? NoticeKind.Success : NoticeKind.Error,
            fail == 0
                ? $"{last.Name}: extracted and ready to install."
                : $"{last.Name}: {fail} archive set(s) failed to extract. You can extract the .rar files by hand."
        );
        if (runHook && !gone)
            StartHook(last, fail == 0 ? "ok" : "failed");
    }

    private void SetExtractStatus(Game game, string status) =>
        Post(() =>
        {
            game.ExtractStatus = status;
            return Task.CompletedTask;
        });

    private void StartHook(Batch batch, string unzip)
    {
        if (batch.Hook is { } path)
            Hook.Start(batch, path, unzip, (kind, text) => Notice?.Invoke(kind, text));
    }

    private List<QueueStore.BatchRecord> Records() =>
        [
            .. _games.Select(g => new QueueStore.BatchRecord(
                g.Batch.Name,
                g.Batch.Folder,
                g.Batch.AutoExtract,
                g.Batch.DeleteAfter,
                g.Settled,
                g.ExtractStatus,
                [
                    .. g.Jobs.Select(j => new QueueStore.JobRecord(
                        j.Url,
                        j.FileName,
                        j.State is Done,
                        j.Total
                    )),
                ],
                g.Batch.Hook,
                g.Batch.HookWindow,
                g.Skipped
            )),
        ];

    private void SaveIfChanged()
    {
        var json = QueueStore.Serialize(Records());
        if (json == _savedJson)
            return;
        _savedJson = json;
        QueueStore.Write(json);
    }

    private int Restore()
    {
        foreach (var b in QueueStore.Load())
        {
            var game = new Game(
                ++_nextId,
                new(b.Name, b.Folder, b.AutoExtract, b.DeleteAfter, b.Hook, b.HookWindow)
            )
            {
                Settled = b.Settled,
                ExtractStatus = b.ExtractStatus,
                Skipped = b.Skipped ?? [],
            };
            foreach (var r in b.Jobs)
            {
                game.Jobs.Add(
                    new(++_nextId, game, r.Url, r.FileName)
                    {
                        Total = r.Total,
                        Completed = r.Done ? r.Total : 0,
                        State = r.Done ? new Done() : new Stopped("Stopped"),
                    }
                );
            }
            _games.Add(game);
        }
        var unfinished = Jobs.Count(j => j.State is Stopped);
        if (_games.Count > 0)
            Log.Info($"Restored {Jobs.Count()} file(s), {unfinished} unfinished");
        return unfinished;
    }
}
