using System.Runtime.InteropServices;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;

/// <summary>H-IVF RootSIFT 索引与 3-DOF 平移缩放 RANSAC 单元测试。</summary>
public sealed class HIvfAndRansacTests
{
    [Fact]
    public void AngleAndCircDist_WrapCorrectly()
    {
        Assert.Equal(0, HIvfIndex.AngleDegToU8(0f));
        Assert.Equal(0, HIvfIndex.AngleDegToU8(360f));
        Assert.Equal(128, HIvfIndex.AngleDegToU8(180f));
        Assert.Equal(10, HIvfIndex.CircDistU8(250, 4));
        Assert.Equal(10, HIvfIndex.CircDistU8(4, 250));
    }

    [Fact]
    public void HIvfIndex_RecoversSyntheticMatchesWithNoise()
    {
        const int n = 512;
        const int dim = HIvfIndex.SiftDim;
        var kps = new KeyPoint[n];
        var raw = new byte[n * dim];
        ulong rng = 0x1234_5678_9ABC_DEF0UL;

        for (int i = 0; i < n; i++)
        {
            kps[i] = new KeyPoint(i * 3f, i * 2f, 10f, i % 360);
            for (int d = 0; d < dim; d++)
            {
                rng ^= rng << 13;
                rng ^= rng >> 7;
                rng ^= rng << 17;
                raw[i * dim + d] = (byte)(rng & 0xFF);
            }
        }

        using var descMat = new Mat(n, dim, MatType.CV_8UC1);
        Marshal.Copy(raw, 0, descMat.Data, raw.Length);

        HIvfIndex.ExtractFeaturesToU7(kps, descMat, false, out var pts, out var angles, out var u7, out var norms);
        var index = HIvfIndex.BuildFromU7(pts, angles, u7, norms, 8, 8);
        Assert.Equal(n, index.Count);

        const int qN = 20;
        var qRaw = new byte[qN * dim];
        for (int i = 0; i < qRaw.Length; i++)
        {
            qRaw[i] = (byte)Math.Min(255, raw[i] + 1);
        }

        using var qMat = new Mat(qN, dim, MatType.CV_8UC1);
        Marshal.Copy(qRaw, 0, qMat.Data, qRaw.Length);
        var qKps = kps.Take(qN).ToArray();
        HIvfIndex.ExtractFeaturesToU7(qKps, qMat, false, out var qPts, out var qAng, out var qU7, out var qNorms);

        var src = new List<Point2d>();
        var dst = new List<Point2d>();
        index.MatchRatio(qPts, qAng, qU7, qNorms, 2, 8, HIvfIndex.DefaultAngleTolU8, HIvfIndex.RatioSqNum, HIvfIndex.RatioSqDen, src, dst);
        Assert.True(src.Count >= 18, $"expected >=18/20 matches, got {src.Count}");
        for (int i = 0; i < src.Count; i++)
        {
            Assert.True(Math.Abs(src[i].X - dst[i].X) < 1e-3 && Math.Abs(src[i].Y - dst[i].Y) < 1e-3);
        }
    }

    [Fact]
    public void TranslationScaleRansac_RecoversTransformAndRejectsOutliers()
    {
        const double trueScale = 2.5;
        const double trueTx = 123.4;
        const double trueTy = -56.7;
        var src = new List<Point2d>();
        var dst = new List<Point2d>();

        // 15 个精确内点
        for (int i = 0; i < 15; i++)
        {
            double sx = 10 + i * 11;
            double sy = 20 + (i % 5) * 19;
            src.Add(new Point2d(sx, sy));
            dst.Add(new Point2d(trueScale * sx + trueTx, trueScale * sy + trueTy));
        }

        // 5 个离群点
        for (int i = 0; i < 5; i++)
        {
            src.Add(new Point2d(i * 17, i * 23));
            dst.Add(new Point2d(999 - i * 31, -888 + i * 47));
        }

        var fit = TranslationScaleRansac.Fit(src, dst, 2.0);
        Assert.NotNull(fit);
        Assert.Equal(15, fit.Value.Inliers);
        Assert.InRange(fit.Value.Scale, trueScale - 1e-4, trueScale + 1e-4);
        Assert.InRange(fit.Value.Tx, trueTx - 1e-3, trueTx + 1e-3);
        Assert.InRange(fit.Value.Ty, trueTy - 1e-3, trueTy + 1e-3);

        var transform = fit.Value.ToFeatureTransform(new Size(156, 156));
        Assert.True(transform.IsUniformScale(0.05f));
    }
}
