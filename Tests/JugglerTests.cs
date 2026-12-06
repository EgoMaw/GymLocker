using System.Text.Json.Nodes;
using GymLocker.Core;
using GymLocker.Core.Browser;

namespace GymLocker.Tests;

public class JugglerTests
{
    [Fact]
    public void DeletesOnlyProfilesUntouchedForADay()
    {
        var tmp = TestEnv.NewDir();
        var old = Directory
            .CreateDirectory(Path.Combine(tmp, $"{AppInfo.Name}-camoufox-old"))
            .FullName;
        File.WriteAllText(Path.Combine(old, "prefs.js"), "");
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        var live = Directory
            .CreateDirectory(Path.Combine(tmp, $"{AppInfo.Name}-camoufox-live"))
            .FullName;
        var other = Directory.CreateDirectory(Path.Combine(tmp, "someone-else")).FullName;
        Directory.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-2));

        Juggler.DeleteStaleProfiles(tmp);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(live));
        Assert.True(Directory.Exists(other));
    }

    // A camoufox-bin stand-in: says it's ready, then writes canned Juggler messages to fd 4.
    private static string FakeBrowser(string messages) =>
        TestEnv.Script(
            Path.Combine(TestEnv.NewDir(), "camoufox-bin"),
            $"echo 'Juggler listening to the pipe' >&2\nsleep 0.3\n{messages}\nsleep 0.5"
        );

    [LinuxFact]
    public async Task MatchesRepliesSplitAcrossWritesAndSharingOne()
    {
        var exe = FakeBrowser(
            """
            printf '{"id":2,"result":{"v":"two"}}\0{"id":1,"res' >&4
            sleep 0.1
            printf 'ult":{"v":"one"}}\0' >&4
            """
        );
        await using var j = await Juggler.LaunchAsync(exe, CancellationToken.None);

        var one = j.SendAsync("A.one");
        var two = j.SendAsync("A.two");

        Assert.Equal("one", (await one)!["v"]!.GetValue<string>());
        Assert.Equal("two", (await two)!["v"]!.GetValue<string>());
    }

    [LinuxFact]
    public async Task KeepsReadingAfterAMessageItCannotHandle()
    {
        var exe = FakeBrowser(
            """
            printf 'not json\0{"id":"oops"}\0{"method":"E.x","params":{"executionContextId":"id-1"}}\0{"id":1,"result":{}}\0' >&4
            """
        );
        await using var j = await Juggler.LaunchAsync(exe, CancellationToken.None);
        var events = new List<string>();
        // The bug this guards: a handler reading a string id as an int threw and killed the reader.
        j.OnEvent = (method, p, _) =>
        {
            events.Add(method);
            p["executionContextId"]!.GetValue<int>();
        };

        Assert.NotNull(await j.SendAsync("A.one"));
        Assert.Equal(["E.x"], events);
    }

    [LinuxFact]
    public async Task TurnsAnErrorReplyIntoAnException()
    {
        var exe = FakeBrowser("""printf '{"id":1,"error":{"message":"No target"}}\0' >&4""");
        await using var j = await Juggler.LaunchAsync(exe, CancellationToken.None);

        var e = await Assert.ThrowsAsync<JugglerException>(() => j.SendAsync("Page.navigate"));
        Assert.Equal("No target", e.Message);
    }

    [LinuxFact]
    public async Task FailsWaitingCallsWhenTheBrowserExits()
    {
        var exe = TestEnv.Script(
            Path.Combine(TestEnv.NewDir(), "camoufox-bin"),
            "echo 'Juggler listening to the pipe' >&2\nsleep 0.3"
        );
        await using var j = await Juggler.LaunchAsync(exe, CancellationToken.None);

        await Assert.ThrowsAsync<JugglerException>(() => j.SendAsync("A.one", new JsonObject()));
    }
}
