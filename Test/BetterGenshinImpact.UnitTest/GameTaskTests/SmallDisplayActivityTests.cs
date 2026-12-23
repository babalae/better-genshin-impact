using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Service.SmallDisplay;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

/// <summary>验证小屏幕根据实际任务状态选择画面。</summary>
public sealed class SmallDisplayActivityTests
{
    /// <summary>准备阶段保持待机，进入执行后显示伐木画面，停止清理完成后回到待机。</summary>
    [Fact]
    public void SoloDisplayFollowsRunningAndCleanup()
    {
        var display = new SmallDisplayActivity();
        var runId = Guid.NewGuid();

        display.UpdateSolo(Snapshot(SoloTaskRunState.Starting, 1, runId), "自动伐木");
        Assert.Null(display.Snapshot());

        display.UpdateSolo(Snapshot(SoloTaskRunState.Running, 2, runId), "自动伐木");
        var running = Assert.IsType<SmallDisplayWork>(display.Snapshot());
        Assert.Equal("wood", running.ActionId);
        Assert.Equal("自动伐木", running.Title);

        display.UpdateSolo(Snapshot(SoloTaskRunState.Stopping, 3, runId), "自动伐木");
        Assert.Same(running, display.Snapshot());

        display.UpdateSolo(SoloTaskStatusSnapshot.Idle(version: 4), null);
        display.UpdateSolo(Snapshot(SoloTaskRunState.Running, 2, runId), "自动伐木");
        Assert.Null(display.Snapshot());
    }

    /// <summary>路线按资源路径选择动画，嵌套任务完成后恢复调度器项目。</summary>
    [Fact]
    public void NestedTaskRestoresScheduledRoute()
    {
        var display = new SmallDisplayActivity();
        using (display.Begin(null, "路线 003.json", "配置组", "Pathing", "璃月/挖矿"))
        {
            var route = Assert.IsType<SmallDisplayWork>(display.Snapshot());
            Assert.Equal("mine", route.ActionId);
            Assert.Equal("路线 003.json", route.Title);

            using (display.Begin("auto_fishing", "全自动钓鱼", "任务计划"))
            {
                Assert.Equal("auto-fishing", display.Snapshot()?.ActionId);
            }

            Assert.Same(route, display.Snapshot());
        }

        Assert.Null(display.Snapshot());
    }

    /// <summary>构造同一独立任务的各阶段快照。</summary>
    private static SoloTaskStatusSnapshot Snapshot(SoloTaskRunState state, long version, Guid runId) => new()
    {
        State = state,
        Version = version,
        RunId = runId,
        TaskId = "auto_wood"
    };
}
