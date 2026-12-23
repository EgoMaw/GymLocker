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
    private const string WorldMd5 = "7d793037a0760186574b0282f2f435e7";

    /// <summary>A downloaded game with one archive. The list also names an extra that was left out.</summary>
    private static string SaveGame(string binContent, long rarBytes = 1) =>
        SaveArchives(
            $"""
            mkdir -p "$5/MD5"
            printf hello > "$5/fg-01.bin"
            printf '{binContent}' > "$5/fg-02.bin"
            printf '; comment\r\n{HelloMd5} *..\\fg-01.bin\r\n{HelloMd5} *..\\fg-02.bin\r\n{HelloMd5} *..\\fg-optional.bin\r\n' > "$5/MD5/fitgirl-bins.md5"
            """,
            rarBytes,
            "a.rar"
        );

    private static string SaveArchives(string unrar, long rarBytes, params string[] archives)
    {
        var tools = TestEnv.NewDir();
        TestEnv.Script(Path.Combine(tools, "unrar"), unrar);
        Environment.SetEnvironmentVariable(
            "PATH",
            tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")
        );

        var folder = TestEnv.NewDir();
        foreach (var archive in archives)
        {
            using var rar = File.Create(Path.Combine(folder, archive));
            rar.SetLength(rarBytes); // sparse: takes no real space
        }
        QueueStore.Save([
            new(
                "Hades",
                folder,
                AutoExtract: true,
                DeleteAfter: true,
                Settled: false,
                ExtractStatus: null,
                [
                    .. archives.Select(a => new QueueStore.JobRecord(
                        $"https://fuckingfast.co/{a}",
                        a,
                        true,
                        1
                    )),
                ]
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

    [LinuxFact]
    public async Task ASecondGameGoesIntoTheFolderTheListNames()
    {
        var folder = SaveArchives(
            $"""
            [ "$1" = lb ] && echo fg-01.bin && exit
            case "$4" in
            *ZERO*) printf world > "$5/fg-01.bin" ;;
            *)
                printf hello > "$5/fg-01.bin"
                mkdir -p "$5/MD5"
                printf '{WorldMd5} *..\\ACE COMBAT ZERO - THE BELKAN WAR\\fg-01.bin\r\n{HelloMd5} *..\\fg-01.bin\r\n' > "$5/MD5/fitgirl-bins.md5"
                ;;
            esac
            """,
            1,
            "ACE_COMBAT_8_--_site_--_.part01.rar",
            "ACE_COMBAT_ZERO_--_site_--_.rar"
        );
        await using var scheduler = new Scheduler(new Settings());

        await WaitForStatusAsync(scheduler, "Extracted, ready to install");

        Assert.Equal("hello", File.ReadAllText(Path.Combine(folder, "fg-01.bin")));
        Assert.Equal(
            "world",
            File.ReadAllText(Path.Combine(folder, "ACE COMBAT ZERO - THE BELKAN WAR", "fg-01.bin"))
        );
        Assert.Empty(Directory.GetFiles(folder, "*.rar"));
    }

    [LinuxFact]
    public async Task ADamagedAddOnIsFoundThroughItsOwnList()
    {
        var folder = SaveArchives(
            $"""
            [ "$1" = lb ] && echo fg-01.bin && exit
            case "$4" in
            *Videos*) printf broken > "$5/fg-01.bin" ;;
            *) printf hello > "$5/fg-01.bin" ;;
            esac
            mkdir -p "$5/MD5"
            printf '{HelloMd5} *..\\fg-01.bin\r\n' > "$5/MD5/fitgirl-bins.md5"
            """,
            1,
            "Game_--_site_--_.rar",
            "Game_4K_Videos_--_site_--_.rar"
        );
        await using var scheduler = new Scheduler(new Settings());

        var game = await WaitForStatusAsync(scheduler, "damaged");

        Assert.Equal(
            "1 damaged file: fg-01.bin. Click Extract now to try again.",
            game.ExtractStatus
        );
        Assert.Equal("hello", File.ReadAllText(Path.Combine(folder, "fg-01.bin")));
        Assert.True(File.Exists(Path.Combine(folder, "Game 4K Videos", "fg-01.bin")));
    }
}
