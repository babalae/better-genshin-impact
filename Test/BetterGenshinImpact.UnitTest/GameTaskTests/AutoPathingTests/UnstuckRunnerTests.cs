using BetterGenshinImpact.GameTask.AutoPathing.Unstuck;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

/// <summary>在二维障碍场景中运行完整的脱困流程，不启动游戏。目标始终在正右方。</summary>
public sealed class UnstuckRunnerTests
{
    /// <summary>路径点坐标。</summary>
    private static readonly Point2f Target = new(50, 0);

    /// <summary>
    /// 二维场景：碰到障碍物就停住，不沿墙滑动，比真实游戏更苛刻。
    /// </summary>
    private sealed class FakeWorld(Point2f start, Func<Point2f, bool> isObstacle) : IUnstuckMover
    {
        /// <summary>每秒行走的距离。</summary>
        private const double Speed = 5;

        /// <summary>角色的真实位置。</summary>
        public Point2f Position { get; private set; } = start;

        /// <summary>朝向，单位度。</summary>
        public float Orientation { get; private set; }

        /// <summary>前进键是否按下。</summary>
        public bool Forward { get; private set; }

        /// <summary>后退键是否按下。</summary>
        public bool Backward { get; private set; }

        /// <summary>按过后退键的次数。</summary>
        public int BackwardTimes { get; private set; }

        /// <summary>跳跃次数。</summary>
        public int JumpTimes { get; private set; }

        /// <summary>下落次数。</summary>
        public int DropTimes { get; private set; }

        /// <summary>是否识别得到坐标。</summary>
        public Func<TimeSpan, bool> CanLocate { get; init; } = _ => true;

        /// <summary>按当前位置决定运动状态。</summary>
        public Func<FakeWorld, MotionStatus> Motion { get; init; } = _ => MotionStatus.Normal;

        /// <summary>按当前位置决定是否在水中。</summary>
        public Func<Point2f, bool> Water { get; init; } = _ => false;

        /// <summary>跳跃时是否移除障碍，用于模拟矮台阶。</summary>
        public bool JumpClearsObstacle { get; init; }

        /// <summary>超过该时间后等待会抛出取消异常。</summary>
        public double CancelAfterSeconds { get; init; } = double.MaxValue;

        /// <inheritdoc />
        public TimeSpan Elapsed { get; private set; }

        /// <inheritdoc />
        public UnstuckSample Observe() => new(CanLocate(Elapsed) ? Position : null, Motion(this), Water(Position),
            Position.DistanceTo(Target) < 2);

        /// <inheritdoc />
        public async Task TurnToAsync(float orientation)
        {
            Orientation = orientation;
            await WaitAsync(500);
        }

        /// <inheritdoc />
        public void Steer(float orientation) => Orientation = orientation;

        /// <inheritdoc />
        public void SetForward(bool pressed) => Forward = pressed;

        /// <inheritdoc />
        public void SetBackward(bool pressed)
        {
            Backward = pressed;
            BackwardTimes += pressed ? 1 : 0;
        }

        /// <inheritdoc />
        public void Jump() => JumpTimes++;

        /// <inheritdoc />
        public void Drop() => DropTimes++;

        /// <inheritdoc />
        public Task WaitAsync(int milliseconds)
        {
            // 以 20 毫秒为单位推进，避免一步穿过较薄的墙
            for (var i = 0; i < milliseconds; i += 20)
            {
                Elapsed += TimeSpan.FromMilliseconds(20);
                if (Elapsed.TotalSeconds > CancelAfterSeconds)
                {
                    throw new OperationCanceledException();
                }

                var direction = (Forward ? 1 : 0) - (Backward ? 1 : 0);
                var radians = Orientation * Math.PI / 180;
                var next = new Point2f((float)(Position.X + Math.Cos(radians) * Speed * 0.02 * direction),
                    (float)(Position.Y + Math.Sin(radians) * Speed * 0.02 * direction));
                if (!isObstacle(next) || (JumpClearsObstacle && JumpTimes > 0))
                {
                    Position = next;
                }
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>运行一次脱困。</summary>
    private static async Task<(UnstuckResult Result, StuckRecord Record)> RunAsync(FakeWorld world, MovementTrail? trail = null,
        bool isClimbWaypoint = false, StuckRecord? record = null)
    {
        record ??= new StuckRecord(world.Position);
        var runner = new UnstuckRunner(world, Target, trail ?? new MovementTrail(), isClimbWaypoint, NullLogger.Instance);
        var result = await runner.RunAsync(world.Position, record);
        Assert.False(world.Forward);
        Assert.False(world.Backward);
        return (result, record);
    }

    /// <summary>以原点前方为圆心的圆形障碍物。</summary>
    private static Func<Point2f, bool> Tree(double radius) => p => p.DistanceTo(new Point2f((float)radius + 0.2f, 0)) < radius;

    /// <summary>原点前方的一堵竖墙。</summary>
    private static Func<Point2f, bool> Wall(double top, double bottom) => p => p.X is > 0.2f and < 1.2f && p.Y > top && p.Y < bottom;

    /// <summary>矮台阶跳过去即可，不需要绕行。</summary>
    [Fact]
    public async Task LowStep_IsJumpedOver()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-100, 100)) { JumpClearsObstacle = true };
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.Equal(UnstuckManeuverKind.JumpForward, record.Winner!.Kind);
    }

    /// <summary>单棵树用近绕绕过。</summary>
    [Fact]
    public async Task Tree_IsPassedByNearDetour()
    {
        var world = new FakeWorld(new Point2f(0, 0), Tree(2));
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.Equal(new UnstuckManeuver(UnstuckManeuverKind.NearDetour, -1), record.Winner);
        Assert.True(world.Position.DistanceTo(Target) <= 47);
    }

    /// <summary>左侧被墙堵住时换右侧绕过。</summary>
    [Fact]
    public async Task WallBlockingLeft_IsPassedOnRight()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-1000, 3));
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.Equal(1, record.Winner!.Side);
    }

    /// <summary>较宽的墙需要远绕，两侧不对称时也能从较近的一侧绕过。</summary>
    [Theory]
    [InlineData(-15, 15)]
    [InlineData(-1000, 15)]
    [InlineData(-15, 1000)]
    public async Task WideWall_IsPassedByFarDetour(double top, double bottom)
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(top, bottom));
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.Equal(UnstuckManeuverKind.FarDetour, record.Winner!.Kind);
    }

    /// <summary>无法绕过时在总时间内失败，并记录下来供重试使用。</summary>
    [Fact]
    public async Task EndlessWall_FailsWithinTotalTime()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-1000, 1000));
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Failed, result);
        Assert.True(record.HasFailed);
        Assert.Null(record.Winner);
        Assert.InRange(world.Elapsed.TotalSeconds, 20, UnstuckOptions.TotalSeconds + 2);
    }

    /// <summary>首次脱困在总时间内能把近绕、远绕的两侧都试到。</summary>
    [Fact]
    public async Task FirstRun_TriesBothSidesWithinTotalTime()
    {
        var (minY, maxY) = (0f, 0f);
        var world = new FakeWorld(new Point2f(0, 0), p =>
        {
            (minY, maxY) = (Math.Min(minY, p.Y), Math.Max(maxY, p.Y));
            return Wall(-1000, 1000)(p);
        });
        Assert.Equal(UnstuckResult.Failed, (await RunAsync(world)).Result);
        Assert.True(minY < -18 && maxY > 18, $"左 {minY}，右 {maxY}，用时 {world.Elapsed.TotalSeconds}");
    }

    /// <summary>上次全部失败后重试：先沿轨迹退回，两侧也都绕到更远的位置，总时间内能全部试到。</summary>
    [Fact]
    public async Task RetryAfterFailure_RetreatsAndTriesBothSides()
    {
        var trail = new MovementTrail();
        for (var x = -40; x <= 0; x++)
        {
            trail.Add(new Point2f(x, 0));
        }

        var (minX, minY, maxY) = (0f, 0f, 0f);
        var world = new FakeWorld(new Point2f(0, 0), p =>
        {
            (minX, minY, maxY) = (Math.Min(minX, p.X), Math.Min(minY, p.Y), Math.Max(maxY, p.Y));
            return Wall(-1000, 1000)(p);
        });
        var (result, _) = await RunAsync(world, trail, record: new StuckRecord(world.Position) { HasFailed = true });
        Assert.Equal(UnstuckResult.Failed, result);
        Assert.True(minX < -12 && minY < -25 && maxY > 25, $"退到 {minX}，左 {minY}，右 {maxY}，用时 {world.Elapsed.TotalSeconds}");
    }

    /// <summary>途中到达路径点立即结束。</summary>
    [Fact]
    public async Task ArrivingDuringUnstuck_StopsImmediately()
    {
        var world = new FakeWorld(new Point2f(45, 0), p => p.X is > 45.2f and < 45.6f && Math.Abs(p.Y) < 1);
        var (result, _) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Arrived, result);
        Assert.True(world.Position.DistanceTo(Target) < 2.1);
    }

    /// <summary>识别不到坐标时不会误报成功，也不会用无效坐标转向。</summary>
    [Fact]
    public async Task MissingPosition_NeverSucceeds()
    {
        var world = new FakeWorld(new Point2f(0, 0), _ => false) { CanLocate = _ => false };
        // 只在到达时结束；这里目标很远，前几个动作内不会到达
        var (result, _) = await RunAsync(world);
        Assert.NotEqual(UnstuckResult.Success, result);
    }

    /// <summary>飞行中不跳跃也不后退，避免收起风之翼。</summary>
    [Fact]
    public async Task Flying_NeverJumpsOrMovesBackward()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-1000, 1000)) { Motion = _ => MotionStatus.Fly };
        await RunAsync(world);
        Assert.Equal(0, world.JumpTimes);
        Assert.Equal(0, world.BackwardTimes);
    }

    /// <summary>意外攀爬先下落，且不再跳跃，避免又贴到墙上。</summary>
    [Fact]
    public async Task UnexpectedClimb_DropsAndDetours()
    {
        // 靠近墙时进入攀爬，按过下落键并离开后恢复
        var world = new FakeWorld(new Point2f(0, 0), Wall(-3, 3))
        {
            Motion = w => w.Position.X is > -0.3f and < 0.3f && Math.Abs(w.Position.Y) < 3 ? MotionStatus.Climb : MotionStatus.Normal
        };
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.True(world.DropTimes > 0);
        Assert.Equal(0, world.JumpTimes);
        Assert.NotEqual(UnstuckManeuverKind.JumpForward, record.Winner!.Kind);
    }

    /// <summary>攀爬路径点重新进入攀爬状态即可继续，不按下落键。</summary>
    [Fact]
    public async Task ClimbWaypoint_SucceedsWhenClimbingResumes()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-1000, 1000))
        {
            Motion = w => w.JumpTimes > 0 ? MotionStatus.Climb : MotionStatus.Normal
        };
        var (result, _) = await RunAsync(world, isClimbWaypoint: true);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.Equal(0, world.DropTimes);
    }

    /// <summary>左侧是水时换到右侧，进过水之后后续动作仍然有效。</summary>
    [Fact]
    public async Task WaterOnLeft_SwitchesToRight()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-1000, 3)) { Water = p => p.Y < -3 };
        var (result, record) = await RunAsync(world);
        Assert.Equal(UnstuckResult.Success, result);
        Assert.Equal(1, record.Winner!.Side);
    }

    /// <summary>取消时抛出异常并松开按键。</summary>
    [Fact]
    public async Task Cancellation_ReleasesKeys()
    {
        var world = new FakeWorld(new Point2f(0, 0), Wall(-1000, 1000)) { CancelAfterSeconds = 6 };
        var runner = new UnstuckRunner(world, Target, new MovementTrail(), false, NullLogger.Instance);
        await Assert.ThrowsAsync<OperationCanceledException>(() => runner.RunAsync(world.Position, new StuckRecord(world.Position)));
        Assert.False(world.Forward);
        Assert.False(world.Backward);
    }

    /// <summary>有成功记录时优先使用该动作；全部失败过时从退回开始并加大绕行距离。</summary>
    [Fact]
    public void Plan_UsesRecord()
    {
        var winner = new UnstuckManeuver(UnstuckManeuverKind.FarDetour, 1);
        var preferred = UnstuckPlanner.Plan(true, new StuckRecord(default) { Winner = winner });
        Assert.Equal(winner, preferred[0]);
        Assert.Equal(6, preferred.Count);

        var retry = UnstuckPlanner.Plan(true, new StuckRecord(default) { HasFailed = true });
        Assert.All(retry, m => Assert.Equal(UnstuckOptions.RetryScale, m.Scale));
        Assert.Equal(UnstuckManeuverKind.Retreat, retry[0].Kind);
    }

    /// <summary>轨迹由近到远给出回退点，轨迹不够长时退到最早的点。</summary>
    [Fact]
    public void Trail_ReturnsPointsFromNearToFar()
    {
        var trail = new MovementTrail();
        for (var x = -40; x <= 0; x++)
        {
            trail.Add(new Point2f(x, 0));
        }

        Assert.Equal([-5f, -10f, -15f], trail.GetRetreatPoints(new Point2f(0, 0)).Select(p => p.X));
        trail.Clear();
        trail.Add(new Point2f(-6, 0));
        trail.Add(new Point2f(0, 0));
        Assert.Equal([-6f], trail.GetRetreatPoints(new Point2f(0, 0)).Select(p => p.X));
    }

    /// <summary>朝向约定与地图追踪一致：向右为 0 度，向下为 90 度。</summary>
    [Fact]
    public void Orientation_MatchesNavigation()
    {
        Assert.Equal(0, UnstuckRunner.GetOrientation(new Point2f(0, 0), new Point2f(1, 0)), 3);
        Assert.Equal(90, UnstuckRunner.GetOrientation(new Point2f(0, 0), new Point2f(0, 1)), 3);
        Assert.Equal(180, UnstuckRunner.GetOrientation(new Point2f(0, 0), new Point2f(-1, 0)), 3);
        Assert.Equal(270, UnstuckRunner.GetOrientation(new Point2f(0, 0), new Point2f(0, -1)), 3);
    }
}
