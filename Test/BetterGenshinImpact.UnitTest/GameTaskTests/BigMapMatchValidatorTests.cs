using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

// 验证大地图特征匹配的中心误差和几何约束。
public class BigMapMatchValidatorTests
{
    // 截图上的四个角点。
    private static readonly Point2f[] Query = [new(0, 0), new(80, 0), new(80, 60), new(0, 60)];
    // 截图中心位于两条对角线的交点。
    private static readonly Point2f QueryCenter = new(40, 30);
    // 把截图坐标放大 1.5 倍，再平移 (10, 20) 得到底图坐标。
    private static readonly Point2f[] Train = [new(10, 20), new(130, 20), new(130, 110), new(10, 110)];
    // 同一变换下的底图中心，用作误差基准。
    private static readonly Point2f TrainCenter = new(70, 65);

    // 用生产单应变换和投影链验证中央九点，默认路径仍保留未经校验的外接矩形。
    [Fact]
    public void RejectDistortedViewportWithCentralInliers()
    {
        var query = (from x in new[] { 230, 240, 250 }
                     from y in new[] { 125, 135, 145 }
                     select new Point2f(x, y)).ToArray();
        var train = query.Select(p => new Point2f(500 + 1.25f * (p.X - 240), 500 + .75f * (p.Y - 135))).ToArray();
        var size = new Size(480, 270);
        var raw = Feature2DExtensions.ProjectCorners(query, train, size, null, new());
        Assert.Equal(new Rect(200, 398, 601, 204), Cv2.BoundingRect(raw));
        Assert.Empty(Feature2DExtensions.ProjectCorners(query, train, size, 5, new()));
        var translated = query.Select(p => new Point2f(p.X + 260, p.Y + 365)).ToArray();
        Assert.Equal(4, Feature2DExtensions.ProjectCorners(query, translated, size, 5, new()).Length);
    }

    // 只使用内点，验证中心误差恰好达到阈值及超限时的判定。
    [Fact]
    public void IgnoresOutliersAndChecksOriginalCenterInTrainPixels()
    {
        using var mask = new Mat(5, 1, MatType.CV_8UC1, Scalar.All(1));
        mask.Set<byte>(4, 0, 0);
        Point2f[] src = [.. Query, new(20, 25)];
        Point2f[] dst = [.. Train, new(1200, -3000)];

        Assert.True(BigMapMatchValidator.IsValid(src, dst, mask, QueryCenter, TrainCenter, 5));
        Assert.True(BigMapMatchValidator.IsValid(src, dst, mask, QueryCenter, new Point2f(73, 69), 5));
        Assert.False(BigMapMatchValidator.IsValid(src, dst, mask, QueryCenter, new Point2f(74, 69), 5));
        Assert.False(BigMapMatchValidator.IsValid(src, dst, mask, QueryCenter, new Point2f(float.NaN, 65), 5));
    }

    // 中心正确但比例为负或两轴缩放不一致时仍应拒绝。
    [Fact]
    public void RejectsInvalidScaleOrDistortionEvenWithCorrectCenter()
    {
        using var mask = new Mat(4, 1, MatType.CV_8UC1, Scalar.All(1));
        Point2f[] reversed = [Train[2], Train[3], Train[0], Train[1]];
        Point2f[] stretched = [new(10, 40), new(130, 40), new(130, 90), new(10, 90)];

        Assert.False(BigMapMatchValidator.IsValid(Query, reversed, mask, QueryCenter, TrainCenter, 200));
        Assert.False(BigMapMatchValidator.IsValid(Query, stretched, mask, QueryCenter, TrainCenter, 5));
    }

    // 任一侧的内点不足、重复导致独立位置不足或全部共线时均无法定位。
    [Fact]
    public void RejectsInsufficientDistinctOrCollinearInliersOnEitherSide()
    {
        using var mask = new Mat(4, 1, MatType.CV_8UC1, Scalar.All(1));
        Point2f[] duplicated = [Query[0], Query[1], Query[2], Query[2]];
        Point2f[] collinear = [new(0, 0), new(10, 10), new(20, 20), new(30, 30)];

        foreach (var points in new[] { duplicated, collinear })
        {
            Assert.False(BigMapMatchValidator.IsValid(points, Train, mask, QueryCenter, TrainCenter, 200));
            Assert.False(BigMapMatchValidator.IsValid(Query, points, mask, QueryCenter, TrainCenter, 200));
        }
        mask.Set<byte>(3, 0, 0);
        Assert.False(BigMapMatchValidator.IsValid(Query, Train, mask, QueryCenter, TrainCenter, 5));
    }
}
