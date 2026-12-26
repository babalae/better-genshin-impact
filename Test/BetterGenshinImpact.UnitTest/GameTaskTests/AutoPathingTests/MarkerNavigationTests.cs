using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using Vanara.PInvoke;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

public class MarkerNavigationTests
{
    private readonly SingleNodeNavigator _navigator = new(0, new MarkerMovement("walk", false));

    public MarkerNavigationTests()
    {
        Step(0);
    }

    private NodeCommand Step(long time, MapTarget? target = null, float camera = 0, float confidence = 1) =>
        _navigator.Step(time, "主界面", target == null ? [] : [target], camera, confidence, 1);

    private static MapTarget Target(double distance, double angle = 0, bool wave = true, string kind = Bull) =>
        new(kind, 168 + (int)distance, 125, kind == Bull ? 20 : 0, 22, .92)
        {
            Tracking = true,
            Distance = distance,
            Angle = angle,
            Wave = wave ? new Ripple(168 + (int)distance, 125, 24, .89, distance, angle) : null
        };

    [Theory]
    [InlineData("fly", 1)]
    [InlineData("jump", 8)]
    [InlineData("dash", 60)]
    [InlineData("run", 95)]
    public void OrientationOnlyTurnsAndRequiresTwoFreshConfirmations(string mode, int distance)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, true, FacingOnly: true));
        var bull = Target(distance, 1);
        NodeCommand Observe(long time, float heading, float confidence = 1)
        {
            var command = node.Step(time, "主界面", [bull], heading, confidence, 1);
            Assert.False(command.HoldW || command.HoldSprint || command.Dash || command.Jump);
            Assert.Null(command.TapKey);
            Assert.Null(command.AlignKey);
            return command;
        }

        Observe(0, 0);
        Assert.True(Observe(300, 350).MouseDx > 0);
        Assert.True(Observe(450, 3.01f).MouseDx < 0);
        Assert.False(Observe(600, 359).Finished);
        Assert.False(Observe(750, 0, .1f).Finished);
        Assert.False(Observe(900, 1).Finished);
        Assert.False(Observe(1050, float.NaN).Finished);
        Assert.False(Observe(1200, 1).Finished);
        Assert.False(Observe(1250, 1).Finished);
        var aligned = Observe(1400, 359);
        Assert.True(aligned.Finished && aligned.Arrived);
        Assert.Equal(0, aligned.MouseDx);
    }

    [Fact]
    public void OrientationCannotUseIndependentRingStaleBullOrPrePauseConfirmation()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", true, FacingOnly: true));
        var bull = Target(7);
        var pulse = Target(7, kind: StandaloneRipple);
        NodeCommand Frame(long now, MapTarget target) => node.Step(now, "主界面", [target], 0, 1, 1);
        Frame(0, bull);
        Assert.False(Frame(300, pulse).Finished);
        Assert.False(Frame(450, bull).Finished);
        Assert.False(Frame(600, Target(7, wave: false)).Finished);
        Assert.False(Frame(750, pulse).Finished);
        Assert.False(Frame(780, bull).Finished);
        node.Step(800, "暂停", [], null, null, 1);
        Frame(900, bull);
        Assert.False(Frame(1150, bull).Finished);
        Assert.False(Frame(1300, pulse).Finished);
        var lost = Frame(3650, pulse);
        Assert.True(lost.Finished && !lost.Arrived);
        Assert.Equal("追踪目标丢失", lost.State);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(10, false)]
    public void OrientationCanConfirmAcrossPulsesOnlyWhileStillAligned(float gapHeading, bool expected)
    {
        var leg = new MarkerMovement("walk", true, FacingOnly: true) { FacingCorrection = -1.5 };
        var node = new SingleNodeNavigator(0, leg);
        var bull = Target(40, 1);
        node.Step(0, "主界面", [], 0, 1, 1);
        // 朝向牛头标记的误差只有 1°，但相对原节点误差 2.5°，仍需转动。
        Assert.True(node.Step(300, "主界面", [bull], 2, 1, 1).MouseDx < 0);
        Assert.False(node.Step(450, "主界面", [bull], 0, 1, 1).Finished);
        var gap = node.Step(1200, "主界面", [], gapHeading, 1, 1);
        Assert.False(gap.Finished || gap.HoldW);
        Assert.Equal(0, gap.MouseDx);
        Assert.Equal(expected, node.Step(2450, "主界面", [bull], 0, 1, 1).Arrived);
    }

    [Fact]
    public void OrientationRejectsUnknownBearingWrongTypeAndTimeout()
    {
        NodeCommand Check(long now, MapTarget target)
        {
            var node = new SingleNodeNavigator(0, new MarkerMovement("walk", true, FacingOnly: true));
            node.Step(0, "主界面", [], 0, 1, 1);
            return node.Step(now, "主界面", [target], 0, 1, 1);
        }

        Assert.Equal("未识别到追踪目标", Check(5000, Target(0) with { Angle = null }).State);
        Assert.Equal("追踪目标类型不符", Check(300, Target(30, kind: Statue)).State);
        Assert.Contains("超时", Check(240000, Target(30)).State);
    }

    [Theory]
    [InlineData(310, 315, 'W')]
    [InlineData(345, 75, 'D')]
    [InlineData(45, 225, 'S')]
    [InlineData(10, 280, 'A')]
    [InlineData(355, 15, 'W')]
    [InlineData(0, 46, 'D')]
    [InlineData(0, 314, 'A')]
    public void Adjust_UsesOneCameraRelativeKeyPerWave(float camera, double angle, char expected)
    {
        // 先锁定牛头，再模拟蓝箭头遮住图标。
        Step(260, Target(12, angle), camera);
        var target = Target(8, angle, kind: StandaloneRipple);
        var command = Step(300, target, camera);
        Assert.Equal(expected, command.AlignKey);
        if (command.TapKey == null)
        {
            Assert.False(command.HoldW);
            Assert.NotEqual(0, command.MouseDx);
            camera = (float)((camera + command.AlignError!.Value + 360) % 360);
            command = Step(400, target, camera);
        }
        Assert.Equal(expected, command.TapKey);
        Assert.Equal(1150, command.TapMs);
        Assert.Equal(8d, command.TapDistance);
        Assert.False(command.HoldW);
        Assert.Equal(0, command.MouseDx);
        Assert.Null(Step(450, target, camera).TapKey);
        Assert.Null(Step(600).TapKey);
        Assert.Null(Step(800, target, camera).TapKey);
        Assert.Equal(expected, Step(2300, target, camera).TapKey);
    }

    [Fact]
    public void Adjust_VisibleIconWalksUntilEightPixels()
    {
        Assert.True(Step(300, Target(25)).HoldW);
        Assert.True(Step(500, Target(14)).HoldW);
        Assert.True(Step(700, Target(8.1)).HoldW);
        var wait = Step(900, Target(8, wave: false));
        Assert.False(wait.HoldW);
        Assert.Null(wait.TapKey);
        var tap = Step(1100, Target(8));
        Assert.Equal('W', tap.TapKey);
        Assert.Equal(1150, tap.TapMs);
    }

    [Theory]
    [InlineData(88, 52.3, 315)]
    [InlineData(126, 37.0, 1.5)]
    public void UnconfirmedCornerBullCannotReplaceOccludedTarget(int y, double distance, double angle)
    {
        // 两个角上的旧牛头都偏移约 27.6 像素，第二个到小地图中心的距离却只增加 12.2。
        var locked = Target(24.8, 313.4) with { X = 185, Y = 107, Wave = new Ripple(185, 107, 24, .89, 24.8, 313.4) };
        var old = Target(distance, angle, wave: false) with { X = 205, Y = y, Tracking = false };
        Assert.True(Step(4254, locked, 315).HoldW);
        foreach (var time in new[] { 5498, 5678, 5860 })
        {
            var command = Step(time, old, 315);
            Assert.Equal("沿最近方向接近", command.State);
            Assert.Equal(24.8, command.Distance);
            Assert.Equal(313.4, command.Bearing);
        }

        var restored = Target(21.9, 313.2) with { X = 183, Y = 109, Wave = new Ripple(183, 109, 24, .89, 21.9, 313.2) };
        var next = _navigator.Step(6029, "主界面", [old, restored], 315, 1, 1);
        Assert.True(next.HoldW);
        Assert.Equal(21.9, next.Distance);
    }

    [Fact]
    public void AmbiguousIconsKeepConfirmedBearingButCannotHideTargetChange()
    {
        var locked = Target(24.8, 313.4) with { X = 185, Y = 107, Wave = new Ripple(185, 107, 24, .89, 24.8, 313.4) };
        var old = Target(52.3, 315, wave: false) with { X = 205, Y = 88, Tracking = false };
        var near = locked with { Tracking = false, Wave = null };
        Step(300, locked, 315);
        var wait = _navigator.Step(500, "主界面", [near, old], 315, 1, 1);
        Assert.True(wait.HoldW);
        Assert.Equal("沿最近方向接近", wait.State);
        Assert.Equal(locked.Angle, wait.Bearing);
        var changed = Step(700, Target(60), 315);
        Assert.True(changed.Finished && !changed.Arrived);
        Assert.Equal("追踪目标变化", changed.State);
    }

    [Theory]
    [InlineData(20, 12, 16)]
    [InlineData(10, 6, 8)]
    public void UnconfirmedBullCannotReplaceLockEvenWithinTwentyNormalizedPixels(int width, int dx, int dy)
    {
        var locked = Target(30) with { Width = width };
        Step(300, locked);
        var next = Target(44.9, 20.9, wave: false) with
        {
            X = locked.X + dx, Y = locked.Y + dy, Width = width, Tracking = false
        };
        var command = Step(500, next);
        Assert.Equal(locked.Distance, command.Distance);
        Assert.Equal(locked.Angle, command.Bearing);
    }

    [Fact]
    public void UnconfirmedBullAtTwentyPixelsDoesNotExtendTrackingWindow()
    {
        Step(300, Target(30));
        var edge = Target(50, wave: false) with { Tracking = false };
        Assert.Equal(30d, Step(2799, edge).Distance);
        Assert.False(Step(2800, edge).HoldW);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("dash")]
    [InlineData("jump")]
    [InlineData("fly")]
    public void Inertia_OnlyUsesLockedDirectionWithoutBoosts(string mode)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, false));
        node.Step(0, "主界面", [], 0, 1, 1);
        var old = Target(80, 20, wave: false) with { Tracking = false };
        Assert.False(node.Step(300, "主界面", [old], 0, 1, 1).HoldW);
        Assert.True(node.Step(500, "主界面", [Target(90)], 0, 1, 1).HoldW);
        foreach (var (time, icons) in new (int, MapTarget[])[]
                 { (700, []), (1600, [old]), (2999, [old, old with { X = 249 }]) })
        {
            var move = node.Step(time, "主界面", icons, 0, 1, 1, flying: mode == "fly" && time == 700);
            Assert.True(move.HoldW);
            Assert.False(move.HoldSprint || move.Dash || move.Jump || move.Arrived);
            Assert.Equal(0d, move.Bearing);
            Assert.Equal(90d, move.Distance);
        }
        Assert.False(node.Step(3000, "主界面", [old], 0, 1, 1).HoldW);
        var fresh = node.Step(8999, "主界面", [Target(78)], 0, 1, 1);
        Assert.Equal(78d, fresh.Distance);
        Assert.True(fresh.HoldSprint || fresh.Dash || fresh.Jump);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("dash")]
    [InlineData("jump")]
    [InlineData("fly")]
    public void Inertia_StandalonePulseRefreshesPositionButOnlyVisibleBullRestoresBoost(string mode)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, true));
        NodeCommand Frame(long now, MapTarget? target = null) =>
            node.Step(now, "主界面", target == null ? [] : [target], 0, 1, 1);
        Frame(0);
        Frame(300, Target(24));
        Assert.False(Frame(2800).HoldW);
        var ring = Frame(3000, Target(19, 5, kind: StandaloneRipple));
        Assert.True(ring.HoldW);
        Assert.Equal(19d, ring.Distance);
        Assert.Equal(5d, ring.Bearing);
        Assert.False(ring.HoldSprint || ring.Dash || ring.Jump);
        Assert.True(Frame(5300).HoldW);
        var visible = Frame(5400, Target(13));
        Assert.True(visible.HoldSprint || visible.Dash || visible.Jump);
        Assert.Equal('W', Frame(5600, Target(6, kind: StandaloneRipple)).TapKey);
        Assert.True(Frame(7100, Target(0, kind: StandaloneRipple)).Arrived);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("dash")]
    [InlineData("jump")]
    [InlineData("fly")]
    public void VisibleBullUpdatesMovementBetweenWaves(string mode)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, false));
        node.Step(0, "主界面", [], 0, 1, 1);
        var icon = Target(54, wave: false) with { Tracking = false };
        Assert.False(node.Step(300, "主界面", [icon], 0, 1, 1).HoldW);
        node.Step(400, "主界面", [Target(54)], 0, 1, 1);
        for (int i = 1; i <= 3; i++)
        {
            var seen = Target(54 - 4 * i, 2, wave: false) with { Tracking = false, Y = 127 };
            var move = node.Step(400 + 1000 * i, "主界面", [seen], 0, 1, 1);
            Assert.Equal("图标续跟", move.State);
            Assert.Equal(seen.Distance, move.Distance);
            Assert.Equal(seen.Angle, move.Bearing);
            Assert.True(move.HoldW && (move.HoldSprint || move.Dash || move.Jump));
            Assert.False(move.Arrived);
        }
        var lost = node.Step(5899, "主界面", [], 0, 1, 1);
        Assert.True(lost.HoldW);
        Assert.False(lost.HoldSprint || lost.Dash || lost.Jump);
        Assert.Equal(42d, lost.Distance);
        var weak = Target(42, wave: false) with { Tracking = false, Supplemental = true };
        Assert.False(node.Step(5900, "主界面", [weak], 0, 1, 1).HoldW);
        Assert.False(node.Step(6100, "主界面", [weak], 0, 1, 1).HoldW);
        Assert.Equal("追踪目标丢失", node.Step(11900, "主界面", [weak], 0, 1, 1).State);
    }

    [Fact]
    public void SnowRouteFollowsVisibleBullUntilArrowOcclusion()
    {
        // 第二节点第 175、190、200、202、245、250、256、263 帧的实测坐标，省略中间重复观测。
        var node = new SingleNodeNavigator(0, new MarkerMovement("run", false));
        node.Step(0, "主界面", [], 165, 1, 1);
        NodeCommand Frame(long time, int x, int y, bool wave, bool weak = false)
        {
            double dx = x - 168, dy = y - 125;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double angle = Math.Atan2(dy, dx) * 180 / Math.PI;
            var bull = new MapTarget(Bull, x, y, 20, 22, weak ? .81 : .91)
            {
                Distance = distance, Angle = angle, Supplemental = weak, Tracking = wave,
                Wave = wave ? new Ripple(x, y, 24, .9, distance, angle) : null
            };
            return node.Step(time, "主界面", [bull], 165, 1, 1);
        }
        Assert.True(Frame(300, 116, 141, true).HoldW);
        Frame(2521, 116, 141, true);
        Assert.True(Frame(4012, 124, 138, false).HoldSprint);
        Frame(4294, 125, 138, true);
        Frame(10665, 136, 133, true);
        Assert.Equal("图标续跟", Frame(11384, 140, 132, false, true).State);
        Frame(12285, 143, 131, true);
        var covered = Frame(13287, 147, 129, false, true);
        Assert.Equal("沿最近方向接近", covered.State);
        Assert.False(covered.Arrived || covered.HoldSprint);
    }

    [Fact]
    public void SnowBullsIgnorePreviousNodeEvenWhenItScoresHigher()
    {
        // 457 帧锁定左侧。460 帧只按强匹配会剩下右侧旧牛头，左侧主体实测仍有 0.8294。
        var left = Target(47.9, 169.2) with { X = 121, Y = 134, Wave = new Ripple(121, 135, 27, .958, 48, 168) };
        var old = new MapTarget(Bull, 189, 122, 20, 22, .892) { Distance = 21.2, Angle = 351.9 };
        var weak = new MapTarget(Bull, 123, 133, 20, 22, .829) { Distance = 45.7, Angle = 169.9, Supplemental = true };
        Step(300, left, 169);
        var missing = Step(600, old, 169);
        Assert.Equal("沿最近方向接近", missing.State);
        Assert.Equal(left.Angle, missing.Bearing);
        var next = _navigator.Step(741, "主界面", [old, weak], 169, 1, 1);
        Assert.Equal("图标续跟", next.State);
        Assert.Equal(weak.Angle, next.Bearing);
        Assert.Null(weak.Wave);
        Assert.False(weak.Tracking);
        var ambiguous = _navigator.Step(900, "主界面", [weak, weak with { X = 125, Distance = 43.7 }], 169, 1, 1);
        Assert.Equal("沿最近方向接近", ambiguous.State);
        Assert.Equal(next.Limit, ambiguous.Limit);

        // 483、496 帧左侧同心扩张，495、503 帧静止图标仍可续跟，但只有新一圈确认才能续期。
        var still = weak with { X = 124, Distance = 44.7, Angle = 169.7, Score = .795 };
        var right = old with { X = 190, Distance = 22.2, Score = .801 };
        NodeCommand Observe(long time, int radius = 0)
        {
            var target = radius == 0 ? still : still with
            {
                Tracking = true, Wave = new Ripple(124, 134, radius, .97, 44.9, 168.4)
            };
            return _navigator.Step(time, "主界面", [right, target], 170, 1, 1);
        }
        var first = Observe(4187, 25);
        Assert.Equal(first.Limit, Observe(6064).Limit);
        var second = Observe(6217, 26);
        Assert.True(second.Limit.Until > first.Limit.Until);
        var last = Observe(7259);
        Assert.Equal("图标续跟", last.State);
        Assert.Equal(still.Distance, last.Distance);
        Assert.Equal(second.Limit, last.Limit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongGapCannotHandOffToOldBullInsideContinuityWindow(bool bothVisible)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("run", false, 56));
        node.Step(0, "主界面", [], 0, 1, 1);
        MapTarget Icon(int distance) => Target(distance, wave: false) with { Tracking = false };
        var start = node.Step(300, "主界面", [Target(67), Icon(87)], 0, 1, 1, heldMs: 0);
        Assert.Equal(2, node.LayerScale);
        // 两点均向中心移动 22px。旧点落到原目标旁，真目标却已超出 20px 窗口。
        MapTarget[] icons = bothVisible ? [Icon(45), Icon(65)] : [Icon(65)];
        var gap = node.Step(2100, "主界面", icons, 0, 1, 1, heldMs: 1800);
        Assert.Equal("沿最近方向接近", gap.State);
        Assert.Equal(67d, gap.Distance);
        Assert.Equal(start.Limit, gap.Limit);
        Assert.True(gap.HoldW);
        Assert.False(gap.HoldSprint);
        Assert.False(node.Step(2800, "主界面", icons, 0, 1, 1, heldMs: 2500).HoldW);
    }

    [Fact]
    public void ContinuityWindowUsesLastObservationAndAcceptsFreshWave()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("run", false, 56));
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(300, "主界面", [Target(67)], 0, 1, 1, heldMs: 0);
        // 单次位移始终可信，累计离波纹原点超过 20px 也应继续跟随。
        for (int i = 1; i <= 4; i++)
        {
            var icon = Target(67 - 6 * i, wave: false) with { Tracking = false };
            var move = node.Step(300 + 500 * i, "主界面", [icon], 0, 1, 1, heldMs: 500 * i);
            Assert.Equal("图标续跟", move.State);
            Assert.True(move.HoldSprint);
        }
        var lost = node.Step(3400, "主界面", [], 0, 1, 1, heldMs: 3100);
        Assert.False(lost.HoldSprint);
        var restored = node.Step(3600, "主界面", [Target(33)], 0, 1, 1, heldMs: 3300);
        Assert.True(restored.HoldSprint);
        Assert.Equal(33d, restored.Distance);
    }

    [Theory]
    [InlineData(900)]
    [InlineData(2200)]
    public void MissingBullCannotHandOffToOldIconAtSamePosition(int held)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("run", false, 36));
        node.Step(0, "主界面", [], 0, 1, 1);
        var old = Target(63, wave: false) with { Tracking = false };
        var start = node.Step(300, "主界面", [Target(43), old], 0, 1, 1, heldMs: 0);
        Assert.Equal(2, node.LayerScale);
        Assert.True(start.HoldSprint);
        // 二倍图层持键 900ms 即可能进入 25px 遮挡区。旧点移到原锁定位置也不能接管。
        var same = old with { X = 211, Distance = 43 };
        var gap = node.Step(300 + held, "主界面", [same], 0, 1, 1, heldMs: held);
        Assert.True(gap.HoldW);
        Assert.False(gap.HoldSprint);
        Assert.Equal(start.Limit, gap.Limit);
        Assert.False(node.Step(2800, "主界面", [same], 0, 1, 1, heldMs: 2500).HoldW);
    }

    [Theory]
    [InlineData(44)]
    [InlineData(90)]
    public void StationaryIconCanGuideButCannotExtendDeadline(int distance)
    {
        var start = Step(300, Target(distance));
        var icon = Target(distance, wave: false) with { Tracking = false };
        for (int time = 500; time < 2800; time += 200)
        {
            var follow = Step(time, icon);
            Assert.Equal("图标续跟", follow.State);
            Assert.Equal(start.Limit, follow.Limit);
        }
        Assert.False(Step(2800, icon).HoldW);
        Assert.True(Step(3000, Target(distance)).HoldW);
    }

    [Fact]
    public void VisibleBullCannotDriftWithoutForwardInputOrReplaceOccludedBull()
    {
        NodeCommand Observe(long time, MapTarget target) =>
            _navigator.Step(time, "主界面", [target], 0, 1, 1, heldMs: 0);
        Observe(300, Target(54));
        Assert.Equal(52d, Observe(500, Target(52, wave: false) with { Tracking = false }).Distance);
        Assert.Equal(52d, Observe(700, Target(50, wave: false) with { Tracking = false }).Distance);
        var near = new SingleNodeNavigator(0, new MarkerMovement("run", false));
        near.Step(0, "主界面", [], 0, 1, 1);
        near.Step(300, "主界面", [Target(21)], 0, 1, 1);
        var old = Target(20, wave: false) with { Tracking = false };
        var covered = near.Step(500, "主界面", [old], 0, 1, 1);
        Assert.Equal("沿最近方向接近", covered.State);
        Assert.False(covered.HoldSprint || covered.Arrived);
    }

    [Fact]
    public void RealSnowBullRemainsVisibleBetweenRingsOnlyAfterLock()
    {
        using var detector = new MapTargetDetector();
        using var frame = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(190));
        List<MapTarget> Observe(string sample, int time)
        {
            MarkerPanelTests.PlaceSample(frame, sample, 83, 114);
            return detector.Detect(frame, false, new Rect(0, 0, 212, 212), time);
        }
        Assert.DoesNotContain(Observe("SnowBulls21", 300), t => t.Kind == Bull);
        var locked = Observe("SnowBulls26", 453);
        Assert.Single(locked, t => t.Tracking && t.Kind == Bull);
        _navigator.Step(453, "主界面", locked, 170, 1, 1);
        // 前一圈已过期，下一圈的首帧不能单独确认扩张。
        var between = Observe("SnowBulls21", 2300);
        var icon = Assert.Single(between, t => t.Kind == Bull && t.X == 62);
        Assert.True(icon.Supplemental && !icon.Tracking && icon.Wave == null);
        Assert.Equal("图标续跟", _navigator.Step(2300, "主界面", between, 170, 1, 1).State);
        detector.Reset();
        Assert.DoesNotContain(Observe("SnowBulls21", 2500), t => t.Kind == Bull);
    }

    [Fact]
    public void Inertia_CountsOnlyForwardIntervalsAndNeverPredictsArrival()
    {
        Assert.False(Step(300, Target(11.5), 90).HoldW);
        Assert.True(Step(900).HoldW);
        Assert.False(Step(1300, confidence: .1f).HoldW);
        Assert.True(Step(1800).HoldW);
        Assert.True(Step(2399).HoldW);
        // 累计前进 400 + 600 毫秒，预计到 8 像素，仅停车等真实位置。
        var wait = Step(2400, Target(0, wave: false));
        Assert.Equal("停车等待目标恢复", wait.State);
        Assert.Equal(11.5, wait.Distance);
        Assert.False(wait.HoldW || wait.Arrived || wait.Finished);
        Assert.Null(wait.TapKey);
        Assert.True(Step(2600, Target(12)).HoldW);
        Assert.True(Step(3100).HoldW);
        Assert.True(Step(3300, Target(1, kind: StandaloneRipple)).Arrived);
    }

    [Theory]
    [InlineData(60, 2)]
    [InlineData(40, 3)]
    public void Inertia_ScalesSpeedWithLayerAndDiscardsHistoryOnPause(double length, int scale)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false, length));
        node.Step(0, "主界面", [], 0, 1, 1);
        foreach (int distance in new[] { 72, 54, 36, 24 })
            node.Step(500 - distance, "主界面", [Target(distance)], 0, 1, 1);
        Assert.Equal(scale, node.LayerScale);
        node.Step(600, "主界面", [Target(8 + 3.5 * scale)], 0, 1, 1);
        Assert.True(node.Step(1599, "主界面", [], 0, 1, 1).HoldW);
        Assert.False(node.Step(1600, "主界面", [], 0, 1, 1).HoldW);
        node.Step(2700, "暂停", [], null, null, 1);
        node.Step(2800, "主界面", [], 0, 1, 1);
        Assert.Null(node.StoppedBull(3300));
        Assert.Equal("等待追踪波纹", node.Step(3300, "主界面", [], 0, 1, 1).State);
    }

    [Fact]
    public void Occlusion_ApproachesUsingConfirmedWavesUntilEightPixels()
    {
        Assert.True(Step(300, Target(32)).HoldW);
        Assert.True(Step(450, Target(15.1)).HoldW);
        Assert.True(Step(600).HoldW);
        var approach = Step(1200, Target(14.1, kind: StandaloneRipple));
        Assert.True(approach.HoldW);
        Assert.Null(approach.TapKey);
        Assert.True(Step(2900).HoldW);
        Assert.False(Step(3100).HoldW);
        Assert.True(Step(3200, Target(8.1, kind: StandaloneRipple)).HoldW);
        var pulse = Step(5200, Target(7.2, 90, kind: StandaloneRipple));
        Assert.Equal('D', pulse.TapKey);
        Assert.Equal(1050, pulse.TapMs);
        Assert.False(pulse.HoldW);
        Assert.False(Step(5400, Target(19, wave: false)).HoldW);
        Assert.Equal("微调波纹定位超时", Step(10300).State);
    }

    [Fact]
    public void StandaloneRippleCannotCompleteUnconfirmedNode()
    {
        var ring = Target(0, kind: StandaloneRipple);
        ring.Wave = new Ripple(168, 125, 21, .95, 0, null, .91);
        var first = _navigator.Step(300, "主界面", [ring], null, null, 1);
        Assert.False(first.Arrived || first.HoldW || first.TapKey.HasValue);
        Assert.True(Step(500, Target(12)).HoldW);
        _navigator.Step(600, "其他", [], null, null, 1);
        Step(800);
        Assert.False(Step(1100, ring).Arrived);
        Assert.True(Step(1300, Target(12)).HoldW);
        Assert.True(Step(1500, ring).Arrived);
    }

    [Fact]
    public void Occlusion_NoFreshWaveCannotAdvanceOrArrive()
    {
        Assert.True(Step(300, Target(15)).HoldW);
        var unconfirmed = Target(2, kind: StandaloneRipple);
        unconfirmed.Tracking = false;
        unconfirmed.Wave = null;
        var suspect = Step(1700, unconfirmed);
        Assert.True(suspect.HoldW);
        Assert.False(suspect.Arrived);
        var lost = Step(2700);
        Assert.False(lost.HoldW);
        Assert.Null(lost.TapKey);
        Assert.False(Step(8699).Finished);
        Assert.Equal("追踪目标丢失", Step(8700).State);
    }

    [Fact]
    public void Adjust_UsesWaveCenterEvenWhenIconIsStillVisible()
    {
        var icon = Target(8);
        icon.Wave = new Ripple(168, 132, 22, .9, 7, 90);
        Assert.Equal('D', Step(300, icon).TapKey);
        Assert.Null(Step(800, Target(5, wave: false)).TapKey);
        var arrival = Step(2300, Target(2, kind: StandaloneRipple));
        Assert.True(arrival.Finished);
        Assert.Equal(2d, arrival.Distance);
        Assert.Null(arrival.TapKey);
        Assert.False(arrival.HoldW);
        Assert.Equal(0, arrival.MouseDx);
    }

    [Fact]
    public void Adjust_RequiresReliableCameraAndCurrentWave()
    {
        Assert.Null(Step(300, Target(7), confidence: .1f).TapKey);
        Assert.Null(Step(450, Target(7, wave: false)).TapKey);
        Assert.Equal('W', Step(600, Target(7)).TapKey);
        var changed = Step(2300, Target(7, kind: Statue));
        Assert.True(changed.Finished);
        Assert.Null(changed.TapKey);
    }

    [Theory]
    [InlineData(33.7, 'W', 33.7f, 1)]
    [InlineData(56.3, 'D', 326.3f, -1)]
    [InlineData(146.3, 'S', 326.3f, -1)]
    [InlineData(303.7, 'A', 33.7f, 1)]
    [InlineData(359, 'W', 359f, -1, 10f)]
    [InlineData(186, 'S', 6f, 1)]
    public void Adjust_AlignsNearestAxisBeforeTap(double bearing, char key, float aligned, int sign, float start = 0)
    {
        var turn = Step(300, Target(7.2, bearing), start);
        Assert.Equal(key, turn.AlignKey);
        Assert.Equal(sign, Math.Sign(turn.MouseDx));
        Assert.InRange(Math.Abs(turn.MouseDx), 1, 60);
        Assert.Null(turn.TapKey);
        Assert.False(turn.HoldW);
        // 圆环消失后，本圈内可用新识别的相机朝向完成对齐。时长按转向后的轴向投影计算。
        var press = Step(460, camera: aligned);
        Assert.Equal(key, press.TapKey);
        Assert.Equal(7.2, press.TapDistance);
        Assert.Equal(1050, press.TapMs);
        Assert.Equal(0, press.MouseDx);
        Assert.Null(Step(600, Target(7.2, bearing), aligned).TapKey);
    }

    // 按精搜采样点合成细环，避免绘图抗锯齿使圆心偏移一像素。
    private static List<MapTarget> StoppedFrame(MapTargetDetector detector, MapTarget bull, int time, int radius,
        int x = 166, int y = 140, double scale = 1, MapTarget? other = null)
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(110));
        for (int i = 0; i < 96; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.Tau / 96);
            image.Set(y - 19 + (int)Math.Floor(radius * sin), x - 62 + (int)Math.Floor(radius * cos), (byte)255);
        }
        var hits = new List<MapTarget>();
        if (other != null) hits.Add(other);
        detector.RecoverStoppedBull(image, hits, new Rect(62, 19, (int)(212 * scale), (int)(212 * scale)), scale, time, bull);
        return hits;
    }

    [Theory]
    [InlineData("dash")]
    [InlineData("run")]
    [InlineData("jump")]
    [InlineData("fly")]
    public void StoppedBull_RecoversA04WithForwardOnly(string mode)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, true));
        node.Step(0, "主界面", [], 93, 1, 1);
        var bull = Target(19.1, 96) with { X = 166, Y = 144, Wave = new Ripple(166, 145, 31, .646, 20.1, 95.7) };
        node.Step(2605, "主界面", [bull], 93, 1, 1);
        Assert.True(node.Step(4991, "主界面", [], 93, 1, 1).HoldW);
        Assert.Null(node.StoppedBull(5105));
        Assert.Equal("停车等待目标恢复", node.Step(5105, "主界面", [], 93, 1, 1).State);
        using var detector = new MapTargetDetector();
        Assert.Empty(StoppedFrame(detector, Assert.IsType<MapTarget>(node.StoppedBull(6077)), 6077, 18));
        var hits = StoppedFrame(detector, Assert.IsType<MapTarget>(node.StoppedBull(6282)), 6282, 26);
        Assert.True(Assert.Single(hits).RecoveryOnly);
        var command = node.Step(6282, "主界面", hits, 93, 1, 1);
        Assert.Equal(15.1, command.Distance);
        Assert.True(command.HoldW);
        Assert.False(command.Dash || command.Jump || command.HoldSprint || command.Arrived);
        Assert.Null(command.TapKey);
        Assert.Null(node.StoppedBull(6300));
        var old = bull with { Tracking = false, Wave = null };
        var continued = node.Step(6500, "主界面", [old], 93, 1, 1);
        Assert.True(continued.HoldW);
        Assert.Equal(command.Distance, continued.Distance);
        Assert.Equal(command.Bearing, continued.Bearing);
        Assert.False(continued.Dash || continued.Jump || continued.HoldSprint || continued.Arrived);
        var ambiguous = node.Step(6700, "主界面", [old, old with { X = 175 }], 93, 1, 1);
        Assert.True(ambiguous.HoldW);
        Assert.False(ambiguous.Dash || ambiguous.Jump || ambiguous.HoldSprint);
        Assert.Equal(command.Bearing, ambiguous.Bearing);
        var next = node.Step(6900, "主界面", [bull], 93, 1, 1);
        Assert.True(next.Dash || next.Jump || next.HoldSprint);
    }

    [Fact]
    public void StoppedBull_RecoveryCannotChainOrExtendTheWindow()
    {
        Step(300, Target(19));
        Step(2800);
        var recovered = Target(15, kind: StandaloneRipple) with { RecoveryOnly = true };
        Assert.True(Step(3000, recovered).HoldW);
        var old = Target(7, wave: false) with { Tracking = false };
        Assert.True(Step(4999, old).HoldW);
        Assert.Equal("停车等待目标恢复", Step(5000, old).State);
        Assert.Null(_navigator.StoppedBull(5500));
        Assert.False(Step(5700, recovered).HoldW);
        Assert.Equal("追踪目标丢失", Step(11000).State);
    }

    [Theory]
    [InlineData(80, 22, 166, 140, 1, true)]
    [InlineData(320, 30, 166, 140, 2, true)]
    [InlineData(79, 26, 166, 140, 1, false)]
    [InlineData(321, 26, 166, 140, 1, false)]
    [InlineData(205, 18, 166, 140, 1, false)]
    [InlineData(205, 26, 166, 141, 1, false)]
    [InlineData(205, 26, 167, 140, 1, false)]
    public void StoppedBull_RequiresConcentricExpansion(int delay, int radius, int x, int y, int scale, bool accepted)
    {
        using var detector = new MapTargetDetector();
        var bull = Target(19.1) with { X = 62 + 104 * scale, Y = 19 + 125 * scale };
        Assert.Empty(StoppedFrame(detector, bull, 5000, 18, scale: scale));
        Assert.Equal(accepted, StoppedFrame(detector, bull, 5000 + delay, radius, x, y, scale).Count == 1);
    }

    [Theory]
    [InlineData(12, 8)]  // 已进入微调范围
    [InlineData(16, 16)] // 没有靠近
    [InlineData(16, 18)] // 远离
    [InlineData(16, 13)] // 轴向各偏移 3，实际超过 4
    public void StoppedBull_RejectsUnsafeCenters(int distance, int observed)
    {
        using var detector = new MapTargetDetector();
        var bull = Target(distance);
        int y = observed == 13 ? 128 : 125;
        Assert.Empty(StoppedFrame(detector, bull, 5000, 18, 168 + observed, y));
        Assert.Empty(StoppedFrame(detector, bull, 5200, 26, 168 + observed, y));
    }

    [Fact]
    public void StoppedBull_RejectsCompetitionAndStaleHistory()
    {
        using var detector = new MapTargetDetector();
        var bull = Target(19.1) with { X = 166, Y = 144 };
        foreach (var other in new[] { Target(30, wave: false) with { Supplemental = true, Tracking = false },
                     Target(30, kind: Statue), Target(30, kind: StandaloneRipple) })
        {
            detector.Reset();
            Assert.Empty(StoppedFrame(detector, bull, 5000, 18));
            Assert.Same(other, Assert.Single(StoppedFrame(detector, bull, 5100, 22, other: other)));
            Assert.Empty(StoppedFrame(detector, bull, 5200, 26));
        }
        detector.Reset();
        Assert.Empty(StoppedFrame(detector, bull, 5300, 18));
        Assert.Empty(StoppedFrame(detector, bull with { }, 5500, 26));
        Assert.Empty(StoppedFrame(detector, bull, 5700, 18));
        detector.Reset();
        Assert.Empty(StoppedFrame(detector, bull, 5900, 26));
        Assert.Null(_navigator.StoppedBull(300));
        Step(300, bull);
        Step(2800);
        Assert.Same(bull, _navigator.StoppedBull(8799));
        Assert.Null(_navigator.StoppedBull(8800));
        Assert.Equal("追踪目标丢失", Step(8800).State);
    }

    [Fact]
    public void StoppedBull_CannotResumeAfterPauseOrFromAnUnconfirmedIcon()
    {
        Step(300, Target(19));
        Step(500, Target(17, wave: false));
        Step(2800);
        Assert.Equal(19d, _navigator.StoppedBull(2850)?.Distance);
        Step(2900, Target(16));
        Step(5400);
        Assert.NotNull(_navigator.StoppedBull(5450));
        _navigator.Step(5500, "暂停", [], null, null, 1);
        Assert.Null(_navigator.StoppedBull(5600));
        Step(5700);
        Assert.False(Step(6000, Target(12, kind: StandaloneRipple) with { RecoveryOnly = true }).HoldW);
    }

    [Fact]
    public void Adjust_LocalExpansionKeepsAlignmentUntilCameraCatchesUp()
    {
        // A04 第 54 帧已锁近环，全图粗搜漏掉随后两帧。第 59 帧镜头才进入 3°。
        Step(9800, Target(14, 99.5), 93);
        var ring = Target(6.1, 99.5, kind: StandaloneRipple) with
        {
            X = 167, Y = 131, Wave = new Ripple(167, 131, 24, .885, 6.1, 99.5)
        };
        Assert.Equal('W', Step(10179, ring, 93).AlignKey);
        foreach (var (now, radius, camera) in new[] { (10373, 28, 93), (10556, 31, 95) })
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(110));
            Cv2.Circle(image, 105, 112, radius, Scalar.All(255), 2, LineTypes.AntiAlias);
            var previous = Assert.IsType<Ripple>(_navigator.AligningWave(now));
            var hits = new List<MapTarget>();
            ContinueExpansion(image, hits, new Rect(62, 19, 212, 212), 1, previous);
            var expansion = Assert.Single(hits);
            Assert.True(expansion.AlignmentOnly && expansion.Tracking);
            Assert.Equal((167, 131), (expansion.X, expansion.Y));
            Assert.False(Step(now, expansion, camera).Arrived);
        }
        var tap = Step(11119, camera: 97);
        Assert.Equal('W', tap.TapKey);
        Assert.Equal(913, tap.TapMs);
        Assert.Null(_navigator.AligningWave(11250));
    }

    [Fact]
    public void Adjust_LocalSearchRequiresRecentLockedBullAndStopsOnPause()
    {
        Step(300, Target(6, kind: StandaloneRipple));
        Assert.Null(_navigator.AligningWave(450));
        Step(500, Target(6, 20));
        Assert.Null(_navigator.AligningWave(579));
        Assert.NotNull(_navigator.AligningWave(580));
        Assert.NotNull(_navigator.AligningWave(820));
        Assert.Null(_navigator.AligningWave(821));
        _navigator.Step(850, "暂停", [], null, null, 1);
        Assert.False(_navigator.RequireExpansion);
        Assert.Null(_navigator.AligningWave(900));
    }

    [Theory]
    [InlineData(1, 20, false)]
    [InlineData(1, 26, true)]
    [InlineData(.5, 26, true)]
    [InlineData(.5, 34, false)]
    public void Adjust_LocalExpansionChecksGrowthAndNeverOverridesOtherWaves(double scale, int radius, bool expected)
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(110));
        Cv2.Circle(image, 112, 106, radius, Scalar.All(255), 2, LineTypes.AntiAlias);
        var area = new Rect(0, 0, (int)(212 * scale), (int)(212 * scale));
        var previous = new Ripple((int)(112 * scale), (int)(106 * scale), (int)(20 * scale), 1, 6, 0);
        var hits = new List<MapTarget>();
        ContinueExpansion(image, hits, area, scale, previous);
        Assert.Equal(expected, hits.Count == 1);
        foreach (var kind in new[] { Bull, Statue, StandaloneRipple })
        {
            var other = Target(40, kind: kind);
            hits = [other];
            ContinueExpansion(image, hits, area, scale, previous);
            Assert.Same(other, Assert.Single(hits));
        }
        hits = [Target(6) with { Supplemental = true, Tracking = false },
                Target(7) with { Supplemental = true, Tracking = false }];
        ContinueExpansion(image, hits, area, scale, previous);
        Assert.DoesNotContain(hits, t => t.Tracking);
    }

    [Fact]
    public void Adjust_FixedStrongRingCannotRefreshOrCompleteAlignment()
    {
        Step(300, Target(6), 20);
        using var image = new Mat(240, 280, MatType.CV_8UC1, Scalar.All(110));
        Cv2.Circle(image, 168, 125, 26, Scalar.All(255), 2, LineTypes.AntiAlias);
        using var detector = new MapTargetDetector();
        for (int now = 500; now <= 5300; now += 200)
        {
            Assert.True(_navigator.RequireExpansion);
            var hits = detector.Detect(image, false, new Rect(62, 19, 212, 212), now,
                _navigator.AligningWave(now), requireExpansion: _navigator.RequireExpansion);
            Assert.DoesNotContain(hits, t => t.Tracking);
            var command = _navigator.Step(now, "主界面", hits, 20, 1, 1);
            Assert.False(command.Arrived);
            Assert.Null(command.TapKey);
            if (now == 5300) Assert.Equal("微调波纹定位超时", command.State);
        }
    }

    [Fact]
    public void Adjust_ContinuousWavesKeepAlignmentAliveBeyondFiveSeconds()
    {
        // 实测多圈波纹持续修正方位，尚未对齐到能按键的角度。
        Assert.Equal("微调对齐视角", Step(300, Target(6.4, 20)).State);
        Assert.Equal("微调等待波纹", Step(1608).State);
        foreach (long time in new long[] { 2660, 4224, 5579 })
        {
            var turn = Step(time, Target(4.5, 20, kind: StandaloneRipple));
            Assert.Equal("微调对齐视角", turn.State);
            Assert.Null(turn.TapKey);
        }
        Assert.Equal('W', Step(5700, camera: 17).TapKey);
    }

    [Fact]
    public void Adjust_FreshWaveAtDeadlinePrecedesTimeout()
    {
        Step(300, Target(7, 25));
        Assert.Equal("微调对齐视角", Step(5300, Target(6, 20)).State);
        Assert.True(Step(10300, Target(1, kind: StandaloneRipple)).Arrived);
    }

    [Fact]
    public void Adjust_OnlyAssociatedFreshWavesRefreshTimeout()
    {
        Step(300, Target(7, 25));
        Assert.Equal("微调对齐视角", Step(800, camera: 5).State);
        Step(1400, Target(6, wave: false));
        Step(2100, Target(5) with { Tracking = false });
        Step(2800, Target(31, kind: StandaloneRipple));
        Step(3600, Target(7, kind: StandaloneRipple) with { X = 210 });
        Step(4300, Target(7, 20) with { X = 210 });
        Assert.False(Step(5299).Finished);
        Assert.Equal("微调波纹定位超时", Step(5300).State);
    }

    [Fact]
    public void Adjust_WaitStartsWhenTapEnds()
    {
        Assert.Equal('W', Step(300, Target(7)).TapKey);
        _navigator.Step(1200, "主界面", [], 0, 1, 1, tapInProgress: true);
        Assert.Equal("微调等待波纹", Step(1400).State);
        Assert.False(Step(6399).Finished);
        Assert.Equal("微调波纹定位超时", Step(6400).State);
    }

    [Fact]
    public void Adjust_RepeatedSameWaveAfterTapStillTimesOut()
    {
        Assert.Equal('W', Step(300, Target(3)).TapKey);
        _navigator.Step(500, "主界面", [], 0, 1, 1, tapInProgress: true);
        var ring = Target(3, kind: StandaloneRipple);
        for (long time = 900; time <= 5700; time += 800)
        {
            var waiting = Step(time, ring);
            Assert.Equal("微调等待下一圈", waiting.State);
            Assert.Null(waiting.TapKey);
        }
        Assert.False(Step(5899, ring).Finished);
        var timeout = Step(5900, ring);
        Assert.Equal("微调波纹定位超时", timeout.State);
        Assert.True(timeout.Finished);
        Assert.Null(timeout.TapKey);
    }

    [Fact]
    public void Adjust_NextWaveAfterQuietIntervalCanTapAgainAtDeadline()
    {
        Assert.Equal('W', Step(300, Target(3)).TapKey);
        _navigator.Step(500, "主界面", [], 0, 1, 1, tapInProgress: true);
        var ring = Target(3, kind: StandaloneRipple);
        for (long time = 900; time <= 4900; time += 800)
            Assert.Equal("微调等待下一圈", Step(time, ring).State);
        Assert.Equal("微调等待下一圈", Step(5000, ring).State);
        // 距末次同圈观测恰好 900 毫秒，距松键恰好 5 秒。
        var next = Step(5900, Target(4, 90, kind: StandaloneRipple));
        Assert.Equal('D', next.TapKey);
        Assert.False(next.Finished);
        Assert.Equal("微调等待下一圈", Step(6000, ring).State);
    }

    [Fact]
    public void Adjust_FreshWavesCannotExtendNodeLimit()
    {
        for (long time = 300; time < 240000; time += 4000)
            Assert.Equal("微调对齐视角", Step(time, Target(7, 20)).State);
        Assert.Equal("单节点执行超时（240 秒）", Step(240000, Target(1)).State);
    }

    [Fact]
    public void Adjust_DiscardsExpiredAlignmentAndRequiresLiveCamera()
    {
        Assert.NotEqual(0, Step(300, Target(6, 30)).MouseDx);
        var low = Step(460, camera: 30, confidence: .1f);
        Assert.Null(low.TapKey);
        Assert.Equal(0, low.MouseDx);
        Assert.Null(Step(1200, camera: 30).TapKey);
        var next = Step(2300, Target(6, 120), 30);
        Assert.Equal('D', next.TapKey);
        Assert.Equal(900, next.TapMs);
    }

    [Fact]
    public void Adjust_CenterReachedOrSceneHiddenCancelsPendingTurn()
    {
        Assert.NotEqual(0, Step(300, Target(7, 25)).MouseDx);
        var pause = _navigator.Step(410, "其他", [], null, null, 1);
        Assert.False(pause.HoldW);
        Assert.Equal(0, pause.MouseDx);
        Step(580);
        Assert.Null(Step(900, camera: 25).TapKey);
        Assert.NotEqual(0, Step(1100, Target(7, 35)).MouseDx);
        var reached = Step(1250, Target(2, 35), 35);
        Assert.True(reached.Arrived);
        Assert.Null(reached.TapKey);
        Assert.Equal(0, reached.MouseDx);
    }

    [Fact]
    public void Adjust_RejectsEdgeRippleAndDoesNotStackAnotherPressWhileMoving()
    {
        Assert.True(Step(300, Target(15.2)).HoldW);
        var noise = Step(500, Target(89, kind: StandaloneRipple));
        Assert.Null(noise.TapKey);
        Assert.False(noise.HoldW);
        var turn = Step(1000, Target(7, 291, kind: StandaloneRipple), 299);
        Assert.True(turn.MouseDx < 0);
        Assert.Null(turn.TapKey);
        var press = Step(1160, camera: 291);
        Assert.Equal('W', press.TapKey);
        Assert.Equal(7, press.TapDistance);
        Assert.Equal(1025, press.TapMs);
        var busy = _navigator.Step(3000, "主界面", [Target(8, 90)], 0, 1, 1, tapInProgress: true);
        Assert.Null(busy.TapKey);
        Assert.False(busy.HoldW);
        Assert.Equal(0, busy.MouseDx);
        Assert.True(Step(5000, Target(2, kind: StandaloneRipple)).Arrived);
    }

    [Fact]
    public void FarLoss_DoesNotEnterAdjustment()
    {
        Assert.True(Step(300, Target(32)).HoldW);
        var continuing = Step(600);
        Assert.True(continuing.HoldW);
        Assert.Null(continuing.TapKey);
        Assert.Equal("停车等待目标恢复", Step(2800).State);
        Assert.Equal("追踪目标丢失", Step(8800).State);
    }

    private static void PlaceIcon(Mat frame, string name, int left, int top)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker", "Assets", "1920x1080", name + ".png");
        using var icon = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(icon.Empty());
        using var area = new Mat(frame, new Rect(left, top, icon.Width, icon.Height));
        icon.CopyTo(area);
    }

    [Fact]
    public void OldStarIconsAreNotBulls()
    {
        using var detector = new MapTargetDetector();
        using var map = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(180));
        MarkerPanelTests.PlaceOldIcon(map, "MapStar", 800, 500);
        MarkerPanelTests.PlaceOldIcon(map, "MapStarLayer", 910, 500);
        MarkerPanelTests.PlaceOldIcon(map, "MapStarSelected", 1020, 500);
        Assert.DoesNotContain(detector.DetectForPlacement(map, new Point(800, 500)), hit => hit.Kind == Bull);
        using var mini = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(160));
        MarkerPanelTests.PlaceOldIcon(mini, "MiniStar", 65, 100);
        MarkerPanelTests.PlaceOldIcon(mini, "MiniStarLayer", 150, 100);
        Assert.DoesNotContain(detector.Detect(mini, false, new Rect(0, 0, 212, 212), 0), hit => hit.Kind == Bull);
    }

    [Fact]
    public void SingleRealFrameCannotLockEitherOfTwoBulls()
    {
        // 同一张实拍截图中右下角牛头在 30 px 之外，另一处近身牛头没有追踪环。
        static string Sample([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "Samples", "TwoMiniBulls.png");
        using var image = Cv2.ImRead(Sample(), ImreadModes.Grayscale);
        Assert.False(image.Empty());
        using var detector = new MapTargetDetector();
        var hits = detector.Detect(image, false, new Rect(0, 0, 212, 212), 0);
        var bulls = hits.Where(t => t.Kind == Bull).OrderBy(t => t.X).ToArray();
        Assert.Equal(2, bulls.Length);
        Assert.Equal((126, 121), (bulls[0].X, bulls[0].Y));
        Assert.Equal((155, 148), (bulls[1].X, bulls[1].Y));
        Assert.DoesNotContain(bulls, t => t.Tracking);
    }

    [Theory]
    [InlineData(45, 220)]
    [InlineData(210, 80)]
    public void ConfirmationUsesCurrentProjectionDespiteBackgroundChanges(int previousGray, int currentGray)
    {
        using var detector = new MapTargetDetector();
        using var map = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(previousGray));
        var movement = new MarkerMovement("walk", false);
        var original = new MarkerProjection(800, 500, 1, 1);
        var current = original with { OffsetX = 840, OffsetY = 520 };
        var before = detector.DetectForPlacement(map, original.Project(default));
        Assert.Equal(MarkerStep.Create, MarkerPlacement.Decide(default, movement, original, before, 1920, 1080).Step);
        map.SetTo(Scalar.All(currentGray));
        PlaceIcon(map, "MapBull", 822, 500);
        var projected = current.Project(default);
        var hits = detector.DetectForPlacement(map, projected);
        var choice = MarkerPlacement.Decide(default, movement, current, hits, 1920, 1080, []);
        Assert.Equal(MarkerStep.Reuse, choice.Step);
        Assert.Equal(projected, choice.Pixel);
    }

    [Fact]
    public void LayerIconsUseBodyCenterWithoutDuplicatingOverlappingTemplates()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        MarkerPanelTests.PlaceSample(image, "MapBadgeLight", 325, 427);
        PlaceIcon(image, "MapStatueCore", 357, 427);
        PlaceIcon(image, "MapWaypointCore", 450, 550);
        string[] statues = ["MapStatueLayer", "MapStatueLayerBlue", "MapStatueLockedLayer"];
        string[] waypoints = ["MapWaypointLayer", "MapWaypointLockedLayer", "MapWaypointLayerBlue", "MapWaypointLockedLayerBlue"];
        for (int i = 0; i < statues.Length; i++) PlaceIcon(image, statues[i], 600 + 100 * i, 410);
        for (int i = 0; i < waypoints.Length; i++) PlaceIcon(image, waypoints[i], 600 + 100 * i, 600);

        using var detector = new MapTargetDetector();
        var hits = detector.Detect(image, true, default, 0);
        Assert.Equal(10, hits.Count);
        void Check(string kind, int x, int y) =>
            Assert.Single(hits, t => t.Kind == kind && Math.Abs(t.X - x) <= 1 && Math.Abs(t.Y - y) <= 1);
        Check(Bull, 325, 427);
        Check(Statue, 368, 453);
        Check(Waypoint, 462, 568);
        for (int i = 0; i < statues.Length; i++) Check(Statue, 614 + 100 * i, 427);
        for (int i = 0; i < waypoints.Length; i++) Check(Waypoint, 611 + 100 * i, 614);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true, "邻圆")]
    [InlineData(true, true, "浅色连接")]
    [InlineData(true, false, "浅色连接")]
    [InlineData(true, true, "粘连")]
    [InlineData(true, true, "缺角")]
    [InlineData(true, true, "实心")]
    [InlineData(true, true, "错位")]
    public void MiniLightBullRequiresWhiteShapeAndAssociatedWave(bool white, bool ring, string variant = "")
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(155));
        PlaceIcon(image, "MiniBull", 111, 76);
        // 用双色背景干扰完整图标匹配。整体变暗的对照组没有白色轮廓。
        using var patch = new Mat(image, new Rect(111, 76, 24, 24));
        using var mask = new Mat();
        bool connected = variant is "浅色连接" or "粘连";
        Cv2.Threshold(patch, mask, 225, 255, ThresholdTypes.Binary);
        patch.SetTo(Scalar.All(white ? 214 : 179));
        using var left = new Mat(patch, new Rect(0, 0, 12, 24));
        left.SetTo(Scalar.All(white ? 158 : 123));
        patch.SetTo(Scalar.All(white ? 255 : 220), mask);
        // 保留中心暗菱形。只有实心亮斑这一负例覆盖菱形。
        Cv2.Rectangle(image, new Rect(122, 86, 3, 3), Scalar.All(variant == "实心" ? 255 : 125), -1);
        if (variant == "邻圆" || connected) Cv2.Circle(image, 103, 88, 8, Scalar.All(255), 1);
        if (connected) Cv2.Rectangle(image, new Rect(111, 88, 5, 1), Scalar.All(variant == "浅色连接" ? 230 : 231), -1);
        if (variant == "缺角") Cv2.Rectangle(image, new Rect(112, 76, 7, 8), Scalar.All(155), -1);
        if (ring) Cv2.Circle(image, variant == "错位" ? 129 : 123, 88, 22, Scalar.All(255), 2, LineTypes.AntiAlias);

        using var detector = new MapTargetDetector();
        var hits = detector.Detect(image, false, new Rect(0, 0, 212, 212), 300);
        if (white && ring && (variant is "" or "邻圆" or "浅色连接"))
        {
            var bull = Assert.Single(hits, t => t.Kind == Bull);
            Assert.True(bull.Supplemental && bull.Tracking);
            Assert.NotNull(bull.Wave);
            Assert.Equal((123, 88), (bull.X, bull.Y));
            Assert.InRange(bull.Score, .88, 1.0);
        }
        else
        {
            Assert.DoesNotContain(hits, t => t.Kind == Bull);
            var command = _navigator.Step(300, "主界面", hits, 0, 1, 1);
            Assert.Equal("等待追踪波纹", command.State);
        }
    }

    [Theory]
    [InlineData(Bull)]
    [InlineData(Statue)]
    public void MiniOriginalWaveHasPriorityOverStrongerLightBull(string kind)
    {
        var original = Target(12, kind: kind) with { Tracking = false };
        var light = Target(26) with { Supplemental = true, Tracking = false };
        light.Wave = light.Wave! with { Coverage = .99 };
        Assert.Same(original, SelectMiniTarget([light, original], 1));
    }

    [Fact]
    public void MiniOffCenterLightBullCannotSuppressStandaloneRippleOrStartNavigation()
    {
        var pulse = Target(6, kind: StandaloneRipple);
        var light = Target(26) with { Supplemental = true, Tracking = false };
        light.Wave = light.Wave! with { Coverage = .99 };
        Assert.Same(pulse, SelectMiniTarget([light, pulse], 1));
        Assert.Equal("等待追踪波纹", Step(300, pulse).State);
    }

    [Fact]
    public void MiniConcentricLightBullNeedsItsOwnConfirmedWave()
    {
        var pulse = Target(6, kind: StandaloneRipple) with { Tracking = false };
        var light = Target(8) with { Supplemental = true, Tracking = false };
        var far = Target(26) with { Supplemental = true, Tracking = false };
        far.Wave = far.Wave! with { Coverage = .99 };
        Assert.Same(light, SelectMiniTarget([far, light, pulse], 1));
        Assert.Same(pulse, SelectMiniTarget([light, pulse], .5));
        light.Wave = null;
        Assert.Same(pulse, SelectMiniTarget([light, pulse], 1));
        Assert.Null(SelectMiniTarget([light], 1));
    }

    [Fact]
    public void MiniLightBullsRequireUniqueConcentricWave()
    {
        var first = Target(6) with { Supplemental = true, Tracking = false };
        var second = Target(24) with { Supplemental = true, Tracking = false };
        second.Wave = second.Wave! with { Coverage = .99 };
        Assert.Null(SelectMiniTarget([first, second], 1));

        var pulse = Target(6, kind: StandaloneRipple) with { Tracking = false };
        Assert.Same(first, SelectMiniTarget([first, second, pulse], 1));
        var ambiguous = Target(7) with { Supplemental = true, Tracking = false };
        Assert.Same(pulse, SelectMiniTarget([first, ambiguous, pulse], 1));

        first.Wave = first.Wave! with { X = first.X + 3 };
        Assert.Null(SelectMiniTarget([first], 1));
        Assert.Same(pulse, SelectMiniTarget([first, pulse], 1));
    }

    [Fact]
    public void MiniOrdinaryBullKeepsPriorityWhenWhiteShapeAlsoMatches()
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(38));
        PlaceIcon(image, "MiniBull", 111, 76);
        Cv2.Circle(image, 123, 88, 22, Scalar.All(255), 2, LineTypes.AntiAlias);
        using var detector = new MapTargetDetector();
        var bull = Assert.Single(detector.Detect(image, false, new Rect(0, 0, 212, 212), 300), t => t.Kind == Bull);
        Assert.True(bull.Tracking);
        Assert.False(bull.Supplemental);
    }

    [Theory]
    [InlineData("MapBadgeLight")]
    [InlineData("MapBadgeDark")]
    public void RealLayerBullUsesOriginalCenterAtSearchBoundary(string sample)
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        MarkerPanelTests.PlaceSample(image, sample, 857, 500);
        MarkerPanelTests.PlaceSample(image, sample, 700, 500);
        using var detector = new MapTargetDetector();
        var hits = detector.DetectForPlacement(image, new Point(800, 500));
        // 圈外旧点仍须保留用于保存后排除，但不参与圈内计数。
        Assert.Contains(hits, t => t.Kind == Bull && t.X == 700 && t.Y == 500);
        var bull = Assert.Single(hits, t => t.Kind == Bull && t.X > 800);
        Assert.Equal((857, 500), (bull.X, bull.Y));
        Assert.False(bull.Supplemental);
    }

    [Theory]
    [InlineData("MiniBadgeLight", 66, 25)]
    [InlineData("MiniBadgeDark", 16, 100)]
    public void MiniLayerBullUsesBodyForDirection(string sample, int x, int y)
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(38));
        MarkerPanelTests.PlaceSample(image, sample, x, y);
        using var detector = new MapTargetDetector();
        var rect = new Rect(0, 0, 212, 212);
        var bull = Assert.Single(detector.Detect(image, false, rect, 0), t => t.Kind == Bull);
        Assert.Equal((x, y), (bull.X, bull.Y));
        Assert.False(bull.Supplemental);
        Assert.InRange(bull.Distance!.Value, 89, 91);
    }

    [Theory]
    [InlineData("MiniStatueLayer", 170, 43)]
    [InlineData("MiniStatueLayerLight", 180, 55)]
    public void MiniLayerStatueUsesBodyCenterEvenAtEdge(string template, int x, int y)
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(38));
        PlaceIcon(image, template, x - 10, y - 15);
        using var detector = new MapTargetDetector();
        var rect = new Rect(0, 0, 212, 212);
        var statue = Assert.Single(detector.Detect(image, false, rect, 0));
        Assert.Equal((Statue, x, y), (statue.Kind, statue.X, statue.Y));
        Assert.True(statue.Edge);
    }

    [Theory]
    [InlineData('W', GIActions.MoveForward)]
    [InlineData('S', GIActions.MoveBackward)]
    [InlineData('A', GIActions.MoveLeft)]
    [InlineData('D', GIActions.MoveRight)]
    public async Task Tap_CancellationReleasesExactlyTheBoundKey(char direction, GIActions expected)
    {
        using var cancel = new CancellationTokenSource();
        var keyboard = new RecordingKeyboard();
        var binding = User32.VK.VK_I;
        using var keys = new MarkerWalker.MovementKeys(keyboard, action =>
        {
            Assert.Equal(expected, action);
            return binding;
        }, () => 0);
        var tap = keys.TapAsync(direction, 2100, cancel.Token);
        Assert.Equal([User32.VK.VK_I], keyboard.Down);
        Assert.Empty(keyboard.Up);
        binding = User32.VK.VK_J;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tap);
        Assert.Equal([User32.VK.VK_I], keyboard.Up);
        Assert.Null(keys.LastTapHeldMs);
    }

    // 暂停等待前必须先释放持续移动和短按，等待期间取消不得继续发送操作。
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseReleasesMovementBeforeWaiting(bool cancelDuringWait)
    {
        using var cancel = new CancellationTokenSource();
        var keyboard = new RecordingKeyboard();
        using var keys = new MarkerWalker.MovementKeys(keyboard, _ => User32.VK.VK_I, () => 0);
        keys.SetForward(true, limit: new(2500, 2500));
        bool tapEnded = false, waited = false;
        var pause = MarkerWalker.WaitForResumeAsync(keys, () =>
        {
            Assert.Equal([User32.VK.VK_I], keyboard.Up);
            tapEnded = true;
            return Task.CompletedTask;
        }, (ms, token) =>
        {
            Assert.True(tapEnded);
            Assert.Equal(100, ms);
            Assert.Equal(cancel.Token, token);
            waited = true;
            if (cancelDuringWait) cancel.Cancel();
            return Task.CompletedTask;
        }, cancel.Token);
        if (cancelDuringWait) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause);
        else await pause;
        Assert.True(waited);
        Assert.False(keys.Walking);
        Assert.Single(keyboard.Down);
    }

    [Fact]
    public void ContinuousMovementReleasesOriginalForwardAndSprintBindings()
    {
        var keyboard = new RecordingKeyboard();
        using var cancel = new CancellationTokenSource();
        using var keys = new MarkerWalker.MovementKeys(keyboard, action => cancel.IsCancellationRequested
            ? User32.VK.VK_J : action switch
        {
            GIActions.MoveForward => User32.VK.VK_I,
            GIActions.SprintMouse => User32.VK.VK_XBUTTON1,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        }, () => 0);
        keys.SetForward(true, true, limit: new(2500, 2500));
        keys.SetForward(true, true, limit: new(2500, 2500));
        Assert.Equal([User32.VK.VK_I, User32.VK.VK_XBUTTON1], keyboard.Down);
        cancel.Cancel();
        keys.SetForward(false, false, cancel.Token);
        keys.SetForward(false);
        Assert.Throws<OperationCanceledException>(() => keys.SetForward(true, true, cancel.Token));
        Assert.Equal(2, keyboard.Down.Count);
        Assert.Equal([User32.VK.VK_XBUTTON1, User32.VK.VK_I], keyboard.Up);
    }

    [Fact]
    public void Inertia_TripleLayerStopsInsideContinuityWindow()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false, 40));
        node.Step(0, "主界面", [], 0, 1, 1);
        var start = node.Step(300, "主界面", [Target(72)], 0, 1, 1);
        Assert.Equal(3, node.LayerScale);
        Assert.Equal(1714, start.Limit.Remaining(300, 0));
        Assert.True(node.Step(2013, "主界面", [], 0, 1, 1).HoldW);
        Assert.False(node.Step(2014, "主界面", [], 0, 1, 1).HoldW);
        Assert.True(node.Step(2400, "主界面", [Target(54)], 0, 1, 1).HoldW);
        Assert.Equal("追踪目标变化", node.Step(2600, "主界面", [Target(32)], 0, 1, 1).State);
    }

    [Fact]
    public void ForwardDeadline_RejectsStaleFramesAndCountsActualHolds()
    {
        long now = 700;
        var keyboard = new RecordingKeyboard();
        using var keys = new MarkerWalker.MovementKeys(keyboard, _ => User32.VK.VK_I, () => now);
        var first = Step(300, Target(11.5));
        keys.SetForward(true, limit: first.Limit);
        now = 1100;
        keys.SetForward(false);
        now = 1500;
        var resumed = _navigator.Step(now, "主界面", [], 0, 1, 1, heldMs: keys.Sample().Held);
        Assert.True(resumed.HoldW);
        keys.SetForward(true, limit: resumed.Limit);
        now = 2099;
        var stale = _navigator.Step(now, "主界面", [], 0, 1, 1, heldMs: keys.Sample().Held);
        Assert.True(stale.HoldW);
        now = 2100;
        keys.CheckDeadline();
        Assert.False(keys.Walking);
        now = 2300;
        keys.SetForward(true, limit: stale.Limit, input: () => Assert.Fail("过期帧不能发出额外操作"));
        Assert.Equal(2, keyboard.Down.Count);
        Assert.Equal(2, keyboard.Up.Count);
        var sample = keys.Sample();
        Assert.Equal(1000, sample.Held);
        Assert.Equal(2100L, sample.ExpiredAt);
        Assert.Equal("追踪目标丢失", _navigator.Step(8100, "主界面", [], 0, 1, 1,
            heldMs: sample.Held, expiredAt: sample.ExpiredAt).State);
    }

    [Fact]
    public void ForwardDeadline_AFrameSampledBeforeTimeoutCannotRestartExpiredMovement()
    {
        long now = 300;
        var keyboard = new RecordingKeyboard();
        using var keys = new MarkerWalker.MovementKeys(keyboard, _ => User32.VK.VK_I, () => now);
        keys.SetForward(true, limit: Step(now, Target(50)).Limit);
        now = 2799;
        var sample = keys.Sample();
        var stale = _navigator.Step(now, "主界面", [], 0, 1, 1, heldMs: sample.Held);
        Assert.True(stale.HoldW);
        now = 2800;
        keys.CheckDeadline();
        Assert.Single(keyboard.Up);
        now = 2999;
        keys.SetForward(stale.HoldW, limit: stale.Limit);
        Assert.Single(keyboard.Down);
        Assert.False(keys.Walking);
        Assert.Equal(2500, keys.Sample().Held);
    }

    [Fact]
    public async Task ForwardDeadline_OldCallbackCannotReleaseRenewedOrTappedKey()
    {
        long now = 300;
        var keyboard = new RecordingKeyboard();
        using var keys = new MarkerWalker.MovementKeys(keyboard, _ => User32.VK.VK_I, () => now);
        keys.SetForward(true, limit: Step(now, Target(50)).Limit);
        now = 2500;
        keys.SetForward(true, limit: Step(now, Target(44)).Limit);
        now = 2800;
        keys.CheckDeadline();
        Assert.True(keys.Walking);
        keys.SetForward(false);
        using var cancel = new CancellationTokenSource();
        var tap = keys.TapAsync('W', 2000, cancel.Token);
        now = 5100;
        keys.CheckDeadline();
        Assert.Single(keyboard.Up);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tap);
        Assert.Equal(2, keyboard.Up.Count);
    }

    [Fact]
    public async Task ForwardDeadline_ReleasesWithoutAnotherFrameAndOnCancellation()
    {
        var keyboard = new RecordingKeyboard();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var keys = new MarkerWalker.MovementKeys(keyboard,
            action => action == GIActions.MoveForward ? User32.VK.VK_I : User32.VK.VK_XBUTTON1,
            () => clock.ElapsedMilliseconds);
        using var cancel = new CancellationTokenSource();
        using var registration = cancel.Token.Register(keys.Cancel);
        keys.SetForward(true, true, limit: new(clock.ElapsedMilliseconds + 100, 2500));
        while (keys.Walking && clock.ElapsedMilliseconds < 2000) await Task.Delay(10);
        Assert.False(keys.Walking);
        Assert.Equal([User32.VK.VK_XBUTTON1, User32.VK.VK_I], keyboard.Up);
        keys.SetForward(true, limit: new(clock.ElapsedMilliseconds + 2500, 5000));
        cancel.Cancel();
        Assert.False(keys.Walking);
        Assert.Equal(3, keyboard.Up.Count);
    }

    [Fact]
    public void PlainWalkUsesMeasuredRingsAndResetsAfterPause()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        NodeCommand See(long time, int px) => node.Step(time, "主界面", [Target(px)], 0, 1, 1,
            heldMs: time - 300, plainSince: 300);
        See(800, 20);
        See(950, 19);
        Assert.Equal(3.5, node.ForwardSpeed);
        var move = See(2800, 14);
        Assert.Equal(3.325, node.ForwardSpeed, 3);
        Assert.Equal(1804, move.Limit.Remaining(2800, 2500));
        Assert.Equal(3.3, node.TapSpeed);
        node.Step(3000, "暂停", [], null, null, 1);
        node.Step(3100, "主界面", [], 0, 1, 1);
        Assert.Equal(3.5, node.ForwardSpeed);
    }

    [Theory]
    [InlineData(800, 18, 0, 300)] // 短帧
    [InlineData(2000, 19, 0, 300)] // 受阻
    [InlineData(2000, 10, 0, 300)] // 异常高速
    [InlineData(2000, 16, 0, 1300)] // 中途松键
    [InlineData(2000, 16, 0, null)] // 非纯 W
    [InlineData(2000, 16, 50, 300)] // 镜头突变
    public void PlainWalkRejectsBadIntervals(int end, int px, int heading, int? since)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(700, "主界面", [Target(20)], 0, 1, 1, heldMs: 400, plainSince: 300);
        node.Step(end, "主界面", [Target(px)], heading, 1, 1, heldMs: end - 300, plainSince: since);
        Assert.Equal(3.5, node.ForwardSpeed);
    }

    [Theory]
    [InlineData("walk")]
    [InlineData("run")]
    [InlineData("dash")]
    public void ForwardTapLearnsFromActualDurationBeforeNextPress(string mode)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, false) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        var first = node.Step(300, "主界面", [Target(8)], 0, 1, 1);
        Assert.Equal(2000, first.TapMs);
        node.TapReleased(2430, 2050);
        var next = node.Step(2600, "主界面", [Target(3)], 0, 1, 1);
        Assert.Equal(3.3 * .65 + 5d / 2.05 * .35, node.TapSpeed, 6);
        Assert.Equal(3.5, node.ForwardSpeed);
        Assert.Equal((int)Math.Round(1800 / node.TapSpeed), next.TapMs);
        Assert.False(next.Arrived);
        Assert.Equal(3.3, new SingleNodeNavigator(0, new MarkerMovement(mode, false) { IsPath = true }).TapSpeed);
    }

    [Theory]
    [InlineData(180, 2000)]
    [InlineData(90, 2000)]
    [InlineData(0, null)]
    [InlineData(0, 100)]
    public void ForwardTapIgnoresOvershootSidewaysOrMissingHold(int angle, int? duration)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("dash", false) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(300, "主界面", [Target(8)], 0, 1, 1);
        node.TapReleased(2400, duration);
        node.Step(2550, "主界面", [Target(3, angle)], 0, 1, 1);
        Assert.Equal(3.3, node.TapSpeed);
    }

    [Fact]
    public void MultiLayerPathKeepsOriginalForwardTap()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false, 25) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(300, "主界面", [Target(30)], 0, 1, 1);
        Assert.Equal(2, node.LayerScale);
        node.Step(1000, "主界面", [Target(18)], 0, 1, 1);
        Assert.Equal(1150, node.Step(2000, "主界面", [Target(8)], 0, 1, 1).TapMs);
    }

    [Fact]
    public void WTapRejectsCameraJumpEvenIfHeadingReturns()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        node.Step(300, "主界面", [Target(8)], 0, 1, 1);
        node.Step(800, "主界面", [], 80, 1, 1, tapInProgress: true);
        node.TapReleased(2400, 2000);
        node.Step(2600, "主界面", [Target(3)], 0, 1, 1);
        Assert.Equal(3.3, node.TapSpeed);
    }

    [Theory]
    [InlineData("walk", true, 0)]
    [InlineData("fly", false, 0)]
    [InlineData("swim", false, 0)]
    [InlineData("jump", false, 0)]
    [InlineData("walk", false, 90)]
    public void OtherModesAndOtherKeysKeepOriginalDuration(string mode, bool precise, int angle)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, precise) { IsPath = true });
        node.Step(0, "主界面", [], 0, 1, 1);
        Assert.Equal(1150, node.Step(300, "主界面", [Target(8, angle)], 0, 1, 1).TapMs);
    }

    private sealed class RecordingKeyboard : IKeyboardInput
    {
        public List<User32.VK> Down { get; } = [];
        public List<User32.VK> Up { get; } = [];
        public IKeyboardInput KeyDown(User32.VK key) { Down.Add(key); return this; }
        public IKeyboardInput KeyUp(User32.VK key) { Up.Add(key); return this; }
        public IKeyboardInput KeyPress(User32.VK key) => throw new NotSupportedException();
        public IKeyboardInput Sleep(int ms) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(5, -13)]
    [InlineData(7, 18)]
    [InlineData(8, -8)]
    [InlineData(0, 0)]
    [InlineData(-68, 28)]
    [InlineData(89, 0)]
    public void MiniRipple_FindsCircleWithoutIcon(int dx, int dy)
    {
        using var mini = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(45));
        Cv2.Circle(mini, 106 + dx, 106 + dy, 24, Scalar.All(170), 2, LineTypes.AntiAlias);
        var wave = FindMiniRipple(mini, new Rect(62, 19, 212, 212), 1);
        Assert.NotNull(wave);
        Assert.InRange(wave.X, 168 + dx - 1, 168 + dx + 1);
        Assert.InRange(wave.Y, 125 + dy - 1, 125 + dy + 1);
        Assert.InRange(wave.Distance!.Value, Math.Sqrt(dx * dx + dy * dy) - 1.5, Math.Sqrt(dx * dx + dy * dy) + 1.5);
    }
}
