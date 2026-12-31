using BetterGenshinImpact.GameTask.AutoPathing.Unstuck;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

/// <summary>移动监测的判定规则，按固定间隔提交模拟采样。</summary>
public sealed class MovementMonitorTests
{
    /// <summary>模拟的采样间隔秒数。</summary>
    private const double Step = 0.1;

    /// <summary>目标坐标。</summary>
    private static readonly Point2f Target = new(1000, 0);

    /// <summary>持续提交采样，返回首个非正常结果及其发生的秒数；时间用完仍正常时返回 Normal。</summary>
    private static (MovementState State, double Seconds) Run(MovementMonitor monitor, double seconds, Func<double, Point2f?> position,
        Func<double, MotionStatus>? motion = null, Func<double, bool>? turning = null, double start = 0)
    {
        for (var i = 0; i * Step <= seconds; i++)
        {
            var t = i * Step;
            var p = position(t);
            var state = monitor.Observe(new MovementSample(TimeSpan.FromSeconds(start + t), p, p?.DistanceTo(Target) ?? 0,
                motion?.Invoke(t) ?? MotionStatus.Normal, turning?.Invoke(t) ?? false));
            if (state != MovementState.Normal)
            {
                return (state, t);
            }
        }

        return (MovementState.Normal, seconds);
    }

    /// <summary>正常行走，包括较慢的速度，不触发任何判定。</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(1)]
    public void Walking_IsNormal(double speed)
    {
        Assert.Equal(MovementState.Normal, Run(new MovementMonitor(false), 60, t => new Point2f((float)(t * speed), 0)).State);
    }

    /// <summary>原地不动 5 秒后才算被挡住，坐标有轻微抖动时也一样。</summary>
    [Fact]
    public void Standing_IsBlockedAfterFiveSeconds()
    {
        var (state, seconds) = Run(new MovementMonitor(false), 20, t => new Point2f((float)Math.Sin(t * 20) * 0.4f, 0));
        Assert.Equal(MovementState.Blocked, state);
        Assert.InRange(seconds, 4.9, 5.3);
    }

    /// <summary>贴着墙来回滑动时一直在动，10 秒没有靠近目标算无进展。</summary>
    [Fact]
    public void SlidingAlongWall_IsNoProgressAfterTenSeconds()
    {
        var (state, seconds) = Run(new MovementMonitor(false), 30, t => new Point2f(0, (float)Math.Sin(t) * 5));
        Assert.Equal(MovementState.NoProgress, state);
        Assert.InRange(seconds, 9.9, 10.3);
    }

    /// <summary>识别不到坐标 5 秒算定位丢失，不算卡死；中途识别到一次就重新计时。</summary>
    [Fact]
    public void MissingPosition_IsPositionLost()
    {
        var (state, seconds) = Run(new MovementMonitor(false), 20, _ => null);
        Assert.Equal(MovementState.PositionLost, state);
        Assert.InRange(seconds, 4.9, 5.2);

        var recovering = Run(new MovementMonitor(false), 20, t => (int)(t / Step) % 40 == 0 ? new Point2f((float)t * 5, 0) : null);
        Assert.Equal(MovementState.Normal, recovering.State);
    }

    /// <summary>单次识别失败耗时数秒时，也按实际时间判定定位丢失。</summary>
    [Fact]
    public void SlowFailedRecognition_IsStillPositionLost()
    {
        var monitor = new MovementMonitor(false);
        Assert.Equal(MovementState.Normal, monitor.Observe(new MovementSample(TimeSpan.Zero, null, 0, MotionStatus.Normal, false)));
        Assert.Equal(MovementState.Normal, monitor.Observe(new MovementSample(TimeSpan.FromSeconds(3), null, 0, MotionStatus.Normal, false)));
        Assert.Equal(MovementState.PositionLost, monitor.Observe(new MovementSample(TimeSpan.FromSeconds(6), null, 0, MotionStatus.Normal, false)));
    }

    /// <summary>转向期间不计入“被挡住”，但一直转不动时仍会判定无进展。</summary>
    [Fact]
    public void Turning_DoesNotCountAsBlocked()
    {
        var (state, seconds) = Run(new MovementMonitor(false), 30, _ => new Point2f(0, 0), turning: _ => true);
        Assert.Equal(MovementState.NoProgress, state);
        Assert.InRange(seconds, 9.9, 10.3);
    }

    /// <summary>切人、放技能、开地图造成的长间隔不计入等待。</summary>
    [Fact]
    public void LongGaps_AreNotCounted()
    {
        var monitor = new MovementMonitor(false);
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(MovementState.Normal,
                monitor.Observe(new MovementSample(TimeSpan.FromSeconds(i * 3), new Point2f(0, 0), 1000, MotionStatus.Normal, false)));
        }
    }

    /// <summary>非攀爬路径点短暂攀爬正常，连续 5 秒算意外攀爬。</summary>
    [Fact]
    public void Climbing_OnWalkWaypoint_IsUnexpectedAfterFiveSeconds()
    {
        // 每 6 秒爬 3 秒，同时仍在前进
        var brief = Run(new MovementMonitor(false), 60, t => new Point2f((float)t * 3, 0),
            t => t % 6 < 3 ? MotionStatus.Climb : MotionStatus.Normal);
        Assert.Equal(MovementState.Normal, brief.State);

        var (state, seconds) = Run(new MovementMonitor(false), 20, t => new Point2f((float)t * 3, 0), _ => MotionStatus.Climb);
        Assert.Equal(MovementState.UnexpectedClimb, state);
        Assert.InRange(seconds, 4.9, 5.2);
    }

    /// <summary>攀爬路径点垂直向上爬时平面坐标不变，不触发；停止攀爬后走不动才触发。</summary>
    [Fact]
    public void Climbing_OnClimbWaypoint_OnlyCountsWhenNotClimbing()
    {
        var (state, seconds) = Run(new MovementMonitor(true), 60, _ => new Point2f(0, 0),
            t => t < 30 ? MotionStatus.Climb : MotionStatus.Normal);
        Assert.Equal(MovementState.Blocked, state);
        Assert.InRange(seconds, 34.8, 35.4);
    }

    /// <summary>重置后重新计时。</summary>
    [Fact]
    public void Reset_RestartsTiming()
    {
        var monitor = new MovementMonitor(false);
        Assert.Equal(MovementState.Normal, Run(monitor, 4, _ => new Point2f(0, 0)).State);
        monitor.Reset();
        var (state, seconds) = Run(monitor, 20, _ => new Point2f(0, 0), start: 4.1);
        Assert.Equal(MovementState.Blocked, state);
        Assert.InRange(seconds, 4.9, 5.3);
    }
}
