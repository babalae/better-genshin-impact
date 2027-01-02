using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

// 验证标记导航缩小匹配范围、按实际操作等待时的安全边界。
public class MarkerMapPerformanceTests
{
    // 构造与实拍模板同分辨率的灰度底图。
    private static Mat Frame() => new(1080, 1920, MatType.CV_8UC1, Scalar.All(38));

    // 将生产模板放到指定中心。
    private static void Put(Mat frame, string name, int x, int y)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker", "Assets", "1920x1080", name + ".png");
        using var icon = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(icon.Empty());
        using var area = new Mat(frame, new Rect(x - icon.Width / 2, y - icon.Height / 2, icon.Width, icon.Height));
        icon.CopyTo(area);
    }

    // 只有实际缩放后才等待地图稳定。
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZoomWaitDependsOnReportedInput(bool adjusted)
    {
        var waits = new List<int>();
        int adjustments = 0;
        await MapMarkerNavigation.AdjustMarkerZoomAsync(2.04, 2, (current, target) =>
        {
            Assert.Equal(2.04, current);
            Assert.Equal(2d, target);
            adjustments++;
            return Task.FromResult(adjusted);
        }, (ms, _) =>
        {
            waits.Add(ms);
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.Equal(1, adjustments);
        if (adjusted) Assert.Equal(500, Assert.Single(waits));
        else Assert.Empty(waits);
    }

    // 开图只补足剩余动画时间。
    [Theory]
    [InlineData(577, 373)]
    [InlineData(579, 371)]
    [InlineData(949, 1)]
    [InlineData(950, 0)]
    [InlineData(1072, 0)]
    public async Task StopOpeningOnlyWaitsForRemainingAnimation(int elapsed, int expected)
    {
        var waits = new List<int>();
        await MapMarkerNavigation.WaitForStopOpeningAsync(elapsed, (ms, _) =>
        {
            waits.Add(ms);
            return Task.CompletedTask;
        }, CancellationToken.None);
        if (expected == 0) Assert.Empty(waits);
        else Assert.Equal(expected, Assert.Single(waits));
    }

    // 等待前后均应响应取消。
    [Fact]
    public async Task StopOpeningHonorsCancellationBeforeAndDuringWait()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MapMarkerNavigation.WaitForStopOpeningAsync(1072, (_, _) => throw new InvalidOperationException(),
                new CancellationToken(true)));

        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MapMarkerNavigation.WaitForStopOpeningAsync(579, (_, token) =>
            {
                Assert.Equal(cancel.Token, token);
                cancel.Cancel();
                return Task.CompletedTask;
            }, cancel.Token));
    }

    // 取消后不能调节缩放。
    [Fact]
    public async Task CancelledZoomDoesNotSendInput()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MapMarkerNavigation.AdjustMarkerZoomAsync(4, 2, (_, _) => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException(), new CancellationToken(true)));
    }

    // 创建前保留全图旧牛头，局部地标使用原图坐标。
    [Fact]
    public void PlacementKeepsFullBullHistoryAndUsesGlobalCoordinatesForLandmarks()
    {
        using var image = Frame();
        using var detector = new MapTargetDetector();
        var p = new Point(800, 500);
        MarkerPanelTests.PlaceSample(image, "MapBadgeLight", 857, 500);
        Put(image, "MapBull", 550, 500);
        Put(image, "MapStatueSelected", 800, 607);
        Put(image, "MapWaypointLayer", 706, 520);
        Put(image, "MapWaypointCore", 1200, 600);

        var hits = detector.DetectForPlacement(image, p);
        Assert.Contains(hits, t => t.Kind == Bull && t.X == 550 && t.Y == 500);
        Assert.Contains(hits, t => t.Kind == Bull && t.X == 857 && t.Y == 500);
        Assert.Contains(hits, t => t.Kind == Statue && t.X == 800 && t.Y == 607);
        Assert.Contains(hits, t => t.Kind == Waypoint && t.X == 701 && t.Y == 517);
        Assert.DoesNotContain(hits, t => t.Kind == Waypoint && t.X == 1200);

        var full = detector.DetectForPlacement(image, p, MarkerScan.Full);
        Assert.Contains(full, t => t.Kind == Waypoint && t.X == 1200 && t.Y == 600);
        var grid = new MarkerProjection(800, 500, 1, 1);
        var leg = new MarkerMovement("walk", false);
        var choice = MarkerPlacement.Decide(default, leg, grid, hits, 1920, 1080);
        Assert.Equal(MarkerStep.CheckOverlap, choice.Step);
        Assert.Equal(choice, MarkerPlacement.Decide(default, leg, grid, full, 1920, 1080));
        Assert.Equal(MarkerStep.Create, MarkerPlacement.Decide(default, leg, grid with { OffsetX = 799 }, hits, 1920, 1080).Step);
    }

    // 投影误偏不能让旧牛头变成新目标。
    [Fact]
    public void OldPixelStillBlocksAfterErroneousTranslation()
    {
        using var image = Frame();
        using var detector = new MapTargetDetector();
        Put(image, "MapBull", 1038, 600);
        Put(image, "MapBull", 1150, 705);
        var leg = new MarkerMovement("walk", false);
        var before = new MarkerProjection(1208, 705, 1, 1);
        var after = new MarkerProjection(1038, 600, 1, 1);
        var initial = detector.DetectForPlacement(image, before.Project(default));
        var old = initial.Where(t => t.Kind == Bull).Select(t => new Point(t.X, t.Y))
            .Select(p => (Pixel: p, World: before.Unproject(p))).ToArray();
        Assert.Contains(old, t => t.Pixel == new Point(1038, 600));
        var create = MarkerPlacement.Decide(default, leg, before, initial, 1920, 1080);
        Assert.Equal(MarkerStep.Create, create.Step);
        var saved = new MapMarkerNavigation.MarkerView(create, before.Project(default), 2, before, default);
        Assert.True(saved.CanConfirm(2, after));

        var now = detector.DetectForPlacement(image, after.Project(default), MarkerScan.Readback);
        var result = MarkerPlacement.Decide(default, leg, after, now, 1920, 1080,
            old.Select(item => after.Project(item.World)).ToArray());
        Assert.Equal(MarkerStep.Reuse, result.Step);
        var view = new MapMarkerNavigation.MarkerView(result, after.Project(default), 2, after, default);
        Assert.False(view.TryClickBull(old, 1920, _ => throw new InvalidOperationException()));
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(default, leg, after, now, 1920, 1080,
            [after.Project(default)]).Step);
    }

    // 停追检查整个牛头邻域，不依赖地标。
    [Theory]
    [InlineData(48, true)]
    [InlineData(55, false)]
    public void StopChecksWholeNeighborhoodWithoutMatchingLandmarks(int dx, bool blocked)
    {
        using var image = Frame();
        using var detector = new MapTargetDetector();
        Put(image, "MapBull", 800, 500);
        Put(image, "MapBull", 800 + dx, 500);
        Put(image, "MapWaypointCore", 800, 560);
        var p = new Point(794, 500);
        var hits = detector.DetectForPlacement(image, p, MarkerScan.Stop);
        Assert.All(hits, t => Assert.Equal(Bull, t.Kind));
        Assert.Contains(hits, t => t.X == 800 + dx && t.Y == 500);
        var choice = MapMarkerNavigation.LocateTrackedBull(p, hits, image, false);
        Assert.Equal(blocked ? MarkerStep.Obstructed : MarkerStep.Reuse, choice.Step);
    }

    // 回读仍按原图坐标排除面板图标。
    [Theory]
    [InlineData(1491, 256, 1491, 136, 1491, 83, 200)]
    [InlineData(880, 824, 880, 917, 355, 1065, 38)]
    public void ReadbackUsesOriginalFrameForPanelSuppression(int x, int y, int bx, int by, int sx, int sy, int gray)
    {
        using var image = Frame();
        using var detector = new MapTargetDetector();
        Put(image, "MapBull", bx, by);
        var projected = new Point(x, y);
        Assert.True(MarkerPlacement.CanSearch(projected, image.Width, image.Height));
        image.Set<byte>(sy, sx, (byte)(255 - gray));
        Assert.Contains(detector.DetectForPlacement(image, projected, MarkerScan.Readback),
            t => t.Kind == Bull && t.X == bx && t.Y == by);
        image.Set<byte>(sy, sx, (byte)gray);
        Assert.DoesNotContain(detector.DetectForPlacement(image, projected, MarkerScan.Readback),
            t => t.Kind == Bull && t.X == bx && t.Y == by);
    }
}
