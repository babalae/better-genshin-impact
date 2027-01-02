using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoPathing.Model;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

/// <summary>纯计算回归，不启动游戏、不发送输入。</summary>
public sealed class PathRotationTests
{
    /// <summary>普通点之间才合并等待。初转只看上一个点和前后两段，目标点仍保留原等待。</summary>
    [Theory]
    [InlineData("path", null, "run", "path", null, "dash", true, true, true)]
    [InlineData("path", null, "walk", "path", null, "run", true, false, true)]
    [InlineData("path", null, "dash", "target", "fight", "run", false, true, true)]
    [InlineData("target", null, "dash", "path", null, "run", false, false, true)]
    [InlineData("path", "fight", "dash", "path", null, "run", false, false, true)]
    [InlineData("path", null, "run", "path", "stop_flying", "fly", false, false, false)]
    public void MovementScope(string type, string? action, string mode, string nextType, string? nextAction,
        string nextMode, bool share, bool turn, bool walk)
    {
        var from = new Waypoint { Type = type, Action = action, MoveMode = mode };
        var to = new Waypoint { Type = nextType, Action = nextAction, MoveMode = nextMode };
        Assert.Equal(new PathMove(share, turn, walk), PathMove.For(from, to));
    }

    /// <summary>起点、非路线调用和重试保留原等待，切人失败不附加等待。</summary>
    [Fact]
    public void SwitchWaitDependsOnActualInput()
    {
        var point = new Waypoint();
        Assert.Equal((100, false), PathMove.For(null, point).SwitchWait(true, Avatar.SwitchInput.None));
        Assert.Equal((100, false), default(PathMove).SwitchWait(true, Avatar.SwitchInput.Resent));
        var move = PathMove.For(point, point);
        Assert.Equal((0, false), move.SwitchWait(false, Avatar.SwitchInput.Switched));
        Assert.Equal((0, false), move.SwitchWait(true, Avatar.SwitchInput.None));
        Assert.Equal((0, true), move.SwitchWait(true, Avatar.SwitchInput.Switched));
        Assert.Equal((60, true), move.SwitchWait(true, Avatar.SwitchInput.Resent));
        Assert.Equal(26, PathMove.RemainingMs(74.5));
        Assert.Equal(0, PathMove.RemainingMs(120));
    }

    /// <summary>首步使用固定比例，超过上限只在站定时用 1200，非标准 DPI 使用原预测。</summary>
    [Theory]
    [InlineData(-48, 1, false, 500)]
    [InlineData(48, 1, true, -500)]
    [InlineData(-150, 1, false, 1200)]
    [InlineData(-150, 1, true, 400)]
    [InlineData(115.2f, 1, true, -1200)]
    [InlineData(115.5f, 1, true, -400)]
    [InlineData(20, 1, false, -208)]
    [InlineData(19, 1, false, -144)]
    [InlineData(-161, 1, false, 400)]
    [InlineData(-48, 1.25, false, 312)]
    [InlineData(4.5, 1, false, 0)]
    [InlineData(5, 1, false, -32)]
    public void FirstStep(float difference, double dpi, bool walking, int expected)
    {
        var turn = new PathRotation(() => true, walking);
        Assert.Equal(expected, turn.Next(difference, dpi, 1));
    }

    /// <summary>首步计入总量，零量帧推进历史，后续不再按 0.096 直接换算。</summary>
    [Fact]
    public void FollowUpCountsTheFirstStepAndZeroFrames()
    {
        var turn = new PathRotation(() => true);
        Assert.Equal(1200, turn.Next(-150, 1, 600));
        Assert.Equal(280, turn.Next(-120, 1, 480));
        Assert.Equal(20, turn.Next(-110, 1, 440));
        var small = new PathRotation(() => true);
        Assert.Equal(-500, small.Next(48, 1, -144));
        Assert.Equal(0, small.Next(48, 1, -144));
        Assert.Equal(0, small.Next(32, 1, -96));
        Assert.Equal(-152, small.Next(20, 1, -40));
    }

    /// <summary>超过十二帧、越过目标或受干扰后都回到原步长。</summary>
    [Fact]
    public void PredictionEndsOnBudgetOrInterruption()
    {
        var turn = new PathRotation(() => true);
        for (var i = 0; i < 12; i++) Assert.NotEqual(101, turn.Next(-100, 1, 101));
        Assert.Equal(101, turn.Next(-100, 1, 101));
        var reverse = new PathRotation(() => true);
        reverse.Next(-90, 1, 270);
        Assert.Equal(-20, reverse.Next(10, 1, -20));
        Assert.Equal(20, reverse.Next(-10, 1, 20));
        Assert.Equal(2, PathRotation.Difference(1, 359));
        Assert.Equal(-2, PathRotation.Difference(359, 1));
    }

    /// <summary>两帧过近不重复输入；目标跳变或中断后必须先重新对准。</summary>
    [Fact]
    public void WalkingUsesOnlyConsecutiveObservations()
    {
        var walk = new PathRotation(() => true, walking: true);
        Assert.Equal(500, walk.NextWalking(355, -48, 1, 144, 0, 10));
        Assert.Equal(0, walk.NextWalking(1, 1, 1, -1, 59, 65));
        Assert.Equal(0, walk.NextWalking(1, -48, 1, 144, 60, 65));
        Assert.Equal(144, walk.NextWalking(15, -48, 1, 144, 120, 130));
        Assert.Equal(0, walk.NextWalking(15, 0, 1, 0, 200, 210));
        Assert.Equal(500, walk.NextWalking(15, -48, 1, 144, 280, 290));
        walk.Interrupt();
        Assert.Equal(144, walk.NextWalking(15, -48, 1, 144, 360, 370));
        Assert.Equal(0, walk.NextWalking(15, 1, 1, -1, 450, 460));
        Assert.Equal(500, walk.NextWalking(15, -48, 1, 144, 520, 530));
        Assert.Equal(144, walk.NextWalking(15, -48, 1, 144, 881, 891));
    }

    /// <summary>赶路发键打断预测，即便此前已经对准，下一帧也不能直接再发大步。</summary>
    [Theory]
    [InlineData(-48, -40, 120)]
    [InlineData(48, 40, -120)]
    [InlineData(0, -48, 144)]
    [InlineData(0, 48, -144)]
    public void InterruptedWalkingUsesOrdinaryStep(float before, float after, int ordinary)
    {
        var walk = new PathRotation(() => true, walking: true);
        walk.NextWalking(90, before, 1, 0, 0, 0);
        walk.Interrupt();
        Assert.Equal(ordinary, walk.NextWalking(90, after, 1, ordinary, 250, 250));
        Assert.Equal(0, walk.NextWalking(90, 0, 1, 0, 350, 350));
        Assert.Equal(500, walk.NextWalking(90, -48, 1, 144, 450, 450));
    }

    /// <summary>低置信、非数和过期画面不做转向预测。</summary>
    [Fact]
    public void RequiresReliableFrame()
    {
        Assert.True(PathRotation.IsReliable(145, 0.2f, 100));
        Assert.False(PathRotation.IsReliable(145, 0.199f, 50));
        Assert.False(PathRotation.IsReliable(float.NaN, 0.8f, 50));
        Assert.False(PathRotation.IsReliable(145, float.NaN, 50));
        Assert.False(PathRotation.IsReliable(145, 0.8f, 101));
    }
}
