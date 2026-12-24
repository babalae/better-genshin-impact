using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

public class MarkerRouteTrackingTests
{
    private static MapTarget Target(double distance, string kind = Star) =>
        new(kind, 168 + (int)distance, 125, 20, 22, .97)
        {
            Tracking = true, Distance = distance, Angle = 0,
            Wave = new Ripple(168 + (int)distance, 125, 23, .96, distance, 0)
        };

    [Fact]
    public void WaitForPaimonWithoutInputThenReacquire()
    {
        var node = RouteNode("walk");
        node.Step(0, "主界面", [], 0, 1, 1);
        Assert.True(node.Step(360, "主界面", [Target(60)], 0, 1, 1).HoldW);
        foreach (var now in new[] { 500, 10000, 30499 })
        {
            var wait = node.Step(now, "其他", [], null, null, 1);
            Assert.False(wait.Finished);
            Assert.False(wait.HoldW);
            Assert.Null(wait.TapKey);
            Assert.Equal(0, wait.MouseDx);
        }
        Assert.False(node.Step(30500, "主界面", [], 0, 1, 1).HoldW);
        Assert.False(node.Step(30900, "主界面", [], 0, 1, 1).Finished);
        Assert.True(node.Step(31800, "主界面", [Target(50)], 0, 1, 1).HoldW);
    }

    [Fact]
    public void PaimonTimeoutAndManualStopAreNotArrivals()
    {
        var node = RouteNode("walk");
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(600, "其他", [], null, null, 1);
        var cancel = node.Stop("手动中止");
        Assert.True(cancel.Finished);
        Assert.False(cancel.Arrived);
        var timeout = node.Step(30600, "其他", [], null, null, 1);
        Assert.True(timeout.Finished);
        Assert.False(timeout.Arrived);
        Assert.Equal("等待主界面恢复超时", timeout.State);
    }


    [Fact]
    public void StatueNeverCompletesAStarNode()
    {
        var stopped = RouteNode("walk").Step(300, "主界面", [Target(2, Statue)], 0, 1, 1);
        Assert.True(stopped.Finished);
        Assert.False(stopped.Arrived);
        Assert.Equal("追踪目标类型不符", stopped.State);
    }

    [Fact]
    public void UnconfirmedStarsPreserveLockedBearingWithoutExtendingInertia()
    {
        var node = RouteNode("run");
        Assert.True(node.Step(300, "主界面", [Target(22)], 0, 1, 1).HoldSprint);
        var old = Target(23) with { Angle = 20, Wave = null, Tracking = false };
        var other = Target(16) with { Angle = 340, Wave = null, Tracking = false };
        foreach (var now in new[] { 500, 1000, 2799 })
        {
            var move = node.Step(now, "主界面", now == 1000 ? [old] : [old, other], 0, 1, 1);
            Assert.True(move.HoldW);
            Assert.False(move.HoldSprint);
            Assert.Equal(0d, move.Bearing);
            Assert.Equal(22d, move.Distance);
            Assert.Equal(0, move.MouseDx);
        }

        var wait = node.Step(2800, "主界面", [old, other], 0, 1, 1);
        Assert.False(wait.HoldW || wait.HoldSprint || wait.Finished);
        Assert.Equal("停车等待目标恢复", wait.State);
        var restored = node.Step(3000, "主界面", [other, Target(14)], 0, 1, 1);
        Assert.True(restored.HoldW && restored.HoldSprint);
        Assert.Equal(14d, restored.Distance);
    }

    private static SingleNodeNavigator RouteNode(string mode, string type = "path")
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, type == "target"));
        node.Step(0, "主界面", [], 0, 1, 1);
        return node;
    }

    [Theory]
    [InlineData("walk", false, false, false)]
    [InlineData("swim", false, false, false)]
    [InlineData("run", true, false, false)]
    [InlineData("dash", false, true, false)]
    [InlineData("jump", false, false, true)]
    [InlineData("fly", false, false, true)]
    public void MovementRequiresLockedTargetAndStopsBeforeAdjustment(string mode, bool sprint, bool dash, bool jump)
    {
        var node = RouteNode(mode);
        var turn = node.Step(300, "主界面", [Target(40)], 120, 1, 1);
        Assert.False(turn.HoldW || turn.HoldSprint || turn.Dash || turn.Jump);
        var moving = node.Step(500, "主界面", [Target(38)], 0, 1, 1);
        Assert.True(moving.HoldW);
        Assert.Equal((sprint, dash, jump), (moving.HoldSprint, moving.Dash, moving.Jump));
        var hidden = node.Step(600, "其他", [], null, null, 1);
        Assert.False(hidden.HoldW || hidden.HoldSprint || hidden.Dash || hidden.Jump);
        node.Step(800, "主界面", [], 0, 1, 1);
        var near = node.Step(1200, "主界面", [Target(7)], 90, 1, 1, flying: mode == "fly");
        Assert.Equal('A', near.TapKey);
        Assert.Equal(1025, near.TapMs);
        Assert.False(near.HoldW || near.HoldSprint || near.Dash || near.Jump);
        Assert.Equal(0, near.MouseDx);
    }

    [Fact]
    public void TimeoutUses240SecondsOfActiveNavigationAndResetsPerLeg()
    {
        var node = RouteNode("swim");
        Assert.True(node.Step(200000, "主界面", [Target(50)], 0, 1, 1).HoldW);
        node.Step(210000, "其他", [], null, null, 1);
        node.Step(230000, "主界面", [], 0, 1, 1);
        Assert.False(node.Step(259999, "主界面", [Target(50)], 0, 1, 1).Finished);
        var timeout = node.Step(260000, "主界面", [Target(50)], 0, 1, 1);
        Assert.True(timeout.Finished);
        Assert.False(timeout.Arrived || timeout.HoldW);
        Assert.Contains("240", timeout.State);
        Assert.False(RouteNode("jump").Step(300, "主界面", [Target(50)], 0, 1, 1).Finished);
    }

    [Fact]
    public void RepeatedInputsRespectPathingIntervalsAndAirborneStatus()
    {
        var dash = RouteNode("dash");
        var jump = RouteNode("jump");
        var fly = RouteNode("fly");
        NodeCommand Advance(SingleNodeNavigator node, int ms, bool flying = false) =>
            node.Step(ms, "主界面", [Target(50)], 0, 1, 1, flying: flying);
        Assert.True(Advance(dash, 300).Dash);
        Assert.False(Advance(dash, 1299).Dash);
        Assert.True(Advance(dash, 1301).Dash);
        Assert.True(Advance(jump, 300).Jump);
        Assert.False(Advance(jump, 499).Jump);
        Assert.True(Advance(jump, 500).Jump);
        Assert.True(Advance(fly, 300).Jump);
        Assert.False(Advance(fly, 580).Jump);
        Assert.False(Advance(fly, 610, true).Jump);
        Assert.True(Advance(fly, 950).Jump);
    }

    [Theory]
    [InlineData("path", 2.4, false)]
    [InlineData("path", 2.3, true)]
    [InlineData("path", 1.2, true)]
    [InlineData("path", 1, true)]
    [InlineData("target", 1, false)]
    [InlineData("target", 0.6, false)]
    [InlineData("target", 0, true)]
    public void ArrivalUsesImageCoordinatesAndStrictPathingThresholds(string type, double pixels, bool arrived)
    {
        var node = RouteNode("walk", type);
        Assert.Equal(20, node.ToMapDistance(6), 6);
        var command = node.Step(300, "主界面", [Target(pixels)], 0, 1, 1);
        Assert.Equal(arrived, command.Arrived);
        Assert.Equal(arrived, command.Finished);
        Assert.Equal(!arrived, command.TapKey.HasValue);
    }

    [Theory]
    [InlineData(60, 36, 1)]
    [InlineData(60, 72, 2)]
    [InlineData(40, 72, 3)]
    [InlineData(50, 90, 1)]
    [InlineData(40, 57, 1)]
    [InlineData(10, 18, 1)]
    public void ScaleIsCheckedOnlyAtStartAndNeverFromClippedOrAmbiguousIcons(double length, double pixels, int scale)
    {
        var leg = new MarkerMovement("run", false, length);
        var node = new SingleNodeNavigator(0, leg);
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(300, "主界面", [Target(pixels)], 0, 1, 1);
        Assert.Equal(scale, node.LayerScale);
        Assert.Equal(20, node.ToMapDistance(6 * scale), 6);
        node.Step(600, "其他", [], null, null, 1);
        node.Step(900, "主界面", [], 0, 1, 1);
        node.Step(1300, "主界面", [Target(48)], 0, 1, 1);
        Assert.Equal(scale, node.LayerScale);
    }

    [Fact]
    public void OcclusionDoesNotRestartSprintOrActOnStaleData()
    {
        var node = RouteNode("run");
        Assert.True(node.Step(300, "主界面", [Target(15)], 0, 1, 1).HoldSprint);
        var continuing = node.Step(450, "主界面", [], 0, 1, 1);
        Assert.True(continuing.HoldW);
        Assert.False(continuing.HoldSprint);
        Assert.False(continuing.Arrived);
        var wave = node.Step(1250, "主界面", [Target(7, StandaloneRipple)], 0, 1, 1);
        Assert.True(wave.TapKey.HasValue);
        Assert.False(wave.HoldSprint || wave.HoldW);
        Assert.True(node.Step(3300, "主界面", [Target(1, StandaloneRipple)], 0, 1, 1).Arrived);
    }

    [Fact]
    public void StaticArcCannotWinAndExpandingCircleIsConfirmed()
    {
        var guard = new MiniRippleGuard();
        var road = new Ripple(125, 37, 33, .625, 97.9, 244, .356);
        for (int i = 0; i < 8; i++) Assert.False(guard.Confirm(StandaloneRipple, road, 150 * i, 1));
        var real = new Ripple(232, 159, 23, .99, 72.5, 28, .92);
        Assert.False(guard.Confirm(Star, real, 1200, 1));
        Assert.True(guard.Confirm(Star, real with { Radius = 27 }, 1339, 1));
        Assert.True(guard.Confirm(Star, real with { Radius = 30 }, 1482, 1));
        guard.Reset();
        Assert.False(guard.Confirm(Star, real with { Radius = 31 }, 1622, 1));
    }

    [Fact]
    public void RequireConsistentCenterAndPreserveStrongNearRings()
    {
        var guard = new MiniRippleGuard();
        var arc = new Ripple(125, 37, 22, .79, 97, 244, .38);
        Assert.False(guard.Confirm(StandaloneRipple, arc, 0, 1));
        Assert.False(guard.Confirm(StandaloneRipple, arc with { X = 135, Radius = 27 }, 150, 1));
        var near = new Ripple(172, 114, 21, .95, 11.7, 290, .91);
        Assert.True(guard.Confirm(StandaloneRipple, near, 650, 1));
        Assert.False(guard.Confirm(StandaloneRipple, near with { Spread = .22 }, 800, 1));
        Assert.True(MiniRippleGuard.Spread(3, 0, 0, 0, 0) > MiniRippleGuard.Spread(3, 3, 0, 3, 0));
        Assert.Equal(0, MiniRippleGuard.Spread(2, 0, 0, 2, 0));
    }
}
