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
}
