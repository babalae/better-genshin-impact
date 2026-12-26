using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

public class MarkerPlacementTests
{
    private static readonly MarkerMovement Path = new("walk", false);
    private static readonly MarkerMovement Target = new("dash", true);
    private static readonly Point2d Destination = new(-130, 120);
    private static MarkerProjection Grid(double k) => new(800 + k * Destination.X, 500 + k * Destination.Y, k, k);
    private static MapTarget Icon(int x, int y, string kind = Bull) => new(kind, x, y, 32, 36, .95);

    [Theory]
    [InlineData(960)]
    [InlineData(1920)]
    [InlineData(2560)]
    public void PrecheckRejectsOnlyClearlyShortWorldDistances(int width)
    {
        var current = new Point2f(-130, 120);
        var fresh = TimeSpan.FromMilliseconds(100);
        Assert.True(MarkerProjection.ClearlyTooClose(current, new Point2d(-130, 120.017), width, fresh));
        Assert.True(MarkerProjection.ClearlyTooClose(current, new Point2d(-124, 128), width, fresh));
        // 在最大轴比例下，临界距离加上定位和投影余量已可能达到净距。
        Assert.False(MarkerProjection.ClearlyTooClose(current, new Point2d(-130, 137.5), width, fresh));
        Assert.False(MarkerProjection.ClearlyTooClose(current, new Point2d(-110, 140), width, fresh));
        Assert.False(MarkerProjection.ClearlyTooClose(current, Destination, width, TimeSpan.FromMilliseconds(301)));
        Assert.False(MarkerProjection.ClearlyTooClose(null, Destination, width, fresh));
        Assert.False(MarkerProjection.ClearlyTooClose(new Point2f(), new Point2d(1, 1), width, fresh));
        Assert.False(MarkerProjection.ClearlyTooClose(new Point2f(float.NaN, 120), Destination, width, fresh));
        Assert.False(MarkerProjection.ClearlyTooClose(current, Destination, 0, fresh));
    }

    [Fact]
    public void WindriseOrientationReusesTheMeasuredBullWithoutRelaxingMovement()
    {
        var point = new Point2d(-1137.6543, 2321.8052);
        var first = MarkerProjection.FromView(new Rect(-2086, 1473, 1638, 921), 1920, 1080, 2.01)!.Value;
        var facing = Target with { FacingOnly = true };
        Assert.Equal(new Point(808, 85), first.Project(point));
        Assert.Equal(MarkerStep.Outside, MarkerPlacement.Decide(point, facing, first, [Icon(810, 86)], 1920, 1080).Step);
        facing = facing with { PlayerOrigin = first.WorldCenter(1920, 1080) };
        // 将同一视口平移到目标居中，仍按拖图前的角色坐标判断净距和方向。
        var moved = first with { OffsetX = first.OffsetX + 152, OffsetY = first.OffsetY + 455 };
        Assert.Equal(new Point(960, 540), moved.Project(point));
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(point, facing, moved, [Icon(962, 541)], 1920, 1080).Step);

        // 沿用风起地实测位置，最近的标记距投影 1.816 px、1.994 世界单位，另一个标记在其下方约 57 px。
        var grid = MarkerProjection.FromView(new Rect(-2321, 1341, 2108, 1186), 1920, 1080, 2.56)!.Value;
        // 上边缘现在需要容纳完整搜索圆，拖图后再判断。
        Assert.False(MarkerPlacement.CanSearch(grid.Project(point), 1920, 1080));
        grid = grid with { OffsetY = grid.OffsetY + 150 };
        var bull = Icon(844, 337) with { Score = .956 };
        MapTarget[] hits = [bull, Icon(840, 394)];
        var choice = MarkerPlacement.Decide(point, facing, grid, hits, 1920, 1080);
        Assert.Equal(MarkerStep.Reuse, choice.Step);
        Assert.Equal(new Point(844, 337), choice.Pixel);
        Assert.InRange(choice.Error!.Value, 3.98, 4.0);
        Assert.InRange(choice.FacingCorrection, -.258, -.257);
        Assert.Equal(MarkerStep.CheckOverlap, MarkerPlacement.Decide(point, Target, grid, hits, 1920, 1080).Step);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(point, Path, grid, hits, 1920, 1080).Step);
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(point, facing, grid, hits, 1920, 1080,
            [new Point(844, 337), new Point(840, 394)]).Step);
    }

    [Fact]
    public void OrientationAllowanceRequiresAnUnambiguousNativeBullWithinBothLimits()
    {
        var facing = Target with { FacingOnly = true };
        var grid = new MarkerProjection(800, 540, 1.5, 1.5);
        var bull = Icon(803, 540);
        MarkerStep Decide(MarkerProjection projection, params MapTarget[] hits) =>
            MarkerPlacement.Decide(default, facing, projection, hits, 1920, 1080).Step;

        Assert.Equal(MarkerStep.Reuse, Decide(grid, bull));
        // 像素偏差略超 3 时取整仍为 3，世界偏差略超 2 时像素偏差仍为 3。
        Assert.Equal(MarkerStep.CheckOverlap, Decide(new MarkerProjection(799.99, 540, 2, 2), bull));
        Assert.Equal(MarkerStep.CheckOverlap, Decide(new MarkerProjection(800, 540, 1.49, 1.49), bull));
        Assert.Equal(MarkerStep.Obstructed, Decide(grid, bull with { Supplemental = true }));
        Assert.NotEqual(MarkerStep.Reuse, Decide(grid, bull with { Selected = true }));
        Assert.NotEqual(MarkerStep.Reuse, Decide(grid, bull with { Score = .88 }));
        Assert.Equal(MarkerStep.CheckOverlap, Decide(grid, bull, Icon(841, 540)));
        Assert.Equal(MarkerStep.Obstructed, Decide(grid, bull, Icon(801, 541, Statue)));
        // 位置命中新容差，但方向偏差约 2.77°，不得转为新建或清理。
        Assert.Throws<InvalidOperationException>(() =>
            Decide(new MarkerProjection(1022, 540, 1.5, 1.5), Icon(1022, 543)));
    }

    [Fact]
    public void OrientationRejectsTransverseOffsetWithoutAuthorizingCleanup()
    {
        // 相距 25 世界单位，横向偏移 1，位置误差刚好合格但方向误差约 2.29°。
        var facing = Target with { FacingOnly = true };
        var grid = new MarkerProjection(1022.5, 540, 2.5, 2.5);
        var destination = new Point2d(.2, .2);
        MapTarget[] bulls = [Icon(1022, 542)];
        var normal = MarkerPlacement.Decide(destination, Target, grid, bulls, 1920, 1080);
        Assert.Equal(MarkerStep.Reuse, normal.Step);
        Assert.Equal(2d, normal.Error!.Value, 6);
        Assert.Throws<InvalidOperationException>(() =>
            MarkerPlacement.Decide(destination, facing, grid, bulls, 1920, 1080));
        Assert.Equal(MarkerStep.Unconfirmed,
            MarkerPlacement.Decide(destination, facing, grid, bulls, 1920, 1080, []).Step);
    }

    [Fact]
    public void StopUsesProjectedLastBullUnderPlayerInsteadOfVisiblePreviousBull()
    {
        // 低语森林末点：前一个标记仍清晰可见，末点标记被角色箭头覆盖。
        using var image = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(80));
        var projected = new Point(961, 536);
        var previous = Icon(956, 610);
        MarkerPlacement Locate(bool arrived) =>
            MapMarkerNavigation.LocateTrackedBull(projected, [previous], image, arrived);
        Assert.Equal(MarkerStep.Unconfirmed, Locate(true).Step);
        Cv2.FillConvexPoly(image, new[] { new Point(960, 520), new Point(941, 557), new Point(979, 557) },
            new Scalar(255, 207, 0));
        var covered = Locate(true);
        Assert.Equal(MarkerStep.CoveredByPlayer, covered.Step);
        Assert.Equal(projected, covered.Pixel);
        Assert.Equal(MarkerStep.Unconfirmed, Locate(false).Step);
        Assert.Equal(MarkerStep.Unconfirmed,
            MapMarkerNavigation.LocateTrackedBull(new Point(960, 570), [previous], image, true).Step);
        image.SetTo(new Scalar(255, 207, 0));
        Assert.Equal(MarkerStep.Unconfirmed, Locate(true).Step);
    }

    [Fact]
    public void StopWaitsForZoomToSeparateNeighborFromActualClick()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(80));
        Cv2.FillConvexPoly(image, new[] { new Point(960, 520), new Point(941, 557), new Point(979, 557) },
            new Scalar(255, 207, 0));
        var projected = new Point(960, 540);
        MarkerStep Locate(params MapTarget[] hits) =>
            MapMarkerNavigation.LocateTrackedBull(projected, hits, image, true).Step;

        // 从 14 px 放大到 28 px 仍不够。雪地实测 38 px 也会出现两个同名选项。
        var target = Icon(960, 540);
        var near = Icon(974, 540);
        var separated = Icon(1010, 540);
        Assert.Equal(MarkerStep.Obstructed, Locate(near));
        Assert.Equal(MarkerStep.Obstructed, Locate(target, near));
        Assert.Equal(MarkerStep.Obstructed, Locate(Icon(988, 540)));
        Assert.Equal(MarkerStep.Obstructed, Locate(Icon(965, 502)));
        Assert.Equal(MarkerStep.Obstructed, Locate(target, Icon(965, 502)));
        Assert.Equal(MarkerStep.CoveredByPlayer, Locate(separated));
        Assert.Equal(MarkerStep.Reuse, Locate(target, separated));
        // 投影距邻近的牛头 50 px，但实际可见牛头中心距邻近的牛头只有 48 px。
        Assert.Equal(MarkerStep.Obstructed, Locate(Icon(962, 540), separated));
    }

    [Fact]
    public void StopStartsAtActualTrackingZoomAndOnlyEnlarges()
    {
        Assert.Equal(new[] { 1.24, 1 }, MapMarkerNavigation.StopZoomLevels(1.24));
        Assert.Equal(new[] { 1.75, 1.5, 1.25, 1 }, MapMarkerNavigation.StopZoomLevels(1.75));
        Assert.Equal(new[] { 1d }, MapMarkerNavigation.StopZoomLevels(1));
    }

    [Fact]
    public void StopChecksBrightSnowNeighborWithoutCountingTheTrackedBullItself()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker",
            "Assets", "1920x1080", "MapBull.png");
        using var template = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(template.Empty());
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(235));
        using var shape = new Mat();
        Cv2.Threshold(template, shape, 225, 255, ThresholdTypes.Binary);
        var pixel = new Point(960, 544);
        bool Blocked(int x, int y)
        {
            image.SetTo(Scalar.All(235));
            using var patch = new Mat(image, new Rect(x - template.Width / 2, y - template.Height / 2,
                template.Width, template.Height));
            patch.SetTo(Scalar.All(255), shape);
            return HasBrightStopNeighbor(image, template, pixel, 48);
        }
        Assert.False(Blocked(960, 544));
        Assert.True(Blocked(965, 506));
        Assert.False(Blocked(968, 483));
    }

    [Fact]
    public void StopAtDistantOrientationRequiresOneBullAtTheReprojectedPosition()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(80));
        MarkerPlacement Locate(params MapTarget[] targets) =>
            MapMarkerNavigation.LocateTrackedBull(new Point(700, 500), targets, image, false);
        Assert.Equal(MarkerStep.Unconfirmed, Locate(Icon(712, 500)).Step);
        Assert.Equal(MarkerStep.Unconfirmed, Locate(Icon(700, 500, MapTargetDetector.Waypoint)).Step);
        Assert.Equal(MarkerStep.Obstructed, Locate(Icon(695, 500), Icon(705, 500)).Step);
        var visible = Locate(Icon(701, 499), Icon(760, 500));
        Assert.Equal(MarkerStep.Reuse, visible.Step);
        Assert.Equal(new Point(701, 499), visible.Pixel);
    }

    [Fact]
    public void OrientationUsesFloatingProjectionAndOriginalCenterAfterPanning()
    {
        var facing = Target with { FacingOnly = true };
        var grid = new MarkerProjection(1022, 540.6, 2.48, 2.5);
        // 取整后的投影到旧牛头仅差 2 px，实际横向偏差 2.4 px，已超过 2°。
        Assert.Throws<InvalidOperationException>(() =>
            MarkerPlacement.Decide(default, facing, grid, [Icon(1022, 543)], 1920, 1080));
        var choice = MarkerPlacement.Decide(default, facing, grid, [Icon(1022, 542)], 1920, 1080);
        Assert.Equal(MarkerStep.Reuse, choice.Step);
        Assert.InRange(choice.FacingCorrection, -1.3, -1.2);
        var moved = grid with { OffsetY = grid.OffsetY + 100 };
        var after = MarkerPlacement.Decide(default, facing with { PlayerOrigin = grid.WorldCenter(1920, 1080) },
            moved, [Icon(1022, 642)], 1920, 1080);
        Assert.Equal(choice.FacingCorrection, after.FacingCorrection, 6);
    }

    [Theory]
    [InlineData(2, 8, true)]
    [InlineData(1, 4, true)]
    [InlineData(.5, 2, true)]
    [InlineData(.5, 3, false)]
    [InlineData(1, 5, false)]
    public void ReuseUsesMapDistance(double k, int dx, bool reuse)
    {
        var plan = MarkerPlacement.Decide(Destination, Path, Grid(k), [Icon(800 + dx, 500)], 1920, 1080);
        Assert.Equal(reuse ? MarkerStep.Reuse : MarkerStep.CheckOverlap, plan.Step);
        Assert.Equal(new Point(800 + dx, 500), plan.Pixel);
    }

    [Fact]
    public void LightBullUsesLocalWhiteShapeAndSkipsKnownIcons()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker",
            "Assets", "1920x1080", "MapBull.png");
        using var template = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(template.Empty());
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(195));
        var projected = new Point(800, 500);
        var hits = new List<MapTarget>();
        AddLightBull(image, template, projected, 1, hits);
        Assert.Empty(hits);
        Cv2.Circle(image, projected, 14, Scalar.All(255), -1);
        AddLightBull(image, template, projected, 1, hits);
        Assert.Empty(hits);

        // 用原模板合成浅底白牛头，亮度变换保留 225 的轮廓分界。图标中心相对投影漂移 4 像素。
        image.SetTo(Scalar.All(195));
        using var area = new Mat(image, new Rect(804 - template.Width / 2, 500 - template.Height / 2,
            template.Width, template.Height));
        template.ConvertTo(area, MatType.CV_8UC1, .25, 168.75);
        AddLightBull(image, template, projected, 1, hits);
        var bull = Assert.Single(hits);
        Assert.True(bull.Supplemental);
        Assert.Equal((804, 500), (bull.X, bull.Y));
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, Grid(2), hits, 1920, 1080).Step);
        hits.Clear();
        hits.Add(Icon(804, 500));
        AddLightBull(image, template, projected, 1, hits);
        Assert.False(Assert.Single(hits).Supplemental);
        // 普通候选不能让圆周处的浅色邻标被跳过。
        using var neighbor = new Mat(image, new Rect(743 - template.Width / 2, 500 - template.Height / 2,
            template.Width, template.Height));
        area.CopyTo(neighbor);
        AddLightBull(image, template, projected, 1, hits);
        Assert.Contains(hits, hit => hit.Supplemental && hit.X == 743 && hit.Y == 500);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Path, Grid(2), hits, 1920, 1080).Step);
    }

    [Fact]
    public void ExistingBullRequiresBrightOutlineAndSamePositionCore()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker",
            "Assets", "1920x1080", "MapBull.png");
        using var template = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(template.Empty());
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(230));
        var projected = new Point(800, 500);
        Assert.Null(FindExistingBull(image, template, projected, Path, Grid(1)));

        // 保留牛头暗心和高亮轮廓，普通白色轮廓被浅底淹没。
        using var patch = new Mat(image, new Rect(801 - template.Width / 2, 499 - template.Height / 2,
            template.Width, template.Height));
        using var inner = new Mat(template, new Rect(6, 6, 24, 28));
        using var middle = new Mat(patch, new Rect(6, 6, 24, 28));
        inner.CopyTo(middle);
        using var outline = new Mat();
        Cv2.Threshold(template, outline, 225, 255, ThresholdTypes.Binary);
        patch.SetTo(Scalar.All(247), outline);
        var hits = new List<MapTarget>();
        AddLightBull(image, template, projected, 1, hits);
        Assert.Empty(hits);
        var bull = Assert.IsType<MapTarget>(FindExistingBull(image, template, projected, Path, Grid(1)));
        Assert.True(bull.Supplemental);
        Assert.Equal((801, 499), (bull.X, bull.Y));
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, Grid(1), [bull], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Target, Grid(1), [bull], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Path, Grid(1),
            [bull, Icon(807, 500, MapTargetDetector.Waypoint)], 1920, 1080).Step);

        // 放大后同一旧牛头偏移 (+1, -5)，普通路径可复用，精确和方位点仍限 2 像素。
        var zoomed = Grid(2.33);
        zoomed = zoomed with { OffsetY = zoomed.OffsetY + 4 };
        MapTarget Find(MarkerMovement movement) => Assert.IsType<MapTarget>(
            FindExistingBull(image, template, zoomed.Project(Destination), movement, zoomed));
        var existing = Find(Path);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, zoomed, [existing], 1920, 1080).Step);
        Assert.Equal(0d, Find(Target).Score);
        Assert.Equal(0d, Find(Path with { FacingOnly = true }).Score);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Path, zoomed,
            [existing, Icon(807, 500)], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(Destination, Path, zoomed,
            [existing], 1920, 1080, [new Point(801, 499)]).Step);

        // 偏离投影或中心被遮挡时保留疑点，即使仍在普通节点的误差容限内也不能点击。
        var far = Assert.IsType<MapTarget>(FindExistingBull(image, template, new Point(798, 500), Path, Grid(1.17)));
        Assert.Equal(0d, far.Score);
        image.Set<byte>(499, 801, 230);
        var obscured = Assert.IsType<MapTarget>(FindExistingBull(image, template, projected, Path, Grid(1)));
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Path, Grid(1),
            [obscured], 1920, 1080).Step);
    }

    [Fact]
    public void AdjacentBrightPixelsCanConfirmUniqueBull()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker",
            "Assets", "1920x1080", "MapBull.png");
        using var template = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(template.Empty());
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(235));
        var projected = Grid(1).Project(Destination);
        using var patch = new Mat(image, new Rect(783, 479, 36, 40));
        template.CopyTo(patch);
        using var outline = new Mat();
        Cv2.Threshold(template, outline, 225, 255, ThresholdTypes.Binary);
        // 上半部向右扩展一像素，同一轮廓不应计作两个牛头。
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 1));
        using var top = new Mat(outline, new Rect(0, 0, outline.Width, 17));
        Cv2.Dilate(top, top, kernel);
        patch.SetTo(Scalar.All(255), outline);
        var bull = Assert.IsType<MapTarget>(FindExistingBull(image, template, projected, Path, Grid(1)));
        Assert.Equal((801, 499), (bull.X, bull.Y));
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, Grid(1), [bull], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Path, Grid(1),
            [bull, Icon(807, 500)], 1920, 1080).Step);
    }

    [Fact]
    public void PartiallyObscuredCoreRequiresSufficientContrast()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "GameTask", "AutoPathing", "MapMarker",
            "Assets", "1920x1080", "MapBull.png");
        using var template = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(template.Empty());
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(235));
        var projected = Grid(1).Project(Destination);
        using var patch = new Mat(image, new Rect(783, 479, 36, 40));
        using var outline = new Mat();
        Cv2.Threshold(template, outline, 225, 255, ThresholdTypes.Binary);
        // 保持高亮轮廓不变，浅色背景覆盖左侧 16 列时主体约 .872，17 列时约 .83。
        MapTarget Detect(int width)
        {
            template.CopyTo(patch);
            using var edge = new Mat(patch, new Rect(0, 0, width, patch.Height));
            edge.SetTo(Scalar.All(225));
            patch.SetTo(Scalar.All(255), outline);
            return Assert.IsType<MapTarget>(FindExistingBull(image, template, projected, Path, Grid(1)));
        }

        var bull = Detect(16);
        Assert.InRange(bull.Score, .87, .88);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, Grid(1), [bull], 1920, 1080).Step);
        Assert.Equal(0d, Detect(17).Score);
    }

    [Theory]
    [InlineData((int)MarkerStep.Reuse, 1)]
    [InlineData((int)MarkerStep.Unconfirmed, 2)]
    [InlineData((int)MarkerStep.Create, 2)]
    [InlineData((int)MarkerStep.CheckOverlap, 2)]
    [InlineData((int)MarkerStep.Obstructed, 2)]
    public void SavedBullClicksFirstVerifiedFrameOnly(int initial, int expectedReads)
    {
        var clicks = new List<Point>();
        int reads = 0;
        foreach (var step in new[] { (MarkerStep)initial, MarkerStep.Reuse, MarkerStep.Reuse })
        {
            reads++;
            var choice = new MarkerPlacement(step, new Point(800 + reads, 500));
            var view = new MapMarkerNavigation.MarkerView(choice, new Point(800, 500), 2, Grid(1), default);
            if (view.TryClickBull([], 1920, clicks.Add)) break;
        }
        Assert.Equal(expectedReads, reads);
        Assert.Equal(new Point(800 + expectedReads, 500), Assert.Single(clicks));
    }

    [Fact]
    public void LightBullKeepsOriginalToleranceAndCannotAuthorizeDeletion()
    {
        var light = Icon(801, 499) with { Supplemental = true, Score = .845 };
        var grid = Grid(1.84);
        MarkerPlacement Decide(MapTarget[] hits, Point[]? before = null) =>
            MarkerPlacement.Decide(Destination, Target, grid, hits, 1920, 1080, before);

        Assert.Equal(MarkerStep.Reuse, Decide([light]).Step);
        Assert.Equal(MarkerStep.Reuse, Decide([light], []).Step);
        Assert.Equal(MarkerStep.Unconfirmed, Decide([light], [new Point(800, 500)]).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide([light with { Score = .81 }]).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide([light, Icon(808, 505, Statue)]).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide([light, Icon(815, 500)]).Step);
        var offset = light with { X = 804, Y = 500 };
        Assert.Equal(MarkerStep.Obstructed, Decide([offset]).Step);
        Assert.Equal(MarkerStep.Unconfirmed, Decide([offset], []).Step);
        var old = Icon(831, 510);
        Point[] before = [new Point(831, 510)];
        Assert.Equal(MarkerStep.Unconfirmed, Decide([light], before).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide([light, old], before).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide([light, old], []).Step);
        // 曾经见过补识别牛头时，即使后续只剩普通阻挡牛头或空白，也不能走删除或新建。
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Target, grid,
            [Icon(810, 500)], 1920, 1080, sawLightBull: true).Step);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Target, grid,
            [], 1920, 1080, sawLightBull: true).Step);
    }

    [Fact]
    public void PreciseNodesUseSmallerRadiusAndEuclideanDistance()
    {
        var bull = Icon(801, 501);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, Grid(1), [bull], 1920, 1080).Step);
        Assert.Equal(MarkerStep.CheckOverlap, MarkerPlacement.Decide(Destination, Target, Grid(1), [bull], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Target, Grid(2), [bull], 1920, 1080).Step);
    }

    [Fact]
    public void LandmarkAndOtherBullsCannotReplaceTheDestination()
    {
        var bull = Icon(800, 500);
        var statue = Icon(805, 502, Statue);
        var far = Icon(1000, 670);
        Assert.Equal(MarkerStep.Obstructed, Decide([statue]).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide([Icon(800, 502, MapTargetDetector.Waypoint)]).Step);
        Assert.Equal(MarkerStep.CheckOverlap, Decide([bull, Icon(821, 507)]).Step);
        Assert.Equal(MarkerStep.Reuse, Decide([statue, bull, far]).Step);
        var plan = Decide([far]);
        Assert.Equal(MarkerStep.Create, plan.Step);
        Assert.Equal(new Point(802, 499), plan.Pixel);
        Assert.Equal(MarkerStep.Outside, MarkerPlacement.Decide(new Point2d(9500, 4), Path, Grid(1), [], 1920, 1080).Step);
        MarkerPlacement Decide(MapTarget[] hits) => MarkerPlacement.Decide(Destination, Path, Grid(1), hits, 1920, 1080);
    }

    [Theory]
    [InlineData(1920, 1080, 57)]
    [InlineData(1280, 720, 38)]
    public void SearchCircleUsesScaledCenterDistanceAndRequiresOneAccurateBull(int width, int height, int radius)
    {
        var grid = new MarkerProjection(500, 350, 1, 1);
        MarkerPlacement Decide(params MapTarget[] hits) =>
            MarkerPlacement.Decide(default, Path, grid, hits, width, height);
        var center = Icon(500, 350);
        var edge = Icon(500 + radius, 350);
        var outside = Icon(500 + radius, 351);
        Assert.Equal(MarkerStep.Create, Decide(outside).Step);
        Assert.Equal(MarkerStep.Reuse, Decide(center, outside).Step);
        Assert.Equal(MarkerStep.CheckOverlap, Decide(center, edge).Step);
        var single = Decide(edge);
        Assert.Equal(MarkerStep.CheckOverlap, single.Step);
        Assert.Equal(new Point(edge.X, edge.Y), single.Pixel);
        Assert.Equal(MarkerStep.Obstructed, Decide(edge with { Selected = true }).Step);
        Assert.Equal(MarkerStep.Obstructed, Decide(edge, Icon(502, 350, Statue)).Step);
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(default, Path, grid, [center, edge],
            width, height, []).Step);
    }

    [Fact]
    public void SearchRequiresRoomForTheWholeCircleAndTemplate()
    {
        foreach (var pixel in new[] { new Point(120, 540), new Point(1800, 540),
                     new Point(960, 120), new Point(960, 925), new Point(413, 401) })
        {
            Assert.True(MarkerPlacement.CanClick(pixel, 1920, 1080));
            Assert.False(MarkerPlacement.CanSearch(pixel, 1920, 1080));
            var grid = new MarkerProjection(pixel.X, pixel.Y, 1, 1);
            Assert.Equal(MarkerStep.Outside, MarkerPlacement.Decide(default, Path, grid,
                [Icon(pixel.X, pixel.Y)], 1920, 1080).Step);
        }
        Assert.True(MarkerPlacement.CanSearch(new Point(960, 540), 1920, 1080));
    }

    [Theory]
    [InlineData(1776, 552)]
    [InlineData(144, 466)]
    [InlineData(867, 119)]
    [InlineData(970, 959)]
    [InlineData(1776, 119)]
    [InlineData(144, 119)]
    [InlineData(144, 155)]
    [InlineData(1776, 959)]
    [InlineData(144, 952)]
    public void TrackedEdgeHintRequiresPanningEvenWhenItMatches(int x, int y)
    {
        var grid = new MarkerProjection(x, y, 1, 1);
        // 上方两角实拍中角色箭头或任务面板遮住牛头。即使完全漏检，也不能点击空白创建。
        Assert.Equal(MarkerStep.Outside, MarkerPlacement.Decide(default, Path, grid, [], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Outside, MarkerPlacement.Decide(default, Path, grid,
            [Icon(x, y)], 1920, 1080).Step);
        var moved = Path with { PlayerOrigin = grid.WorldCenter(1920, 1080) };
        var centered = grid with { OffsetX = 960, OffsetY = 540 };
        Assert.Equal(MarkerStep.Create, MarkerPlacement.Decide(default, moved, centered,
            [Icon(x, y)], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(default, moved, centered,
            [Icon(x, y), Icon(960, 540)], 1920, 1080).Step);
        Assert.Equal(MarkerStep.TooClose, MarkerPlacement.Decide(moved.PlayerOrigin!.Value, moved, centered,
            [], 1920, 1080).Step);
    }

    [Theory]
    [InlineData(1920, 1080, 278, 255)]
    [InlineData(1920, 820, 278, 255)]
    [InlineData(1920, 1200, 278, 255)]
    [InlineData(2560, 1080, 278, 255)]
    [InlineData(1280, 720, 185, 170)]
    [InlineData(960, 540, 139, 127)]
    public void SafeSearchMarginsScaleWithWidthAndRespectActualHeight(int width, int height, int x, int y)
    {
        bool Safe(int px, int py) => MarkerPlacement.CanSearch(new Point(px, py), width, height);
        int row = height - y - 1, column = width / 2;
        Assert.False(Safe(x, row));
        Assert.True(Safe(x + 1, row));
        Assert.False(Safe(width - x, row));
        Assert.True(Safe(width - x - 1, row));
        Assert.False(Safe(column, y));
        Assert.True(Safe(column, y + 1));
        Assert.False(Safe(column, height - y));
        Assert.True(Safe(column, height - y - 1));
    }

    [Fact]
    public void ConfirmationRejectsOldBullInsideReadbackToleranceAndMissingNeighbor()
    {
        var grid = Grid(1);
        var old = Icon(802, 500);
        Assert.Equal(MarkerStep.CheckOverlap,
            MarkerPlacement.Decide(Destination, Target, grid, [old], 1920, 1080).Step);
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(Destination, Target, grid,
            [old], 1920, 1080, [new Point(802, 500)]).Step);
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(Destination, Target, grid,
            [Icon(801, 500)], 1920, 1080, [new Point(802, 500)]).Step);
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(Destination, Target, grid,
            [Icon(800, 500)], 1920, 1080, [new Point(804, 500)]).Step);
    }

    [Fact]
    public void VerifyNewBullNeverClicksEmptyMapOrAnotherTarget()
    {
        Assert.Equal(MarkerStep.Unconfirmed, Verify([]).Step);
        Assert.Equal(MarkerStep.Unconfirmed, Verify([Icon(800, 500, Statue), Icon(860, 520)]).Step);
        Assert.Equal(MarkerStep.Reuse, Verify([Icon(802, 501)]).Step);
        Assert.Equal(MarkerStep.Unconfirmed, Verify([Icon(800, 500), Icon(820, 510)]).Step);

        MarkerPlacement Verify(MapTarget[] hits) =>
            MarkerPlacement.Decide(Destination, Target, Grid(1), hits, 1920, 1080, bullsBeforeCreation: []);
    }

    [Fact]
    public void PanningAnOffscreenDestinationToCenterAllowsCreationAndReuse()
    {
        var before = new MarkerProjection(2000, 540, 2, 2);
        Assert.Equal(MarkerStep.Outside, MarkerPlacement.Decide(default, Path, before, [], 1920, 1080).Step);
        var moved = Path with { PlayerOrigin = before.WorldCenter(1920, 1080) };
        var grid = before with { OffsetX = 960 };
        var plan = MarkerPlacement.Decide(default, moved, grid, [], 1920, 1080);
        Assert.Equal(MarkerStep.Create, plan.Step);
        Assert.Equal(new Point(962, 539), plan.Pixel);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(default, moved, grid, [Icon(960, 540)], 1920, 1080, []).Step);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(default, moved, grid,
            [Icon(960, 540, MapTargetDetector.Waypoint)], 1920, 1080).Step);
    }

    [Fact]
    public void PannedClearanceFollowsPlayerAcrossZoomAndChecksActualClick()
    {
        var moved = Path with { PlayerOrigin = new Point2d(0, 40) };
        var grid = new MarkerProjection(700, 500, 1, 1);
        var first = MarkerPlacement.Decide(default, moved, grid, [], 1920, 1080);
        Assert.Equal(MarkerStep.TooClose, first.Step);
        var distance = MarkerPlacement.PlayerDistance(first.Pixel, moved, grid, 1920, 1080);
        Assert.Equal(40d, distance);
        Assert.Equal(1.25, MarkerPlacement.ZoomForClearance(2, 2, distance, 1920, default, true));

        // 目标净距已达 60，但补偿点击和旧牛头中心都更靠近角色。回读也需检查牛头标记中心。
        var edge = new MarkerProjection(544, 480, 1.5, 1.5);
        Assert.Equal(MarkerStep.TooClose, MarkerPlacement.Decide(default, moved, edge, [], 1920, 1080).Step);
        Assert.Equal(MarkerStep.TooClose, MarkerPlacement.Decide(default, moved, edge, [Icon(544, 479)], 1920, 1080, []).Step);
        var enlarged = new MarkerProjection(544, 480, 1.6, 1.6);
        Assert.Equal(MarkerStep.Create, MarkerPlacement.Decide(default, moved, enlarged, [], 1920, 1080).Step);
    }

    [Fact]
    public void PannedOverlapStillRequiresPlayerClearanceWithCalibrationMargin()
    {
        var grid = new MarkerProjection(700, 500, 2, 2);
        var moved = Target with { PlayerOrigin = new Point2d(31, 0) };
        var old = Icon(710, 500);
        var initial = MarkerPlacement.Decide(default, moved, grid, [old], 1920, 1080);
        Assert.Equal(MarkerStep.CheckOverlap, initial.Step);
        // 两次投影都须满足 60 px 加残差和取整余量。校准后仅余 60.76 px，不能授权管理。
        var result = MarkerPlacement.Recheck(default, moved, grid, initial, [old], 1920, 1080,
            new TpTask.MapProjectionTransform(.98, 1, 14, 0), 1);
        Assert.Equal(MarkerStep.Unconfirmed, result.Choice.Step);
    }

    [Theory]
    [InlineData(960, 541, true)]
    [InlineData(920, 542, true)]
    [InlineData(946, 577, true)]
    [InlineData(995, 581, true)]
    [InlineData(917, 590, false)]
    [InlineData(1023, 637, false)]
    public void LoggedPositionsCheckClearanceBeforeAnyMapClick(int x, int y, bool close)
    {
        var grid = new MarkerProjection(x + Destination.X, y + Destination.Y, 1, 1);
        MarkerStep Decide(params MapTarget[] hits) =>
            MarkerPlacement.Decide(Destination, Path, grid, hits, 1920, 1080).Step;

        Assert.Equal(close ? MarkerStep.TooClose : MarkerStep.Create, Decide());
        Assert.Equal(close ? MarkerStep.TooClose : MarkerStep.Reuse, Decide(Icon(x, y)));
        // 管理入口也必须满足与角色的净距。
        Assert.Equal(close || MarkerPlacement.CenterDistance(new Point(x + 12, y), 1920, 1080) < 60 ? MarkerStep.TooClose : MarkerStep.CheckOverlap, Decide(Icon(x + 12, y)));
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    public void ZoomUsesActualProjectionAndRejectsInsufficientSeparationAtMaximum(int width, int height)
    {
        double scale = width / 1920d;
        var grid = new MarkerProjection(width / 2d, height / 2d, scale, scale);
        var point = new Point2d(-40, 0);
        var first = MarkerPlacement.Decide(point, Path, grid, [], width, height);
        Assert.Equal(MarkerStep.TooClose, first.Step);
        var limit = MarkerPlacement.ZoomForClearance(2, 2, 40 * scale, width, point);
        Assert.Equal(1.25, limit, 6);
        var enlarged = grid with { PixelsPerUnit = scale * 2 / limit };
        Assert.Equal(MarkerStep.Create, MarkerPlacement.Decide(point, Path, enlarged, [], width, height).Step);

        var near = new Point2d(-.017, 0);
        Assert.Equal(1, MarkerPlacement.ZoomForClearance(2, 2, scale, width, near));
        var last = MarkerPlacement.Decide(near, Path, grid with { PixelsPerUnit = scale * 2 }, [], width, height);
        Assert.Equal(MarkerStep.TooClose, last.Step);
        var error = Assert.Throws<InvalidOperationException>(() =>
            MarkerPlacement.ZoomForClearance(1.03, 1, scale * 2, width, near));
        Assert.Contains("拒绝路线", error.Message);
    }

    [Fact]
    public void ConfirmationChecksZoomAndScaleWithoutReusingOldProjection()
    {
        var grid = Grid(1);
        var created = new MapMarkerNavigation.MarkerView(
            MarkerPlacement.Decide(Destination, Path, grid, [], 1920, 1080),
            grid.Project(Destination), 2.01, grid, default);
        Assert.True(created.CanConfirm(2.03, grid with { OffsetX = grid.OffsetX + 45 }));
        Assert.False(created.CanConfirm(2.03, grid with { PixelsPerUnitY = 1.03 }));
        Assert.False(created.CanConfirm(2.03, default));
        Assert.False(created.CanConfirm(1.5, grid));
        Assert.False(created.CanConfirm(double.NaN, grid));
    }

    [Fact]
    public void ViewKeepsFractionalCenterAndRejectsDistortedOrInvalidBounds()
    {
        var rect = new Rect(-500, -200, 1611, 907);
        var grid = MarkerProjection.FromView(rect, 1920, 1080, 2)!.Value;
        Assert.Equal(305.5, grid.WorldCenter(1920, 1080).X, 6);
        Assert.Equal(253.5, grid.WorldCenter(1920, 1080).Y, 6);
        Assert.Equal(new Point(960, 540), grid.Project(new Point2d(305.5, 253.5)));
        Assert.Equal(new Point(1920, 1080), grid.Project(new Point2d(-500, -200)));
        Assert.Null(MarkerProjection.FromView(rect, 1920, 1080, double.NaN));
        Assert.Null(MarkerProjection.FromView(default, 1920, 1080, 2));
        Assert.Null(MarkerProjection.FromView(rect, 1920, 1080, 1));
        Assert.Null(MarkerProjection.FromView(rect, 1920, 900, 2));
    }

    [Fact]
    public void DeletionRejectsCompetingObstacleAndUnstableScale()
    {
        var old = Icon(820, 500);
        var grid = Grid(2.36);
        var plan = MarkerPlacement.Decide(Destination, Path, grid, [old], 1920, 1080);
        var view = new MapMarkerNavigation.MarkerView(plan, grid.Project(Destination), 1.02, grid, default);
        Assert.Equal(MarkerStep.Obstructed, MarkerPlacement.Decide(Destination, Path, grid,
            [old, Icon(800, 505, Statue)], 1920, 1080).Step);
        Assert.False(view.IsStableWith(view with { Grid = Grid(2.18) }, 1920, 1080));
    }

    [Fact]
    public void StableOldIconDoesNotAuthorizeCleanupWhenProjectionJumps()
    {
        var first = new MapMarkerNavigation.MarkerView(new MarkerPlacement(MarkerStep.CheckOverlap, new Point(1050, 534), Blocker: new Point(1043, 535)),
            new Point(1048, 535), 2.01, Grid(1), default);
        Assert.False(first.IsStableWith(first with { Projected = new Point(1015, 535) }, 1920, 1080));
        Assert.True(first.IsStableWith(first with { Projected = new Point(1048, 537) }, 1920, 1080));
    }

    [Fact]
    public void CalibrationCanTurnOverlapIntoReuse()
    {
        var result = Calibrate(Icon(804, 500), 3, 1);
        Assert.Equal(MarkerStep.Reuse, result.Step);
        Assert.Equal(new Point(804, 500), result.Pixel);
        Assert.Equal(2 / 2.36, result.Error!.Value, 6);
    }

    [Fact]
    public void CleanupRequiresVerifiedBullCenterAndNeverFallsBackToCreation()
    {
        Assert.Equal(MarkerStep.CheckOverlap, Calibrate(Icon(831, 533), 0, 1).Step);
        Assert.Equal(MarkerStep.Unconfirmed, Calibrate(Icon(857, 500), -2, 1).Step);
        var verified = Calibrate(Icon(810, 500), 1, 1);
        Assert.Equal(MarkerStep.CheckOverlap, verified.Step);
        Assert.Equal(new Point(810, 500), verified.Pixel);
        Assert.Equal(MarkerStep.CheckOverlap, MarkerPlacement.Decide(Destination, Target, Grid(2.36),
            [Icon(810, 500), Icon(790, 500)], 1920, 1080).Step);
    }

    // 使用与生产相同的初次投影和校准后复核，覆盖跨越复用阈值的情况。
    private static MarkerPlacement Calibrate(MapTarget bull, double dx, double residual)
    {
        var grid = Grid(2.36);
        var plan = MarkerPlacement.Decide(Destination, Target, grid, [bull], 1920, 1080);
        Assert.Equal(MarkerStep.CheckOverlap, plan.Step);
        return MarkerPlacement.Recheck(Destination, Target, grid, plan, [bull], 1920, 1080,
            new TpTask.MapProjectionTransform(1, 1, dx, 0), residual).Choice;
    }

    [Fact]
    public void DeletionCannotRelyOnBackgroundOrOnePair()
    {
        Assert.False(TpTask.IsMarkerLocationVerified(0, 0, 0, 1));
        Assert.False(TpTask.IsMarkerLocationVerified(1, 0, 0, 1));
        Assert.False(TpTask.IsMarkerLocationVerified(2, double.NaN, 0, 1));
        Assert.False(TpTask.IsMarkerLocationVerified(3, 1, 4, 1));
        Assert.False(TpTask.IsMarkerLocationVerified(3, 2, 1, .5));
        Assert.True(TpTask.IsMarkerLocationVerified(2, 1, 2, 1));
    }

    [Fact]
    public void ConfirmationReprojectsExistingBullsAfterPanning()
    {
        var before = Grid(1);
        var after = before with { OffsetX = before.OffsetX + 80, OffsetY = before.OffsetY - 15 };
        var projected = after.Project(Destination);
        Assert.Equal(new Point(880, 485), projected);
        var old = before.Unproject(new Point(800, 500));
        var visible = new[] { Icon(projected.X, projected.Y) };
        Assert.Equal(MarkerStep.Unconfirmed, MarkerPlacement.Decide(Destination, Path, after, visible,
            1920, 1080, [after.Project(old)]).Step);
        Assert.Equal(MarkerStep.Reuse, MarkerPlacement.Decide(Destination, Path, after, visible,
            1920, 1080, [after.Project(before.Unproject(new Point(880, 485)))]).Step);
    }

    [Theory]
    [InlineData(900, false)] // 定位误偏 100 像素，刚好命中旧牛头原位置
    [InlineData(902, false)] // 旧图标中心取整误差
    [InlineData(960, true)]  // 视口平移，原位置和重投影位置均无冲突
    public void ConfirmationMustNotSelectAnOldPixel(int oldX, bool allowed)
    {
        var before = Grid(1);
        var after = before with { OffsetX = before.OffsetX + 100 };
        var pixel = new Point(oldX, 500);
        var world = before.Unproject(pixel);
        var choice = MarkerPlacement.Decide(Destination, Path, after, [Icon(900, 500)],
            1920, 1080, [after.Project(world)]);
        var view = new MapMarkerNavigation.MarkerView(choice, after.Project(Destination), 2, after, default);
        var clicks = new List<Point>();
        Assert.Equal(allowed, view.TryClickBull([(pixel, world)], 1920, clicks.Add));
        Assert.Equal(allowed ? 1 : 0, clicks.Count);
    }

    [Fact]
    public void UnsupportedModeFailsBeforeMapIsOpened()
    {
        var node = new WaypointForTrack(new Waypoint { MoveMode = "climb" }, "Teyvat", "TemplateMatch");
        Assert.Throws<ArgumentException>(() => MarkerMovement.FromWaypoint(node, false, 20));
        node.MoveMode = "walk";
        node.GameX = double.NaN;
        Assert.Throws<ArgumentException>(() => MarkerMovement.FromWaypoint(node, false, 20));
    }
}
