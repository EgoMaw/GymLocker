using GymLocker.Core.Downloads;
using GymLocker.Core.Unpack;

namespace GymLocker.Tests;

public class HookTests
{
    private static async Task<(NoticeKind Kind, string Text)> RunAsync(string script, Batch batch)
    {
        var done = new TaskCompletionSource<(NoticeKind, string)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        Hook.Start(batch, script, "ok", (k, t) => done.TrySetResult((k, t)));
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [LinuxFact]
    public async Task HookGetsTheGameFolderNameAndUnzipResult()
    {
        var dir = TestEnv.NewDir();
        var out_ = Path.Combine(dir, "out");
        var script = TestEnv.Script(
            Path.Combine(dir, "hook.sh"),
            $"echo \"$1|$2|$GYMLOCKER_NAME|$GYMLOCKER_UNZIP|$PWD\" > '{out_}'"
        );

        var (kind, _) = await RunAsync(script, new Batch("My Game", dir, true, false));

        Assert.Equal(NoticeKind.Success, kind);
        Assert.Equal($"{dir}|My Game|My Game|ok|{dir}", File.ReadAllText(out_).Trim());
    }

    [LinuxFact]
    public async Task AFailingHookIsReportedWithItsExitCode()
    {
        var dir = TestEnv.NewDir();
        var script = TestEnv.Script(Path.Combine(dir, "hook.sh"), "exit 3");

        var (kind, text) = await RunAsync(script, new Batch("X", dir, true, false));

        Assert.Equal(NoticeKind.Error, kind);
        Assert.Contains("exit code 3", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingHookIsReportedInsteadOfThrowing()
    {
        var dir = TestEnv.NewDir();

        var (kind, _) = await RunAsync(Path.Combine(dir, "nope"), new Batch("X", dir, true, false));

        Assert.Equal(NoticeKind.Error, kind);
    }
}
