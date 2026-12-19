using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

/// <summary>路径追踪初始定位超距与恢复锚点选择回归测试，不启动游戏或截图器。</summary>
public sealed class PathExecutorTooFarRecoveryTests
{
    private static Waypoint CreateTargetWaypoint(double x = 25248.5, double y = 6763.55) => new()
    {
        X = x,
        Y = y
    };

    /// <summary>初始定位已超出 500 像素（如跨区传至地下锚点小地图尚未切层）时，应回退到传送落点而不是污染恢复锚点。</summary>
    [Fact]
    public void ResolveInitialValidPosition_FallsBackToTeleportAnchor_WhenInitialPositionIsTooFar()
    {
        var waypoint = CreateTargetWaypoint();
        var bogusInitial = new Point2f(24840f, 6198f); // 距离约 699 > 500
        var teleportAnchor = new Point2f(25362.6f, 6737.4f); // 距离约 117 <= 500

        var resolved = PathExecutor.ResolveInitialValidPosition(bogusInitial, teleportAnchor, waypoint);

        Assert.Equal(teleportAnchor, resolved);
    }

    /// <summary>初始定位在 500 像素有效范围内时，保留初始定位结果。</summary>
    [Fact]
    public void ResolveInitialValidPosition_UsesInitialPosition_WhenWithinTrackRange()
    {
        var waypoint = CreateTargetWaypoint();
        var validInitial = new Point2f(25360f, 6740f);
        var teleportAnchor = new Point2f(25362.6f, 6737.4f);

        var resolved = PathExecutor.ResolveInitialValidPosition(validInitial, teleportAnchor, waypoint);

        Assert.Equal(validInitial, resolved);
    }

    /// <summary>初始定位和备用锚点均不可用或超距时，返回 default 以触发全局匹配。</summary>
    [Fact]
    public void ResolveInitialValidPosition_ReturnsDefault_WhenBothPositionsAreInvalid()
    {
        var waypoint = CreateTargetWaypoint();
        var bogusInitial = new Point2f(24840f, 6198f);
        var farFallback = new Point2f(24000f, 5000f);

        Assert.Equal(default, PathExecutor.ResolveInitialValidPosition(bogusInitial, farFallback, waypoint));
        Assert.Equal(default, PathExecutor.ResolveInitialValidPosition(default, default, waypoint));
    }

    /// <summary>奇数轮重置优先回到有效锚点，偶数轮（第 20/40 次）切换为全局匹配；若锚点本身超距则直接全局匹配。</summary>
    [Fact]
    public void DecideTooFarRecovery_AlternatesAnchorAndGlobalMatch_AndRejectsPoisonedAnchor()
    {
        var waypoint = CreateTargetWaypoint();
        var validAnchor = new Point2f(25362.6f, 6737.4f);
        var poisonedAnchor = new Point2f(24840f, 6198f);

        var firstReset = PathExecutor.DecideTooFarRecovery(10, validAnchor, waypoint);
        Assert.Equal(PathExecutor.TooFarRecoveryAction.ResetToPosition, firstReset.Action);
        Assert.Equal(validAnchor, firstReset.TargetPosition);

        var secondReset = PathExecutor.DecideTooFarRecovery(20, validAnchor, waypoint);
        Assert.Equal(PathExecutor.TooFarRecoveryAction.ResetGlobal, secondReset.Action);
        Assert.Equal(default, secondReset.TargetPosition);

        var thirdReset = PathExecutor.DecideTooFarRecovery(30, validAnchor, waypoint);
        Assert.Equal(PathExecutor.TooFarRecoveryAction.ResetToPosition, thirdReset.Action);
        Assert.Equal(validAnchor, thirdReset.TargetPosition);

        var poisonedReset = PathExecutor.DecideTooFarRecovery(10, poisonedAnchor, waypoint);
        Assert.Equal(PathExecutor.TooFarRecoveryAction.ResetGlobal, poisonedReset.Action);
        Assert.Equal(default, poisonedReset.TargetPosition);
    }
}
