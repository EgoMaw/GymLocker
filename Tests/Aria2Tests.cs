using System.Text.Json.Nodes;
using GymLocker.Core.Downloads;

namespace GymLocker.Tests;

public class Aria2Tests
{
    [Fact]
    public void AFaultInTheMulticallReplyOnlyBlanksThatDownload()
    {
        // Shape of a real aria2 system.multicall reply: [result] per success, {code, message} per fault.
        var reply = JsonNode
            .Parse(
                """
                [
                  [{"status":"active","totalLength":"500","completedLength":"120","downloadSpeed":"30"}],
                  {"code":1,"message":"GID 0000000000000001 is not found"},
                  [{"status":"error","totalLength":"500","completedLength":"0","downloadSpeed":"0","errorMessage":"Invalid range header"}]
                ]
                """
            )!
            .AsArray();

        var statuses = Aria2.ParseMulticall(reply);

        Assert.Equal(3, statuses.Length);
        Assert.Equal(new Aria2Status("active", 500, 120, 30, null), statuses[0]);
        Assert.Null(statuses[1]);
        Assert.Equal("Invalid range header", statuses[2]?.Error);
    }
}
