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
            if (done + failed == 0 || game.Jobs.Any(j => j.State is Stopped))
                continue;
            Log.Info($"Batch {game.Batch.Name} finished: {done} ok, {failed} failed");
            // Not with failed parts: their set can't extract, and the retry extracts everything anyway.
            var extract = failed == 0 && game.Batch.AutoExtract && Extractor.FindTool() is not null;
            Notice?.Invoke(
                new Notice(
                    failed == 0 ? NoticeKind.Success
                        : done == 0 ? NoticeKind.Error
                        : NoticeKind.Info,
                    failed == 0
                        ? $"All {done} files downloaded{(extract ? ". Extracting now…" : ".")}"
                        : $"{done} downloaded, {failed} failed. Retry the failed ones.",
                    game.Id,
                    game.Batch.Name,
                    failed == 0 ? NoticeActions.None : NoticeActions.Retry
                )
            );
            if (extract)
                ExtractLater(game, runHook: true);
            else if (failed == 0)
                StartHook(game.Id, game.Batch, "off");
        }
    }

    private void ExtractLater(Game game, bool runHook)
    {
        game.ExtractPending = true;
        _extracting = _extracting
            .ContinueWith(_ => ExtractAsync(game, runHook), TaskScheduler.Default)
            .Unwrap();
    }

    // Off the loop: extraction takes minutes. Game state goes through Ask/Post.
    private async Task ExtractAsync(Game game, bool runHook)
    {
        try
        {
            if (Extractor.FindTool() is not { } tool)
                return;
            SetExtracting(game);
            if (await ExtractSetsAsync(game, tool) is { } result)
                await ReportExtractedAsync(game, result.Ok, result.Fail, runHook);
        }
        finally
        {
            Post(() =>
            {
                game.ExtractPending = false;
                _extractingGame = null;
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>Set counts, or null when the game was removed or the app quit.</summary>
    private async Task<(int Ok, int Fail)?> ExtractSetsAsync(Game game, string tool)
    {
        var sets = Extractor.FirstVolumes(game.Batch.Folder);
        int ok = 0;
        int fail = 0;
        foreach (var (i, set) in sets.Index())
        {
            var (removed, batch) = await Ask(() => (game.Removed, game.Batch));
            if (removed)
                return null;
            var prefix = $"Extracting [{i + 1}/{sets.Count}] {Path.GetFileName(set)}";
            SetExtractStatus(game, prefix);
            try
            {
                // Also stops games queued behind the one that was extracting at shutdown.
                _life.Token.ThrowIfCancellationRequested();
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
            catch (OperationCanceledException)
            {
                SetExtractStatus(game, "Extraction stopped. Click Extract now to finish.");
                return null;
            }
            catch (IOException e)
            {
                fail++;
                Log.Error($"Extract failed for {Path.GetFileName(set)}", e);
            }
        }
        return (ok, fail);
    }

    private async Task ReportExtractedAsync(Game game, int ok, int fail, bool runHook)
    {
        var (gone, last) = await Ask(() => (game.Removed, game.Batch));
        Log.Info($"Extraction of {last.Name}: {ok} ok, {fail} failed");
        SetExtractStatus(
            game,
            fail == 0 ? "Extracted, ready to install" : $"Extracted {ok} set(s), {fail} failed"
        );
        Notice?.Invoke(
            new Notice(
                fail == 0 ? NoticeKind.Success : NoticeKind.Error,
                fail == 0
                    ? "Extracted and ready to install."
                    : $"{fail} archive set(s) failed to extract. You can extract the .rar files by hand.",
                game.Id,
                last.Name,
                NoticeActions.OpenFolder
                    | (
                        fail == 0 && !runHook && last.Hook is not null
                            ? NoticeActions.Install
                            : NoticeActions.None
                    )
            )
        );
        if (runHook && !gone)
            StartHook(game.Id, last, fail == 0 ? "ok" : "failed");
    }

    private void SetExtractStatus(Game game, string status) =>
        Post(() =>
        {
            game.ExtractStatus = status;
            return Task.CompletedTask;
        });

    private void SetExtracting(Game? game) =>
        Post(() =>
        {
            _extractingGame = game;
            return Task.CompletedTask;
        });

    private void StartHook(int id, Batch batch, string unzip)
    {
        if (batch.Hook is { } path)
            Hook.Start(batch, path, unzip, (kind, text) =>
                Notice?.Invoke(new Notice(kind, text, id, batch.Name))
            );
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
