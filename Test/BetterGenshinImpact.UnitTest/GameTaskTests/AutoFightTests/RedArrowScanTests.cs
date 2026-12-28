using BetterGenshinImpact.GameTask.AutoFight.Model;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

/// <summary>环带、颜色、遮挡和数组池的回归测试。</summary>
public class RedArrowScanTests
{
    /// <summary>奇数尺寸和常用画面逐像素对照原公式。</summary>
    [Theory]
    [InlineData(641, 359)]
    [InlineData(1024, 768)]
    [InlineData(1920, 1080)]
    public void ScanLinesMatchOriginalFourierBand(int width, int height)
    {
        // 直接逐像素计算旧公式，不复用扫描线的跨步判断。
        var rows = AvatarRecognition.GetArrowRows(width, height);
        double scale = width / 1920.0;
        int index = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            double dx = x - width * 0.5, dy = y - height * 0.5;
            double phi = Math.Atan2(dy, dx);
            double v = 462.60;
            v += -0.72 * Math.Cos(phi) + -26.55 * Math.Sin(phi);
            v += 41.49 * Math.Cos(2 * phi) + 0.10 * Math.Sin(2 * phi);
            v += 0.17 * Math.Cos(3 * phi) + -2.63 * Math.Sin(3 * phi);
            v += 4.09 * Math.Cos(4 * phi) + -0.27 * Math.Sin(4 * phi);
            bool expected = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - v * scale) <= 50 * scale;
            bool included = index < rows.Length && rows[index].Y == y && x >= rows[index].Start;
            if (expected != included) Assert.Fail($"环带不符 ({x}, {y})");
            if (included && x + 1 == rows[index].End) index++;
        }
        Assert.Equal(rows.Length, index);
    }

    /// <summary>连续识别及尺寸切换时保证血条遮挡和矩形正确。</summary>
    [Fact]
    public void PreservesOcclusionThresholdAndClearsPooledMask()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        var arrow = new Scalar(100, 70, 245);
        var hp = new Scalar(90, 90, 255);
        var rects = new List<Rect>();
        var inner = new Rect(1456, 526, 13, 29);
        frame.Rectangle(inner, arrow, -1);
        frame.Rectangle(new Rect(1490, 540, 4, 1), hp, -1);
        Assert.Empty(AvatarRecognition.AnalyzeRedArrows(frame, rects));
        frame.Set(540, 1494, new Vec3b(90, 90, 255));
        Assert.Equal(0d, Assert.Single(AvatarRecognition.AnalyzeRedArrows(frame, rects)));
        Assert.Equal(inner, Assert.Single(rects));

        using var small = new Mat(360, 640, MatType.CV_8UC3, Scalar.Black);
        Assert.Empty(AvatarRecognition.AnalyzeRedArrows(small));
        frame.SetTo(Scalar.Black);
        frame.Rectangle(new Rect(1468, 526, 14, 29), arrow, -1);
        Assert.Empty(AvatarRecognition.AnalyzeRedArrows(frame));
        frame.Rectangle(inner, arrow, -1);
        Assert.Equal(0d, Assert.Single(AvatarRecognition.AnalyzeRedArrows(frame, rects)));
        Assert.Equal(new Rect(1456, 526, 26, 29), rects[1]);
    }

    /// <summary>遮挡按箭头方向判断，血条本身不必位于拟合环带内。</summary>
    [Fact]
    public void CountsHpOutsideItsOwnRingWhenItOccludesTheArrow()
    {
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        // 45° 方向只保留内尖。血条位于箭头方向的 +50px 内，但在自身方向的 +50px 外。
        for (int dy = -14; dy <= 14; dy++)
        for (int dx = -14 + Math.Abs(dy); dx <= 14 - Math.Abs(dy); dx++)
            frame.Set(845 + dy, 1265 + dx, new Vec3b(100, 70, 245));
        Assert.Empty(AvatarRecognition.AnalyzeRedArrows(frame));
        frame.Rectangle(new Rect(1281, 901, 5, 1), new Scalar(90, 90, 255), -1);
        Assert.Equal(45d, Assert.Single(AvatarRecognition.AnalyzeRedArrows(frame)), 8);
    }
}
