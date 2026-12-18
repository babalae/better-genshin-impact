using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Common.Job;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

/// <summary>停滞时应切换移动轴，避免继续顶着障碍物。</summary>
public sealed class PickupDetourTests
{
    /// <summary>首例来自曚云神社机关旁的实测光柱，其余覆盖镜像、远处和纵向受阻。</summary>
    [Theory]
    [InlineData(-570, 36, GIActions.MoveBackward)]
    [InlineData(570, 36, GIActions.MoveBackward)]
    [InlineData(400, 200, GIActions.MoveForward)]
    [InlineData(-60, 210, GIActions.MoveLeft)]
    [InlineData(60, -210, GIActions.MoveRight)]
    public void Stalled_ChangesMovementAxis(double dx, double dy, GIActions expected)
    {
        Assert.Equal(expected, ScanPickTask.GetDetour(dx, dy).Direction);
    }

    /// <summary>回放瀑布旁两侧光柱交替出现的坐标，并排除微调、同侧续跟及远处目标。</summary>
    [Theory]
    [InlineData(-1, -199.5, 96, 247.5, 62, true)]
    [InlineData(1, 187, 62, -264.5, 94, true)]
    [InlineData(-1, -100, 40, 110, 40, false)]
    [InlineData(1, 180, 60, 280, 50, false)]
    [InlineData(-1, -500, 96, 260, 40, false)]
    [InlineData(-1, -199, 96, 100, 300, false)]
    public void TargetChange_ProbesOnlyWhenCloseAndReversing(int side, double x, double y, double nextX, double nextY, bool expected)
    {
        Assert.Equal(expected, ScanPickTask.ShouldProbeBeforeReversal(side, x, y, nextX, nextY));
    }
}
