using System;
using System.IO;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

public class MarkerSnowDetectionTests
{
    private static readonly Rect Area = new(0, 0, 212, 212);

    [Theory]
    [InlineData(114)] // 实拍位置
    [InlineData(72)]  // 整体上移，让两枚牛头都进入远处弱候选范围
    public void SnowBullNeedsItsOwnExpandingRing(int row)
    {
        using var detector = new MapTargetDetector();
        MapTarget? Observe(string sample, int time, int x, int y)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(190));
            MarkerPanelTests.PlaceSample(image, sample, x, y);
            return detector.Detect(image, false, Area, time).SingleOrDefault(t => t.Tracking);
        }

        // 首轮丢失帧的牛头有完整亮环，但单帧和静止重复帧均不能锁定。
        Assert.Null(Observe("SnowBullLost", 0, 58, 120));
        Assert.Null(Observe("SnowBullLost", 150, 58, 120));
        detector.Reset();
        // 实拍第 495、496 帧右侧旧牛头分数更高，只有左侧目标的同心环在扩张。
        Assert.Null(Observe("SnowBulls21", 0, 83, row));
        var target = Assert.IsType<MapTarget>(Observe("SnowBulls26", 153, 83, row));
        Assert.Equal((Bull, 62, row, true), (target.Kind, target.X, target.Y, target.Supplemental));
        Assert.InRange(target.Score, .70, .879);
    }

    private static void WhiteBull(Mat image, int x, int y)
    {
        using var icon = Cv2.ImRead(Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker",
            "Assets", "1920x1080", "MiniBullShape.png"), ImreadModes.Grayscale);
        Assert.False(icon.Empty());
        using var patch = new Mat(image, new Rect(x - 12, y - 12, 24, 24));
        patch.SetTo(Scalar.All(255), icon);
        using var center = new Mat(patch, new Rect(11, 10, 3, 3));
        center.SetTo(Scalar.All(120));
    }

    [Theory]
    [InlineData(125)]
    [InlineData(147)]
    public void AdjacentBullsRequireOneExpandingRing(int y)
    {
        using var detector = new MapTargetDetector();
        MapTarget? Observe(int time, int target, int radius, bool both = false, bool hideLower = false)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(210));
            using var left = new Mat(image, new Rect(0, 0, 105, 212));
            left.SetTo(Scalar.All(155));
            foreach (int row in new[] { 125, 147 })
                if (both || row == target)
                    Cv2.Circle(image, row == 125 ? 106 : 103, row, radius, Scalar.All(225), 2, LineTypes.AntiAlias);
            WhiteBull(image, 106, 125);
            if (!hideLower) WhiteBull(image, 103, 147);
            return detector.Detect(image, false, Area, time).SingleOrDefault(t => t.Tracking);
        }

        Assert.Null(Observe(0, y, 19));
        Assert.Null(Observe(200, y, 19));
        var bull = Assert.IsType<MapTarget>(Observe(400, y, 26));
        Assert.Equal((Bull, y, true), (bull.Kind, bull.Y, bull.Supplemental));
        Assert.Null(Observe(800, 272 - y, 19));
        Assert.Null(Observe(1000, 272 - y, 26));
        detector.Reset();
        Assert.Null(Observe(1200, y, 19, true));
        Assert.Null(Observe(1400, y, 26, true));
        detector.Reset();
        Assert.Null(Observe(1600, 125, 19));
        Assert.Null(Observe(1800, 125, 19, hideLower: true));
        Assert.Equal(Bull, Observe(2000, 125, 26, hideLower: true)?.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyArrowSideOcclusionCanGuideRingSearch(bool arrowSide)
    {
        using var detector = new MapTargetDetector();
        using var seed = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(191));
        WhiteBull(seed, 106, 129);
        Cv2.Circle(seed, 106, 129, 24, Scalar.All(225), 2, LineTypes.AntiAlias);
        Assert.Single(detector.Detect(seed, false, Area, 0), t => t.Tracking && t.Kind == Bull);
        MapTarget? Observe(int time, int radius)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(210));
            using var left = new Mat(image, new Rect(0, 0, 106, 212));
            left.SetTo(Scalar.All(155));
            WhiteBull(image, 106, 124);
            Cv2.Rectangle(image, new Rect(99, arrowSide ? 113 : 131, 15, 3), Scalar.All(145), -1);
            Cv2.Circle(image, 42, 106, 26, Scalar.All(255), 2, LineTypes.AntiAlias);
            Cv2.Circle(image, 106, 124, radius, Scalar.All(225), 2, LineTypes.AntiAlias);
            return detector.Detect(image, false, Area, time).SingleOrDefault(t => t.Tracking);
        }

        Assert.Null(Observe(500, 19));
        Assert.Equal(arrowSide ? StandaloneRipple : null, Observe(700, 26)?.Kind);
    }

    [Theory]
    [InlineData(109, 26, true, true)]
    [InlineData(109, 19, true, false)]  // 固定环
    [InlineData(109, 26, false, false)] // 未获停车复核授权
    [InlineData(105, 26, true, false)]  // 离原圆心太远
    public void StoppedBullCanRecoverInsideAdjustmentRange(int y, int radius, bool stopped, bool expected)
    {
        using var detector = new MapTargetDetector();
        using var seed = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(191));
        WhiteBull(seed, 106, 118);
        Cv2.Circle(seed, 106, 118, 24, Scalar.All(225), 2, LineTypes.AntiAlias);
        var bull = Assert.Single(detector.Detect(seed, false, Area, 0), t => t.Tracking && t.Kind == Bull);
        MapTarget? Observe(int time, int r)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(191));
            // 固定亮环占住全图粗搜，近处牛头被箭头完全遮住。
            Cv2.Circle(image, 42, 106, 26, Scalar.All(255), 2, LineTypes.AntiAlias);
            Cv2.Circle(image, 106, y, r, Scalar.All(225), 2, LineTypes.AntiAlias);
            Assert.True(FindMiniRipple(image, Area, 1) is { X: >= 40 and <= 44, Y: >= 104 and <= 108 });
            return detector.Detect(image, false, Area, time, stoppedBull: stopped && time <= 3200 ? bull : null)
                .SingleOrDefault(t => t.Tracking);
        }

        Assert.Null(Observe(3000, 19));
        var hit = Observe(3200, radius);
        if (expected)
        {
            Assert.Equal(StandaloneRipple, hit!.Kind);
            Assert.False(hit.RecoveryOnly);
            Assert.InRange(hit.Wave!.Distance!.Value, 2, 5);
            // 已进入微调后，未经导航器授权不能只凭前次圆心补出下一圈。
            Assert.Null(Observe(4400, 19));
            Assert.Null(Observe(4600, 26));
        }
        else Assert.Null(hit);
    }

    [Theory]
    [InlineData("停车", 104, 25, true)]
    [InlineData("停车", 104, 18, false)] // 静止环
    [InlineData("停车", 105, 26, false)] // 偏离两像素
    [InlineData("未松键", 104, 25, false)]
    [InlineData("切换", 104, 25, false)]
    [InlineData("重置", 104, 25, false)]
    [InlineData("低置信", 104, 25, false)]
    public void BoundaryRingNeedsParkingAndSameAuthorization(string mode, int x, int radius, bool accepted)
    {
        using var detector = new MapTargetDetector();
        var node = new SingleNodeNavigator(0, new MarkerMovement("dash", false));
        node.Step(0, "主界面", [], 104, 1, 1);
        var bull = new MapTarget(Bull, 104, 116, 20, 22, .91)
        {
            Tracking = true, Distance = 10.2, Angle = 101, Wave = new Ripple(104, 116, 21, .91, 10.2, 101)
        };
        Assert.True(node.Step(300, "主界面", [bull], 104, 1, 1).HoldW);
        MapTarget Observe(int time, int center, int r, MapTarget? near)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(155));
            Cv2.Circle(image, center, 114, r, Scalar.All(225), 2, LineTypes.AntiAlias);
            return Assert.Single(detector.Detect(image, false, Area, time, nearBull: near), t => t.Tracking);
        }
        var first = Observe(500, x == 105 ? 103 : 104, 18, null);
        var stop = node.Step(500, "主界面", [first], 104, 1, 1);
        Assert.False(stop.HoldW || stop.Dash || stop.Jump || stop.Arrived);
        Assert.Null(stop.TapKey);
        var token = Assert.IsType<MapTarget>(stop.BoundaryBull);
        Assert.Same(token, node.NearSearch(700));
        if (mode != "未松键") detector.ParkedAtBoundary(token);
        if (mode == "重置") detector.Reset();
        var next = Observe(700, x, radius, mode == "切换" ? token with { } : token);
        var command = node.Step(700, "主界面", [next], 104, mode == "低置信" ? .1f : 1, 1);
        Assert.Equal(accepted, command.TapKey == 'W');
        Assert.False(command.HoldW || command.Dash || command.Jump || command.Arrived);
    }

    [Fact]
    public void BoundaryParkingDoesNotDriftOrRestartOnAlternatingRings()
    {
        foreach (int firstX in new[] { 105, 103 })
        {
            using var detector = new MapTargetDetector();
            var node = new SingleNodeNavigator(0, new MarkerMovement("dash", false));
            node.Step(0, "主界面", [], 104, 1, 1);
            var bull = new MapTarget(Bull, 104, 116, 20, 22, .91)
            {
                Tracking = true, Distance = 10.2, Angle = 101, Wave = new Ripple(104, 116, 21, .91, 10.2, 101)
            };
            node.Step(300, "主界面", [bull], 104, 1, 1);
            NodeCommand Observe(int time, int x, int radius)
            {
                using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(155));
                Cv2.Circle(image, x, 114, radius, Scalar.All(225), 2, LineTypes.AntiAlias);
                var hits = detector.Detect(image, false, Area, time, nearBull: node.NearSearch(time));
                Assert.Equal(x, Assert.Single(hits, t => t.Tracking).X);
                var command = node.Step(time, "主界面", hits, 104, 1, 1);
                if (command.BoundaryBull is { } token) detector.ParkedAtBoundary(token);
                Assert.False(command.HoldW || command.Arrived || command.Dash || command.Jump);
                Assert.Null(command.TapKey);
                return command;
            }

            var first = Observe(500, firstX, 18);
            Assert.NotNull(first.BoundaryBull);
            // 109 离首个候选可以只有 4 像素，但离原牛头已达 5 像素。
            Assert.Null(Observe(700, 109, 18).BoundaryBull);
            Assert.Same(first.BoundaryBull, node.NearSearch(800));
            Assert.Equal("停车等待目标恢复", Observe(900, 109, 26).State);
            for (int time = 1100; time < 6500; time += 200)
                Assert.False(Observe(time, time % 400 == 300 ? firstX : 109, 18).Finished);
            Assert.Equal("追踪目标丢失", Observe(6500, 109, 18).State);
        }
    }

    [Fact]
    public void BoundaryAfterLargeApproachDoesNotKeepDistantAnchor()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", false));
        node.Step(0, "主界面", [], 97, 1, 1);
        var bull = new MapTarget(Bull, 105, 120, 20, 22, .91)
        {
            Tracking = true, Distance = 14.1, Angle = 94, Wave = new Ripple(105, 120, 21, .91, 14.1, 94)
        };
        node.Step(300, "主界面", [bull], 97, 1, 1);
        Assert.False(node.Step(2100, "主界面", [], 97, 1, 1).HoldW);
        var ring = new MapTarget(StandaloneRipple, 105, 114, 0, 0, .95)
        {
            Tracking = true, Distance = 8.1, Angle = 97, Wave = new Ripple(105, 114, 18, .95, 8.1, 97)
        };
        // 两次实测相隔六像素，不准直接借用旧牛头作双帧复核。
        var first = node.Step(4333, "主界面", [ring], 97, 1, 1);
        Assert.Null(first.BoundaryBull);
        Assert.Null(first.TapKey);
        Assert.False(node.Step(4573, "主界面", [], 97, 1, 1).HoldW);
        Assert.Equal(8.1, node.NearSearch(4700)?.Distance);
        var next = node.Step(5988, "主界面", [ring with { }], 97, 1, 1);
        Assert.False(next.HoldW);
        Assert.NotNull(next.BoundaryBull);
    }

    [Fact]
    public void StaticBoundaryDoesNotRenewParkingOrLinkFromLowConfidence()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("dash", false));
        node.Step(0, "主界面", [], 104, 1, 1);
        var bull = new MapTarget(Bull, 104, 116, 20, 22, .91)
        {
            Tracking = true, Distance = 10.2, Angle = 101, Wave = new Ripple(104, 116, 21, .91, 10.2, 101)
        };
        node.Step(300, "主界面", [bull], 104, 1, 1);
        var ring = new MapTarget(StandaloneRipple, 104, 114, 0, 0, .95)
        {
            Tracking = true, Distance = 8.2, Angle = 104, Wave = new Ripple(104, 114, 18, .95, 8.2, 104)
        };
        Assert.Null(node.Step(500, "主界面", [ring], 104, .1f, 1).BoundaryBull);
        foreach (int time in new[] { 700, 2700, 4700, 6499 })
        {
            var stopped = node.Step(time, "主界面", [ring], 104, 1, 1);
            Assert.False(stopped.HoldW || stopped.Arrived || stopped.Finished);
            Assert.Null(stopped.TapKey);
        }
        Assert.Equal("追踪目标丢失", node.Step(6500, "主界面", [ring], 104, 1, 1).State);
    }

    [Fact]
    public void NearSearchNeedsTwoFreshFramesFromSameAuthorization()
    {
        using var detector = new MapTargetDetector();
        var bull = new MapTarget(Bull, 106, 116, 20, 22, .91) { Tracking = true, Distance = 10 };
        MapTarget? Observe(int time, int radius, MapTarget? authorization, bool competing = false)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(191));
            Cv2.Circle(image, 42, 106, 26, Scalar.All(255), 2, LineTypes.AntiAlias);
            Cv2.Circle(image, 106, 109, radius, Scalar.All(225), 2, LineTypes.AntiAlias);
            if (competing) Cv2.Circle(image, 106, 109, 19, Scalar.All(225), 2, LineTypes.AntiAlias);
            return detector.Detect(image, false, Area, time, requireExpansion: true, nearBull: authorization)
                .SingleOrDefault(t => t.Tracking);
        }

        Assert.Null(Observe(0, 19, bull));
        Assert.Null(Observe(200, 26, null));
        Assert.Null(Observe(400, 19, bull));
        detector.Reset();
        Assert.Null(Observe(600, 26, bull));
        Assert.Null(Observe(800, 19, bull));
        Assert.Null(Observe(1000, 26, bull with { }));
        Assert.Null(Observe(1400, 19, bull));
        Assert.Null(Observe(1600, 19, bull));
        Assert.Null(Observe(1800, 26, bull, true));
        Assert.Null(Observe(2200, 19, bull));
        var ring = Assert.IsType<MapTarget>(Observe(2400, 26, bull));
        Assert.Equal(StandaloneRipple, ring.Kind);
        Assert.NotNull(ring.PreviousRingDistance);
    }

    [Fact]
    public void ParkedRecoveryCanOnlyEnterAdjustmentAndCannotReuseTapHistory()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("dash", false));
        var bull = new MapTarget(Bull, 106, 118, 20, 22, .91)
        {
            Tracking = true, Distance = 12, Angle = 90, Wave = new Ripple(106, 118, 22, .88, 12, 90)
        };
        NodeCommand Step(long time, MapTarget? target = null, bool tapping = false) =>
            node.Step(time, "主界面", target == null ? [] : [target], 90, 1, 1, tapping);
        Step(0);
        Step(300, bull);
        Assert.Null(node.NearSearch(400));
        Step(3000);
        var recovery = new MapTarget(StandaloneRipple, 106, 116, 0, 0, .91)
        {
            Tracking = true, RecoveryOnly = true, Distance = 10, Angle = 90,
            Wave = new Ripple(106, 116, 26, .91, 10, 90)
        };
        Assert.True(Step(3200, recovery).HoldW);
        Step(4300);
        Assert.Null(node.StoppedBull(4400));
        Assert.NotNull(node.NearSearch(4400));
        var close = recovery with
        {
            RecoveryOnly = false, Y = 114, Distance = 8.2, PreviousRingDistance = 7.3,
            Wave = new Ripple(106, 114, 27, .81, 8.2, 90)
        };
        Assert.Null(Step(4500, close with { X = 112 }).TapKey);
        var command = Step(4600, close);
        Assert.False(command.HoldW || command.Dash || command.Jump || command.HoldSprint || command.Arrived);
        Assert.Equal('W', command.TapKey);
        Step(4900, tapping: true);
        Assert.Null(node.NearSearch(5000));
        Step(6100);
        Assert.NotNull(node.NearSearch(6300));
        var ambiguous = Step(6400, close with { PreviousRingDistance = 1.4 });
        Assert.False(ambiguous.Arrived);
        Assert.Null(ambiguous.TapKey);
        Assert.Null(node.NearSearch(11100));
    }

    [Fact]
    public void InterruptedTapCannotReopenNearSearch()
    {
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", true));
        node.Step(0, "主界面", [], 90, 1, 1);
        var bull = new MapTarget(Bull, 106, 107, 20, 22, .91)
        {
            Tracking = true, Distance = 1, Angle = 90, Wave = new Ripple(106, 107, 22, .91, 1, 90)
        };
        Assert.Equal('W', node.Step(300, "主界面", [bull], 90, 1, 1).TapKey);
        node.Step(400, "暂停", [], null, null, 1);
        Assert.Null(node.NearSearch(700));
        node.Step(800, "主界面", [], 90, 1, 1);
        Assert.Null(node.NearSearch(1100));
    }

    [Theory]
    [InlineData(false, 700)]
    [InlineData(true, 1400)]
    public void FirstFrameAfterReleaseStartsNewPair(bool sampled, int released)
    {
        using var detector = new MapTargetDetector();
        var node = new SingleNodeNavigator(0, new MarkerMovement("walk", true));
        node.Step(0, "主界面", [], 90, 1, 1);
        var bull = new MapTarget(Bull, 106, 107, 20, 22, .91)
        {
            Tracking = true, Distance = 1, Angle = 90, Wave = new Ripple(106, 107, 22, .91, 1, 90)
        };
        Assert.Equal(275, node.Step(300, "主界面", [bull], 90, 1, 1).TapMs);
        if (sampled) node.Step(500, "主界面", [], 90, 1, 1, tapInProgress: true);
        Assert.Null(node.NearSearch(released));
        bool requireExpansion = node.RequireExpansion;
        detector.Reset();
        node.TapReleased(released);
        var authorization = Assert.IsType<MapTarget>(node.NearSearch(released));
        NodeCommand Observe(int time, int radius, bool first)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(191));
            Cv2.Circle(image, 42, 106, 26, Scalar.All(255), 2, LineTypes.AntiAlias);
            Cv2.Circle(image, 106, 109, radius, Scalar.All(225), 2, LineTypes.AntiAlias);
            Assert.Same(authorization, node.NearSearch(time));
            var targets = detector.Detect(image, false, Area, time,
                requireExpansion: first ? requireExpansion : node.RequireExpansion, nearBull: node.NearSearch(time));
            var ring = targets.SingleOrDefault(t => t.Tracking);
            if (first) Assert.Null(ring);
            else Assert.NotNull(ring?.PreviousRingDistance);
            return node.Step(time, "主界面", targets, 90, 1, 1);
        }
        Assert.Null(Observe(released, 19, true).TapKey);
        var second = Observe(released + 200, 26, false);
        if (sampled) Assert.Equal('W', second.TapKey);
        else
        {
            Assert.Null(second.TapKey);
            Assert.Equal("微调等待下一圈", second.State);
            Assert.Null(node.NearSearch(released + 5000));
            Assert.Null(Observe(released + 2000, 19, true).TapKey);
            Assert.Equal('W', Observe(released + 2200, 26, false).TapKey);
        }
        Assert.Null(node.NearSearch(released + 2300));
    }

    [Fact]
    public void ReleaseDiscardsExpansionStartedDuringTap()
    {
        using var detector = new MapTargetDetector();
        MapTarget? Observe(int time, int radius)
        {
            using var image = new Mat(212, 212, MatType.CV_8UC1, Scalar.All(155));
            Cv2.Circle(image, 106, 112, radius, Scalar.All(225), 2, LineTypes.AntiAlias);
            return detector.Detect(image, false, Area, time, requireExpansion: true).SingleOrDefault(t => t.Tracking);
        }

        Assert.Null(Observe(100, 19));
        detector.Reset(); // EndTapAsync 完成，下一帧才是松键后的观测。
        Assert.Null(Observe(300, 26));
        Assert.Null(Observe(900, 19));
        Assert.Equal(StandaloneRipple, Observe(1100, 26)?.Kind);
    }
}
