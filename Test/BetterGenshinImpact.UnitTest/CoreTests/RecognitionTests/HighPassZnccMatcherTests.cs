using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;

/// <summary>验证天气变化、零方差窗口和结构门控的数值行为。</summary>
public sealed class HighPassZnccMatcherTests
{
    /// <summary>叠加强烈仿射亮度变化和线性渐变后，定位误差仍小于一像素。</summary>
    [Theory]
    [InlineData(0.35, -35)]
    [InlineData(0.50, 80)]
    public void WeatherAffineAndGradientPreservePosition(double factor, double offset)
    {
        using var source = Texture(167, 173, 2026);
        var expected = new Point(66, 78);
        using var patch = new Mat(source, new Rect(expected, new Size(52, 52)));
        using var template = new Mat();
        patch.ConvertTo(template, MatType.CV_8UC1, factor, offset);
        for (int y = 0; y < template.Height; y++)
        {
            for (int x = 0; x < template.Width; x++)
            {
                int value = template.At<byte>(y, x) + (x - y) / 8;
                template.Set(y, x, (byte)Math.Clamp(value, 0, 255));
            }
        }

        using var mask = new Mat(template.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(26, 26), 24, Scalar.All(255), -1);
        Cv2.Circle(mask, new Point(35, 30), 4, Scalar.All(0), -1);
        Cv2.Circle(template, new Point(35, 30), 4, Scalar.All(255), -1);
        using var sourceHp = HighPassZnccMatcher.ComputeHighPassFloat(source, 9);
        using var maskF = new Mat();
        using var templateHp = HighPassZnccMatcher.PrepareTemplate(template, mask, 9, maskF);

        var (position, score, margin) = HighPassZnccMatcher.MatchMaskedZncc(sourceHp, templateHp, maskF, 2f, 6);

        Assert.InRange(position.DistanceTo(expected), 0, 1);
        Assert.InRange(score, 0.40f, 1f);
        Assert.InRange(margin, 0.15f, 2f);
    }

    /// <summary>纯色填充和零能量模板均得出有限的无效分数。</summary>
    [Fact]
    public void ConstantWindowsAndTemplateAreRejected()
    {
        using var source = new Mat(90, 95, MatType.CV_32FC1, Scalar.All(12));
        using var template = Texture(52, 52, 917);
        using var templateHp = HighPassZnccMatcher.ComputeHighPassFloat(template, 9);
        using var maskF = new Mat(template.Size(), MatType.CV_32FC1, Scalar.All(1));

        var result = HighPassZnccMatcher.MatchMaskedZncc(source, templateHp, maskF, 2f, 6);
        Assert.Equal(default, result);

        using var constantTemplate = new Mat(template.Size(), MatType.CV_32FC1, Scalar.All(0));
        result = HighPassZnccMatcher.MatchMaskedZncc(source, constantTemplate, maskF, 2f, 6);
        Assert.Equal(default, result);
    }

    /// <summary>与底图无关的随机遮挡或平滑渐变均无法通过联合门槛。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OcclusionIsRejected(bool smooth)
    {
        using var source = Texture(165, 159, 117);
        using var template = Texture(52, 52, 217);
        if (smooth)
        {
            for (int y = 0; y < template.Height; y++)
            {
                for (int x = 0; x < template.Width; x++)
                {
                    template.Set(y, x, (byte)(90 + y + x));
                }
            }
        }

        using var sourceHp = HighPassZnccMatcher.ComputeHighPassFloat(source, 9);
        using var templateHp = HighPassZnccMatcher.ComputeHighPassFloat(template, 9);
        using var mask = new Mat(template.Size(), MatType.CV_32FC1, Scalar.All(1));

        var (_, score, margin) = HighPassZnccMatcher.MatchMaskedZncc(sourceHp, templateHp, mask, 2f, 6);

        Assert.InRange(score, 0f, 0.399f);
        Assert.InRange(margin, 0f, 0.149f);
    }

    /// <summary>单补丁能区分高相关、低相关和无足够纹理。</summary>
    [Fact]
    public void PearsonSeparatesTheThreeGateStates()
    {
        using var template = Texture(52, 52, 881);
        using var good = new Mat();
        template.ConvertTo(good, MatType.CV_8UC1, 0.5, 75);
        using var unrelated = Texture(52, 52, 882);
        using var flat = new Mat(template.Size(), MatType.CV_8UC1, Scalar.All(194));
        using var mask = new Mat(template.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(26, 26), 24, Scalar.All(31), -1);

        var accepted = HighPassZnccMatcher.ComputeMaskedPearson(good, template, mask);
        Assert.True(accepted.Verifiable);
        Assert.InRange(accepted.Correlation, 0.99f, 1f);
        Assert.InRange(accepted.MaskCoverage, 0.8f, 1f);

        var wrong = HighPassZnccMatcher.ComputeMaskedPearson(unrelated, template, mask);
        Assert.True(wrong.Verifiable);
        Assert.InRange(wrong.Correlation, -0.20f, 0.20f);

        var unverifiable = HighPassZnccMatcher.ComputeMaskedPearson(flat, template, mask);
        Assert.False(unverifiable.Verifiable);
        Assert.Equal(0f, unverifiable.Correlation);
    }

    /// <summary>二次拟合仅接受有限、负定且在邻域内的峰。</summary>
    [Fact]
    public void SubpixelFitKeepsIntegerPeakWhenNeighborhoodIsInvalid()
    {
        using var scores = new Mat(3, 3, MatType.CV_32FC1);
        var center = new Point(1, 1);
        var expected = new Point2f(1.25f, 0.65f);
        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 3; x++)
            {
                float dx = x - expected.X, dy = y - expected.Y;
                scores.Set(y, x, 1f - dx * dx - dy * dy + 0.4f * dx * dy);
            }
        }

        Assert.InRange(HighPassZnccMatcher.FitMaxSubPix(scores, center).DistanceTo(expected), 0, 1e-5);
        scores.Set(0, 0, float.NaN);
        Assert.Equal((Point2f)center, HighPassZnccMatcher.FitMaxSubPix(scores, center));
        Assert.Equal(default, HighPassZnccMatcher.FitMaxSubPix(scores, new Point(0, 0)));
        scores.SetTo(Scalar.All(0));
        scores.Set(0, 1, 0.8f);
        scores.Set(2, 1, 0.8f);
        scores.Set(1, 0, -0.8f);
        scores.Set(1, 2, -0.8f);
        Assert.Equal((Point2f)center, HighPassZnccMatcher.FitMaxSubPix(scores, center));
    }

    /// <summary>结果小于 3×3 时，整数峰与返回坐标保持一致。</summary>
    [Fact]
    public void TinyScoreMapReturnsItsIntegerPeak()
    {
        using var image = Texture(4, 4, 118);
        using var template = new Mat(image, new Rect(1, 1, 3, 3));

        var (position, peak, _) = TemplateMatchHelper.MatchTemplateSubPixWithLoc(image, template, TemplateMatchModes.SqDiff, null);

        Assert.Equal(new Point(1, 1), peak);
        Assert.Equal((Point2f)peak, position);
    }

    /// <summary>精搜模板和底图降采样采用一致网格，含图层缩放时仍能准确回算。</summary>
    [Fact]
    public void FineLayerMatchRestoresWorldCoordinate()
    {
        using var grayMap = Texture(420, 438, 702);
        using var coarse = new Mat(52, 52, MatType.CV_8UC3, Scalar.All(0));
        using var matcher = new FastSqDiffMatcher(coarse, new Size(52, 52));
        var layer = new BaseMapLayerByTemplateMatch { CoarseColorMatcher = matcher, Scale = 3, Left = 500, Top = 400 };
        layer.FineGrayMap.Dispose();
        layer.FineGrayMap = grayMap;
        var topLeft = new Point(49, 63);
        using var patch = new Mat(grayMap, new Rect(topLeft, new Size(260, 260)));
        using var downsampled = new Mat();
        Cv2.Resize(patch, downsampled, new Size(130, 130), interpolation: InterpolationFlags.Area);
        using var template = new Mat();
        downsampled.ConvertTo(template, MatType.CV_8UC1, 0.50, 80);
        using var mask = new Mat(template.Size(), MatType.CV_8UC1, Scalar.All(255));
        using var maskF = new Mat();
        using var hp = HighPassZnccMatcher.PrepareTemplate(template, mask, 17, maskF);
        var expected = new Point2f(500 - (topLeft.X + 130) / 3f, 400 - (topLeft.Y + 130) / 3f);

        var (pos, score) = layer.ExactMatchHighPassZncc(hp, maskF, expected + new Point2f(2, -2));

        Assert.InRange(pos.DistanceTo(expected) * 3, 0, 1);
        Assert.InRange(score, 0.75f, 1f);
    }

    /// <summary>生成灰度变化明显、种子固定的细纹理。</summary>
    internal static Mat Texture(int rows, int cols, int seed)
    {
        var pixels = new byte[rows * cols];
        var random = new Random(seed);
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)random.Next(138, 255);
        }
        using var raw = Mat.FromPixelData(rows, cols, MatType.CV_8UC1, pixels);
        var image = new Mat();
        Cv2.GaussianBlur(raw, image, new Size(3, 3), 0.55);
        return image;
    }
}
