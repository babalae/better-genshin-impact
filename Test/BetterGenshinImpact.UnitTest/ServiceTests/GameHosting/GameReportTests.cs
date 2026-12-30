using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.GameHosting;

namespace BetterGenshinImpact.UnitTest.ServiceTests.GameHosting;

/// <summary>进程上报的多个标记归纳为界面使用的六种状态。</summary>
public class GameReportTests
{
    /// <summary>重新打开时即使还留有失去连接的标记，也显示正在打开；任务先于游戏开始时显示正在做任务。</summary>
    [Fact]
    public void GetState_ShouldFollowPriority()
    {
        var activity = new GameActivity(ActivityKind.Run, "run", "计划", false);
        Assert.Equal(GameState.Closed, GameReport.Closed.GetState());
        Assert.Equal(GameState.Closed, (GameReport.Closed with { Error = "失败" }).GetState());
        Assert.Equal(GameState.Opening, (GameReport.Closed with { IsStarting = true, IsLost = true, Activity = activity }).GetState());
        Assert.Equal(GameState.NeedsLogin, (GameReport.Closed with { IsStarting = true, NeedsLogin = true }).GetState());
        Assert.Equal(GameState.Ready, (GameReport.Closed with { IsRunning = true }).GetState());
        Assert.Equal(GameState.Busy, (GameReport.Closed with { Activity = activity }).GetState());
        Assert.Equal(GameState.Lost, (GameReport.Closed with { IsLost = true, Interrupted = activity }).GetState());
    }
}
