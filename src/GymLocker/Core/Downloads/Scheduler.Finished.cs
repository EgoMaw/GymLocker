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
                ExtractLater(game, auto: true);
            else if (failed == 0)
                StartHook(game.Id, game.Batch, "off");
        }
    }

    /// <summary><paramref name="auto"/>: not from Extract now. Checks disk space first and runs the program after.</summary>
    private void ExtractLater(Game game, bool auto)
    {
        game.ExtractPending = true;
        _extracting = _extracting
            .ContinueWith(_ => ExtractAsync(game, auto), TaskScheduler.Default)
            .Unwrap();
    }

    // Off the loop: extraction takes minutes. Game state goes through Ask/Post.
    private async Task ExtractAsync(Game game, bool auto)
    {
        try
        {
            if (Extractor.FindTool() is not { } tool)
                return;
            SetExtracting(game);
            if (await ExtractGameAsync(game, tool, auto) is { } result)
                await ReportExtractedAsync(game, result, runHook: auto);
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

    /// <summary><paramref name="Text"/> goes on the game card, and in the toast when it failed.</summary>
    private sealed record ExtractResult(bool Ok, string Text);

    /// <summary>Null when the game was removed or the app quit.</summary>
    private async Task<ExtractResult?> ExtractGameAsync(Game game, string tool, bool auto)
    {
        var folder = await Ask(() => game.Batch.Folder);
        var sets = Extractor.FirstVolumes(folder);
        if (auto && MissingSpace(folder, sets) is > 0 and var missing)
            return new(
                false,
                $"Not enough disk space to extract. Free up {Format.Bytes(missing)}, then click Extract now."
            );
        try
        {
            var result = await ExtractSetsAsync(game, tool, folder, sets)
                ?? await CheckFilesAsync(game, folder);
            // Only now: a damaged file needs the archives again.
            if (result.Ok && await Ask(() => game.Batch.DeleteAfter && !game.Removed))
                foreach (var set in sets)
                    Extractor.DeleteSet(set);
            return result;
        }
        catch (OperationCanceledException)
        {
            SetExtractStatus(game, "Extraction stopped. Click Extract now to finish.");
            return null;
        }
    }

    // shortcut: ignores files already extracted, so adding an extra later can overestimate; Extract now skips this check.
    private static long MissingSpace(string folder, IReadOnlyList<string> sets) =>
        SysInfo.FreeBytes(folder) is { } free ? sets.Sum(Extractor.SetBytes) - free : 0;

    /// <summary>The failure, or null when every set extracted.</summary>
    private async Task<ExtractResult?> ExtractSetsAsync(
        Game game,
        string tool,
        string folder,
        IReadOnlyList<string> sets
    )
    {
        int fail = 0;
        var second = await Extractor.SecondRepacksAsync(tool, sets, _life.Token);
        foreach (var (i, set) in sets.Index())
        {
            await StopIfGoneAsync(game);
            var prefix = $"Extracting [{i + 1}/{sets.Count}] {Path.GetFileName(set)}";
            SetExtractStatus(game, prefix);
            var name = Extractor.SetName(set);
            var dest = second.Contains(set)
                ? Path.Combine(folder, Md5Check.Subfolder(folder, name) ?? name)
                : folder;
            try
            {
                await Extractor.ExtractAsync(
                    tool,
                    set,
                    dest,
                    pct => SetExtractStatus(game, $"{prefix} · {pct}%"),
                    _life.Token
                );
            }
            catch (IOException e)
            {
                fail++;
                Log.Error($"Extract failed for {Path.GetFileName(set)}", e);
            }
        }
        return fail == 0
            ? null
            : new(
                false,
                $"{fail} archive set(s) failed to extract. You can extract the .rar files by hand."
            );
    }

    private async Task<ExtractResult> CheckFilesAsync(Game game, string folder)
    {
        var listed = Md5Check.Listed(folder);
        List<string> damaged = [];
        foreach (var (i, entry) in listed.Index())
        {
            await StopIfGoneAsync(game);
            var name = Path.GetFileName(entry.Path);
            SetExtractStatus(game, $"Checking files [{i + 1}/{listed.Count}] {name}");
            if (!await Md5Check.MatchesAsync(entry, _life.Token))
                damaged.Add(name);
        }
        if (damaged.Count > 0)
            return new(
                false,
                $"{damaged.Count} damaged file{(damaged.Count == 1 ? "" : "s")}: {string.Join(", ", damaged)}. Click Extract now to try again."
            );
        return new(true, "Extracted, ready to install");
    }

    /// <summary>Throws <see cref="OperationCanceledException"/> when the game was removed or the app is quitting.</summary>
    private async Task StopIfGoneAsync(Game game)
    {
        _life.Token.ThrowIfCancellationRequested();
        if (await Ask(() => game.Removed))
            throw new OperationCanceledException();
    }

    private async Task ReportExtractedAsync(Game game, ExtractResult result, bool runHook)
    {
        var (gone, last) = await Ask(() => (game.Removed, game.Batch));
        Log.Info($"Extraction of {last.Name}: {result.Text}");
        SetExtractStatus(game, result.Text);
        Notice?.Invoke(
            new Notice(
                result.Ok ? NoticeKind.Success : NoticeKind.Error,
                result.Ok ? "Extracted and ready to install." : result.Text,
                game.Id,
                last.Name,
                NoticeActions.OpenFolder
                    | (
                        result.Ok && !runHook && last.Hook is not null
                            ? NoticeActions.Install
                            : NoticeActions.None
                    )
            )
        );
        if (runHook && !gone)
            StartHook(game.Id, last, result.Ok ? "ok" : "failed");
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
