using GymLocker.Core;
using GymLocker.Core.Downloads;

namespace GymLocker.Tests;

/// <summary>
/// What happens to a game once its files are in: extract, check, delete the archives. A stand-in
/// unrar on PATH unpacks two files and the repack's MD5 list.
/// </summary>
[Collection("queue file")]
public class AfterDownloadTests
{
    private const string HelloMd5 = "5d41402abc4b2a76b9719d911017c592";

    /// <summary>A downloaded game with one archive. The list also names an extra that was left out.</summary>
    private static string SaveGame(string binContent, long rarBytes = 1)
    {
        var tools = TestEnv.NewDir();
        TestEnv.Script(
            Path.Combine(tools, "unrar"),
            $"""
            mkdir -p "$5/MD5"
            printf hello > "$5/fg-01.bin"
            printf '{binContent}' > "$5/fg-02.bin"
            printf '; comment\r\n{HelloMd5} *..\\fg-01.bin\r\n{HelloMd5} *..\\fg-02.bin\r\n{HelloMd5} *..\\fg-optional.bin\r\n' > "$5/MD5/fitgirl-bins.md5"
            """
        );
        Environment.SetEnvironmentVariable(
            "PATH",
            tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")
        );

        var folder = TestEnv.NewDir();
        using (var rar = File.Create(Path.Combine(folder, "a.rar")))
            rar.SetLength(rarBytes); // sparse: takes no real space
        QueueStore.Save([
            new(
                "Hades",
                folder,
                AutoExtract: true,
                DeleteAfter: true,
                Settled: false,
                ExtractStatus: null,
                [new("https://fuckingfast.co/a", "a.rar", true, 1)]
            ),
        ]);
        return folder;
    }

    private static async Task<GameView> WaitForStatusAsync(Scheduler scheduler, string text)
    {
        var found = new TaskCompletionSource<GameView>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        void OnChanged(Snapshot s)
        {
            if (s.Games[0].ExtractStatus?.Contains(text, StringComparison.Ordinal) == true)
                found.TrySetResult(s.Games[0]);
        }
        scheduler.Changed += OnChanged;
        try
        {
            return await found.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            scheduler.Changed -= OnChanged;
        }
    }

    [LinuxFact]
    public async Task GoodFilesPassTheCheckAndTheArchivesGo()
    {
        var folder = SaveGame("hello");
        await using var scheduler = new Scheduler(new Settings());

        await WaitForStatusAsync(scheduler, "Extracted, ready to install");

        Assert.False(File.Exists(Path.Combine(folder, "a.rar")));
    }

    [LinuxFact]
    public async Task ADamagedFileIsNamedAndTheArchivesStay()
    {
        var folder = SaveGame("broken");
        await using var scheduler = new Scheduler(new Settings());

        var game = await WaitForStatusAsync(scheduler, "damaged");

        Assert.Equal(
            "1 damaged file: fg-02.bin. Click Extract now to try again.",
            game.ExtractStatus
        );
        Assert.True(File.Exists(Path.Combine(folder, "a.rar")));
    }

    [LinuxFact]
    public async Task AFullDiskStopsTheAutomaticExtractButNotExtractNow()
    {
        var folder = SaveGame("hello", rarBytes: 8L << 40);
        await using var scheduler = new Scheduler(new Settings());

        var game = await WaitForStatusAsync(scheduler, "Not enough disk space");
        Assert.False(File.Exists(Path.Combine(folder, "fg-01.bin")));

        await scheduler.ExtractNowAsync(game.Id);
        await WaitForStatusAsync(scheduler, "Extracted, ready to install");
    }
}
