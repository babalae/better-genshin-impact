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

    private static MapTarget Target(double distance, double angle = 0, bool wave = true, string kind = Star) =>
        new(kind, 168 + (int)distance, 125, kind == Star ? 20 : 0, 22, .92)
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
        var star = Target(distance, 1);
        NodeCommand Observe(long time, float heading, float confidence = 1)
        {
            var command = node.Step(time, "主界面", [star], heading, confidence, 1);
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
    public void OrientationCannotUseIndependentRingStaleStarOrPrePauseConfirmation()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", true, FacingOnly: true));
        var star = Target(7);
        var pulse = Target(7, kind: StandaloneRipple);
        NodeCommand Frame(long now, MapTarget target) => node.Step(now, "主界面", [target], 0, 1, 1);
        Frame(0, star);
        Assert.False(Frame(300, pulse).Finished);
        Assert.False(Frame(450, star).Finished);
        Assert.False(Frame(600, Target(7, wave: false)).Finished);
        Assert.False(Frame(750, pulse).Finished);
        Assert.False(Frame(780, star).Finished);
        node.Step(800, "暂停", [], null, null, 1);
        Frame(900, star);
        Assert.False(Frame(1150, star).Finished);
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
        var star = Target(40, 1);
        node.Step(0, "主界面", [], 0, 1, 1);
        // 朝向星标的误差只有 1°，但相对原节点误差 2.5°，仍需转动。
        Assert.True(node.Step(300, "主界面", [star], 2, 1, 1).MouseDx < 0);
        Assert.False(node.Step(450, "主界面", [star], 0, 1, 1).Finished);
        var gap = node.Step(1200, "主界面", [], gapHeading, 1, 1);
        Assert.False(gap.Finished || gap.HoldW);
        Assert.Equal(0, gap.MouseDx);
        Assert.Equal(expected, node.Step(2450, "主界面", [star], 0, 1, 1).Arrived);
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
        // 先锁定六角星，再模拟蓝箭头遮住图标。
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
    public void UnconfirmedCornerStarCannotReplaceOccludedTarget(int y, double distance, double angle)
    {
        // 两个角上的旧星都偏移约 27.6 像素，第二颗到小地图中心的距离却只增加 12.2。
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
    public void UnconfirmedStarCannotReplaceLockEvenWithinTwentyNormalizedPixels(int width, int dx, int dy)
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
    public void UnconfirmedStarAtTwentyPixelsDoesNotExtendTrackingWindow()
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
    public void Inertia_StandalonePulseRefreshesPositionButOnlyVisibleStarRestoresBoost(string mode)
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
        Assert.Null(node.StoppedStar(3300));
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
    private static List<MapTarget> StoppedFrame(MapTargetDetector detector, MapTarget star, int time, int radius,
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
        detector.RecoverStoppedStar(image, hits, new Rect(62, 19, (int)(212 * scale), (int)(212 * scale)), scale, time, star);
        return hits;
    }

    [Theory]
    [InlineData("dash")]
    [InlineData("run")]
    [InlineData("jump")]
    [InlineData("fly")]
    public void StoppedStar_RecoversA04WithForwardOnly(string mode)
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement(mode, true));
        node.Step(0, "主界面", [], 93, 1, 1);
        var star = Target(19.1, 96) with { X = 166, Y = 144, Wave = new Ripple(166, 145, 31, .646, 20.1, 95.7) };
        node.Step(2605, "主界面", [star], 93, 1, 1);
        Assert.True(node.Step(4991, "主界面", [], 93, 1, 1).HoldW);
        Assert.Null(node.StoppedStar(5105));
        Assert.Equal("停车等待目标恢复", node.Step(5105, "主界面", [], 93, 1, 1).State);
        using var detector = new MapTargetDetector();
        Assert.Empty(StoppedFrame(detector, Assert.IsType<MapTarget>(node.StoppedStar(6077)), 6077, 18));
        var hits = StoppedFrame(detector, Assert.IsType<MapTarget>(node.StoppedStar(6282)), 6282, 26);
        Assert.True(Assert.Single(hits).RecoveryOnly);
        var command = node.Step(6282, "主界面", hits, 93, 1, 1);
        Assert.Equal(15.1, command.Distance);
        Assert.True(command.HoldW);
        Assert.False(command.Dash || command.Jump || command.HoldSprint || command.Arrived);
        Assert.Null(command.TapKey);
        Assert.Null(node.StoppedStar(6300));
        var old = star with { Tracking = false, Wave = null };
        var continued = node.Step(6500, "主界面", [old], 93, 1, 1);
        Assert.True(continued.HoldW);
        Assert.Equal(command.Distance, continued.Distance);
        Assert.Equal(command.Bearing, continued.Bearing);
        Assert.False(continued.Dash || continued.Jump || continued.HoldSprint || continued.Arrived);
        var ambiguous = node.Step(6700, "主界面", [old, old with { X = 175 }], 93, 1, 1);
        Assert.True(ambiguous.HoldW);
        Assert.False(ambiguous.Dash || ambiguous.Jump || ambiguous.HoldSprint);
        Assert.Equal(command.Bearing, ambiguous.Bearing);
        var next = node.Step(6900, "主界面", [star], 93, 1, 1);
        Assert.True(next.Dash || next.Jump || next.HoldSprint);
    }

    [Fact]
    public void StoppedStar_RecoveryCannotChainOrExtendTheWindow()
    {
        Step(300, Target(19));
        Step(2800);
        var recovered = Target(15, kind: StandaloneRipple) with { RecoveryOnly = true };
        Assert.True(Step(3000, recovered).HoldW);
        var old = Target(7, wave: false) with { Tracking = false };
        Assert.True(Step(4999, old).HoldW);
        Assert.Equal("停车等待目标恢复", Step(5000, old).State);
        Assert.Null(_navigator.StoppedStar(5500));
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
    public void StoppedStar_RequiresConcentricExpansion(int delay, int radius, int x, int y, int scale, bool accepted)
    {
        using var detector = new MapTargetDetector();
        var star = Target(19.1) with { X = 62 + 104 * scale, Y = 19 + 125 * scale };
        Assert.Empty(StoppedFrame(detector, star, 5000, 18, scale: scale));
        Assert.Equal(accepted, StoppedFrame(detector, star, 5000 + delay, radius, x, y, scale).Count == 1);
    }

    [Theory]
    [InlineData(12, 8)]  // 已进入微调范围
    [InlineData(16, 16)] // 没有靠近
    [InlineData(16, 18)] // 远离
    [InlineData(16, 13)] // 轴向各偏移 3，实际超过 4
    public void StoppedStar_RejectsUnsafeCenters(int distance, int observed)
    {
        using var detector = new MapTargetDetector();
        var star = Target(distance);
        int y = observed == 13 ? 128 : 125;
        Assert.Empty(StoppedFrame(detector, star, 5000, 18, 168 + observed, y));
        Assert.Empty(StoppedFrame(detector, star, 5200, 26, 168 + observed, y));
    }

    [Fact]
    public void StoppedStar_RejectsCompetitionAndStaleHistory()
    {
        using var detector = new MapTargetDetector();
        var star = Target(19.1) with { X = 166, Y = 144 };
        foreach (var other in new[] { Target(30, wave: false) with { Supplemental = true, Tracking = false },
                     Target(30, kind: Statue), Target(30, kind: StandaloneRipple) })
        {
            detector.Reset();
            Assert.Empty(StoppedFrame(detector, star, 5000, 18));
            Assert.Same(other, Assert.Single(StoppedFrame(detector, star, 5100, 22, other: other)));
            Assert.Empty(StoppedFrame(detector, star, 5200, 26));
        }
        detector.Reset();
        Assert.Empty(StoppedFrame(detector, star, 5300, 18));
        Assert.Empty(StoppedFrame(detector, star with { }, 5500, 26));
        Assert.Empty(StoppedFrame(detector, star, 5700, 18));
        detector.Reset();
        Assert.Empty(StoppedFrame(detector, star, 5900, 26));
        Assert.Null(_navigator.StoppedStar(300));
        Step(300, star);
        Step(2800);
        Assert.Same(star, _navigator.StoppedStar(8799));
        Assert.Null(_navigator.StoppedStar(8800));
        Assert.Equal("追踪目标丢失", Step(8800).State);
    }

    [Fact]
    public void StoppedStar_CannotResumeAfterPauseOrFromAnUnconfirmedIcon()
    {
        Step(300, Target(19));
        Step(500, Target(17, wave: false));
        Step(2800);
        Assert.Equal(19d, _navigator.StoppedStar(2850)?.Distance);
        Step(2900, Target(16));
        Step(5400);
        Assert.NotNull(_navigator.StoppedStar(5450));
        _navigator.Step(5500, "暂停", [], null, null, 1);
        Assert.Null(_navigator.StoppedStar(5600));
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
    public void Adjust_LocalSearchRequiresRecentLockedStarAndStopsOnPause()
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
        foreach (var kind in new[] { Star, Statue, StandaloneRipple })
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
    public void LayerIconsUseBodyCenterWithoutDuplicatingOverlappingTemplates()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        PlaceIcon(image, "MapStarLayer", 310, 410);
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
        Check(Star, 325, 427);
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
    [InlineData(true, true, "空心")]
    [InlineData(true, true, "错位")]
    public void MiniLightStarRequiresWhiteShapeAndAssociatedWave(bool white, bool ring, string variant = "")
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(155));
        PlaceIcon(image, "MiniStar", 111, 76);
        // 两种背景下灰度相关性均约 0.831。整体变暗的对照组没有白色轮廓。
        using var patch = new Mat(image, new Rect(111, 76, 24, 24));
        using var mask = new Mat();
        bool connected = variant is "浅色连接" or "粘连";
        if (connected)
        {
            // 模拟亚像素偏移后的星形边缘，二值轮廓和主体灰度评分分别约为 0.895 和 0.883。
            using var shifted = new Mat();
            Cv2.GetRectSubPix(patch, patch.Size(), new Point2f(12, 11.875f), shifted);
            Cv2.Threshold(shifted, mask, 200, 255, ThresholdTypes.Binary);
        }
        else Cv2.Threshold(patch, mask, 225, 255, ThresholdTypes.Binary);
        patch.SetTo(Scalar.All(white ? 210 : 175));
        using var left = new Mat(patch, new Rect(0, 0, 12, 24));
        left.SetTo(Scalar.All(white ? 164 : 129));
        patch.SetTo(Scalar.All(white ? 255 : 220), mask);
        // 圆标白边侵入模板左缘，但没有碰到星形主体。
        if (variant == "邻圆" || connected) Cv2.Circle(image, 104, 88, 8, Scalar.All(255), 1);
        if (connected) Cv2.Rectangle(image, new Rect(113, 88, 5, 1), Scalar.All(variant == "浅色连接" ? 230 : 231), -1);
        if (variant == "缺角") Cv2.Rectangle(image, new Rect(120, 76, 7, 6), Scalar.All(155), -1);
        if (variant == "空心") Cv2.Rectangle(image, new Rect(122, 87, 3, 3), Scalar.All(155), -1);
        if (ring) Cv2.Circle(image, variant == "错位" ? 129 : 123, 88, 22, Scalar.All(255), 2, LineTypes.AntiAlias);

        using var detector = new MapTargetDetector();
        var hits = detector.Detect(image, false, new Rect(0, 0, 212, 212), 300);
        if (white && ring && (variant is "" or "邻圆" or "浅色连接"))
        {
            var star = Assert.Single(hits, t => t.Kind == Star);
            Assert.True(star.Supplemental && star.Tracking);
            Assert.NotNull(star.Wave);
            Assert.Equal((123, 88), (star.X, star.Y));
            if (connected) Assert.InRange(star.Score, .86, .899);
            else Assert.InRange(star.Score, .90, 1.0);
        }
        else
        {
            Assert.DoesNotContain(hits, t => t.Kind == Star);
            var command = _navigator.Step(300, "主界面", hits, 0, 1, 1);
            Assert.Equal("等待追踪波纹", command.State);
        }
    }

    [Theory]
    [InlineData(Star)]
    [InlineData(Statue)]
    public void MiniOriginalWaveHasPriorityOverStrongerLightStar(string kind)
    {
        var original = Target(12, kind: kind) with { Tracking = false };
        var light = Target(26) with { Supplemental = true, Tracking = false };
        light.Wave = light.Wave! with { Coverage = .99 };
        Assert.Same(original, SelectMiniTarget([light, original], 1));
    }

    [Fact]
    public void MiniOffCenterLightStarCannotSuppressStandaloneRippleOrStartNavigation()
    {
        var pulse = Target(6, kind: StandaloneRipple);
        var light = Target(26) with { Supplemental = true, Tracking = false };
        light.Wave = light.Wave! with { Coverage = .99 };
        Assert.Same(pulse, SelectMiniTarget([light, pulse], 1));
        Assert.Equal("等待追踪波纹", Step(300, pulse).State);
    }

    [Fact]
    public void MiniConcentricLightStarNeedsItsOwnConfirmedWave()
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
    public void MiniLightStarsRequireUniqueConcentricWave()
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
    public void MiniOrdinaryStarKeepsPriorityWhenWhiteShapeAlsoMatches()
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(38));
        PlaceIcon(image, "MiniStar", 111, 76);
        Cv2.Circle(image, 123, 88, 22, Scalar.All(255), 2, LineTypes.AntiAlias);
        using var detector = new MapTargetDetector();
        var star = Assert.Single(detector.Detect(image, false, new Rect(0, 0, 212, 212), 300), t => t.Kind == Star);
        Assert.True(star.Tracking);
        Assert.False(star.Supplemental);
    }

    [Fact]
    public void MiniLayerStarUsesBodyForDirection()
    {
        using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(38));
        PlaceIcon(image, "MiniStarLayer", 173, 45);
        using var detector = new MapTargetDetector();
        var rect = new Rect(0, 0, 212, 212);
        var star = Assert.Single(detector.Detect(image, false, rect, 0));
        Assert.Equal((Star, 180, 55), (star.Kind, star.X, star.Y));
        Assert.False(star.Supplemental);
        Assert.InRange(star.Distance!.Value, 89, 91);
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
