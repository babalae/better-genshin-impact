using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ChildSession;

public class CommandLineChildSessionTests
{
    [Fact]
    public void StartChildSession_ShouldForwardExtraArguments()
    {
        var options = CommandLineOptions.Parse(
        [
            "BetterGI.exe",
            "startChildSession",
            "startOneDragon",
            "角色养成一条龙"
        ]);

        Assert.Equal(CommandLineAction.StartChildSession, options.Action);
        Assert.True(options.HasTaskArgs);
        Assert.False(options.ShouldDeferGameStart);
        Assert.Equal(new[] { "startOneDragon", "角色养成一条龙" }, options.ChildSessionExtraArgs);
    }

    [Fact]
    public void StartChildSession_ShouldNotBeConfusedWithPlainStart()
    {
        var options = CommandLineOptions.Parse(["BetterGI.exe", "start"]);

        Assert.Equal(CommandLineAction.Start, options.Action);
        Assert.Empty(options.ChildSessionExtraArgs);
    }

    [Fact]
    public void ChildSessionInstance_ShouldKeepInstanceMetadataAndTaskAction()
    {
        var options = CommandLineOptions.Parse(
        [
            "BetterGI.exe",
            "--instance",
            "childSession",
            "startOneDragon"
        ]);

        Assert.Equal(BetterGiInstanceType.ChildSession, options.InstanceType);
        Assert.Equal(CommandLineAction.StartOneDragon, options.Action);
        Assert.Empty(options.ChildSessionExtraArgs);
    }
}
