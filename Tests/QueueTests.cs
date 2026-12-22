using GymLocker.Core;
using GymLocker.Core.Downloads;

namespace GymLocker.Tests;

/// <summary>
/// The download list must survive a restart: finished files stay finished, unfinished ones come back
/// stopped (resumable), and a damaged file never crashes the app. Uses TestEnv's throwaway config dir.
/// </summary>
[Collection("queue file")] // one queue.json for the whole run: these must not overlap
public class QueueTests
{
    private static QueueStore.BatchRecord Game(
        string name,
        params (string Id, bool Done)[] files
    ) =>
        new(
            name,
            Path.Combine(TestEnv.Root, name),
            AutoExtract: true,
            DeleteAfter: false,
            Settled: false,
            ExtractStatus: null,
            files
                .Select(f => new QueueStore.JobRecord(
                    $"https://fuckingfast.co/{f.Id}",
                    $"{f.Id}.rar",
                    f.Done,
                    500
                ))
                .ToList()
        );

    /// <summary>
    /// Starts a scheduler on the saved list and returns its first snapshot.
    /// </summary>
    private static async Task<(Scheduler Scheduler, Snapshot First)> StartAsync()
    {
        var first = new TaskCompletionSource<Snapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var scheduler = new Scheduler(new Settings());
        scheduler.Changed += s => first.TrySetResult(s);
        return (scheduler, await first.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RestartKeepsFinishedFilesAndStopsTheRest()
    {
        QueueStore.Save([Game("Hades", ("a", true), ("b", false)), Game("Elden", ("c", false))]);

        var (scheduler, snap) = await StartAsync();
        await scheduler.DisposeAsync();

        Assert.Equal(2, scheduler.RestoredUnfinished);
        Assert.Equal(
            [("a.rar", "Done"), ("b.rar", "Stopped"), ("c.rar", "Stopped")],
            snap.Jobs.Select(j => (j.FileName, j.Status)).OrderBy(x => x.FileName)
        );
        Assert.Equal(2, snap.Games.Count);
    }

    [Fact]
    public async Task ShuttingDownWritesTheSameListBack()
    {
        var saved = new List<QueueStore.BatchRecord> { Game("Hades", ("a", true), ("b", false)) };
        QueueStore.Save(saved);

        var (scheduler, _) = await StartAsync();
        await scheduler.DisposeAsync();

        var reloaded = QueueStore.Load();
        Assert.Equal(
            saved.SelectMany(b => b.Jobs).Select(j => (j.Url, j.FileName, j.Done)),
            reloaded.SelectMany(b => b.Jobs).Select(j => (j.Url, j.FileName, j.Done))
        );
        Assert.Equal(saved[0].Folder, reloaded.Single().Folder);
    }

    [Fact]
    public async Task RemovingAGameDeletesOnlyItsArchivesAndKeepsTheOthers()
    {
        var keep = Game("Hades", ("a", true)) with { Hook = "/bin/true" };
        var gone = Game("Elden", ("c", false));
        Directory.CreateDirectory(gone.Folder);
        foreach (var f in new[] { "c.rar", "c.rar.aria2", "Game.exe" })
            File.WriteAllText(Path.Combine(gone.Folder, f), "x");
        QueueStore.Save([keep, gone]);

        var (scheduler, snap) = await StartAsync();
        var elden = snap.Games.Single(g => g.Batch.Name == "Elden");
        await scheduler.RemoveGameAsync(elden.Id, deleteFiles: true);
        await scheduler.DisposeAsync();

        Assert.Equal(["Game.exe"], Directory.GetFiles(gone.Folder).Select(Path.GetFileName));
        var left = Assert.Single(QueueStore.Load());
        Assert.Equal(("Hades", "/bin/true"), (left.Name, left.Hook));
    }

    [Fact]
    public async Task SkippedExtrasSurviveARestart()
    {
        var extra = "https://fuckingfast.co/x#fg-optional-credits.bin";
        QueueStore.Save([Game("Hades", ("a", true)) with { Skipped = [extra] }]);

        var (scheduler, snap) = await StartAsync();
        await scheduler.DisposeAsync();

        Assert.Equal([extra], snap.Games.Single().Skipped);
        Assert.Equal([extra], QueueStore.Load().Single().Skipped);
    }

    [Fact]
    public async Task TurningAnExtraOffDeletesOnlyItsFilesAndRemembersIt()
    {
        var game = Game("Hades", ("a", true), ("b", true));
        Directory.CreateDirectory(game.Folder);
        foreach (var f in new[] { "a.rar", "b.rar", "b.rar.aria2" })
            File.WriteAllText(Path.Combine(game.Folder, f), "x");
        QueueStore.Save([game]);
        var extra = "https://fuckingfast.co/b";

        var (scheduler, snap) = await StartAsync();
        await scheduler.RemoveFilesAsync(snap.Games.Single().Id, [extra]);
        await scheduler.DisposeAsync();

        Assert.Equal(["a.rar"], Directory.GetFiles(game.Folder).Select(Path.GetFileName));
        var saved = QueueStore.Load().Single();
        Assert.Equal(["a.rar"], saved.Jobs.Select(j => j.FileName));
        Assert.Equal([extra], saved.Skipped);
    }

    [Fact]
    public async Task DownloadFirstPutsTheGameInFrontAndSurvivesARestart()
    {
        QueueStore.Save([
            Game("Hades", ("a", true)),
            Game("Elden", ("b", false)),
            Game("Doom", ("c", false)),
        ]);

        var (scheduler, snap) = await StartAsync();
        await scheduler.DownloadFirstAsync(snap.Games.Single(g => g.Batch.Name == "Doom").Id);
        await scheduler.DisposeAsync();

        Assert.Equal(["Doom", "Hades", "Elden"], QueueStore.Load().Select(b => b.Name));
    }

    [Fact]
    public void ADamagedQueueFileStartsEmptyInsteadOfCrashing()
    {
        Directory.CreateDirectory(AppInfo.ConfigDir);
        File.WriteAllText(QueueStore.FilePath, "{ not json");
        Assert.Empty(QueueStore.Load());
        Assert.Equal("{ not json", File.ReadAllText(QueueStore.FilePath + ".bad"));
    }
}
