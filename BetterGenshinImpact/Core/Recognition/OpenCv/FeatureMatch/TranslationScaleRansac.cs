using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

/// <summary>
/// 3-DOF 平移 + 等比缩放拟合结果：<c>x' = Scale * x + Tx, y' = Scale * y + Ty</c>。
/// </summary>
internal readonly record struct TranslationScaleFit(double Scale, double Tx, double Ty, int Inliers)
{
    /// <summary>将查询图坐标映射至训练底图坐标。</summary>
    public Point2f MapPoint(double x, double y) => new((float)(Scale * x + Tx), (float)(Scale * y + Ty));

    /// <summary>转换为通用 <see cref="FeatureTransform"/>，便于复用现有校验逻辑。</summary>
    public FeatureTransform ToFeatureTransform(Size querySize)
    {
        var center = MapPoint(querySize.Width * 0.5, querySize.Height * 0.5);
        return new FeatureTransform(center, new Point2f((float)Scale, 0f), new Point2f(0f, (float)Scale), Inliers);
    }
}

/// <summary>
/// 3-DOF 纯平移 + 等比缩放 RANSAC 拟合器（移植自 Rust 版 <c>fit_translation_scale_ransac</c>）。
/// 相比 8-DOF <c>FindHomography</c>，在低内点或动态标点遮挡下不会引入透视梯形畸变。
/// </summary>
internal static class TranslationScaleRansac
{
    /// <summary>
    /// 对匹配点对执行 3-DOF 平移缩放 RANSAC 拟合与两轮闭式最小二乘精修。
    /// </summary>
    public static TranslationScaleFit? Fit(IReadOnlyList<Point2d> src, IReadOnlyList<Point2d> dst, double reprojThresh = 3.0)
    {
        int n = src.Count;
        if (n < 2 || n != dst.Count || !double.IsFinite(reprojThresh) || reprojThresh <= 0.0)
        {
            return null;
        }

        double threshSq = reprojThresh * reprojThresh;
        int bestInliers = 0;
        double bestErrSum = double.PositiveInfinity;
        bool hasModel = false;
        double bestScale = 1.0, bestTx = 0.0, bestTy = 0.0;

        void EvaluatePair(int i, int j)
        {
            double dsx = src[j].X - src[i].X;
            double dsy = src[j].Y - src[i].Y;
            double denom = dsx * dsx + dsy * dsy;
            if (denom < 16.0)
            {
                return;
            }

            double ddx = dst[j].X - dst[i].X;
            double ddy = dst[j].Y - dst[i].Y;
            double scale = (dsx * ddx + dsy * ddy) / denom;
            if (!double.IsFinite(scale) || scale is < 0.01 or > 100.0)
            {
                return;
            }

            double tx = dst[i].X - scale * src[i].X;
            double ty = dst[i].Y - scale * src[i].Y;

            // 拒绝方向/旋转不一致的样本对
            double ex1 = scale * src[j].X + tx - dst[j].X;
            double ey1 = scale * src[j].Y + ty - dst[j].Y;
            if (ex1 * ex1 + ey1 * ey1 > threshSq)
            {
                return;
            }

            int inliers = 0;
            double errSum = 0.0;
            for (int k = 0; k < n; k++)
            {
                double ex = scale * src[k].X + tx - dst[k].X;
                double ey = scale * src[k].Y + ty - dst[k].Y;
                double e2 = ex * ex + ey * ey;
                if (e2 <= threshSq)
                {
                    inliers++;
                    errSum += e2;
                }
            }

            if (inliers > bestInliers || (inliers == bestInliers && errSum < bestErrSum))
            {
                bestInliers = inliers;
                bestErrSum = errSum;
                bestScale = scale;
                bestTx = tx;
                bestTy = ty;
                hasModel = true;
            }
        }

        if (n <= 45)
        {
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    EvaluatePair(i, j);
                }
            }
        }
        else
        {
            // 确定性 xorshift64 采样，避免非确定性抖动
            ulong rng = 0x9E37_79B9_7F4A_7C15UL ^ (ulong)n;
            const int maxIters = 1000;
            for (int iter = 0; iter < maxIters; iter++)
            {
                rng ^= rng << 13;
                rng ^= rng >> 7;
                rng ^= rng << 17;
                int i = (int)(rng % (ulong)n);

                rng ^= rng << 13;
                rng ^= rng >> 7;
                rng ^= rng << 17;
                int j = (int)(rng % (ulong)(n - 1));
                if (j >= i)
                {
                    j++;
                }

                EvaluatePair(i, j);
                if (iter >= 200 && bestInliers * 100 >= n * 85)
                {
                    break;
                }
            }
        }

        if (!hasModel)
        {
            return null;
        }

        double curScale = bestScale;
        double curTx = bestTx;
        double curTy = bestTy;
        if (bestInliers < 4)
        {
            return new TranslationScaleFit(curScale, curTx, curTy, bestInliers);
        }

        // 两轮内点闭式最小二乘精修
        int finalInliers = bestInliers;
        for (int round = 0; round < 2; round++)
        {
            int cnt = 0;
            double sumSx = 0, sumSy = 0, sumDx = 0, sumDy = 0;
            for (int k = 0; k < n; k++)
            {
                double ex = curScale * src[k].X + curTx - dst[k].X;
                double ey = curScale * src[k].Y + curTy - dst[k].Y;
                if (ex * ex + ey * ey <= threshSq)
                {
                    cnt++;
                    sumSx += src[k].X;
                    sumSy += src[k].Y;
                    sumDx += dst[k].X;
                    sumDy += dst[k].Y;
                }
            }

            if (cnt < 2)
            {
                break;
            }

            double inv = 1.0 / cnt;
            double meanSx = sumSx * inv;
            double meanSy = sumSy * inv;
            double meanDx = sumDx * inv;
            double meanDy = sumDy * inv;

            double num = 0, den = 0;
            for (int k = 0; k < n; k++)
            {
                double ex = curScale * src[k].X + curTx - dst[k].X;
                double ey = curScale * src[k].Y + curTy - dst[k].Y;
                if (ex * ex + ey * ey <= threshSq)
                {
                    double csx = src[k].X - meanSx;
                    double csy = src[k].Y - meanSy;
                    double cdx = dst[k].X - meanDx;
                    double cdy = dst[k].Y - meanDy;
                    num += csx * cdx + csy * cdy;
                    den += csx * csx + csy * csy;
                }
            }

            if (den < 1e-6)
            {
                break;
            }

            double newScale = num / den;
            if (!double.IsFinite(newScale) || newScale is < 0.01 or > 100.0)
            {
                break;
            }

            curScale = newScale;
            curTx = meanDx - curScale * meanSx;
            curTy = meanDy - curScale * meanSy;

            int newInliers = 0;
            for (int k = 0; k < n; k++)
            {
                double ex = curScale * src[k].X + curTx - dst[k].X;
                double ey = curScale * src[k].Y + curTy - dst[k].Y;
                if (ex * ex + ey * ey <= threshSq)
                {
                    newInliers++;
                }
            }

            finalInliers = newInliers;
        }

        return new TranslationScaleFit(curScale, curTx, curTy, finalInliers);
    }
}
