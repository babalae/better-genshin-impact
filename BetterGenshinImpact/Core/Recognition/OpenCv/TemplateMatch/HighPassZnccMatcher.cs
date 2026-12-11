using System;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;

/// <summary>单个整数补丁中，圆内覆盖率和灰度结构的检验结果。</summary>
/// <param name="Verifiable">掩膜覆盖和双方纹理都足以进行比较。</param>
/// <param name="Correlation">掩膜内皮尔逊相关系数。</param>
/// <param name="MaskCoverage">有效像素数相对于小地图圆面积的比例。</param>
internal readonly record struct StructuralGateResult(
    bool Verifiable, float Correlation, float MaskCoverage);

/// <summary>通过局部结构比较定位受亮度变化干扰的小地图。</summary>
internal static class HighPassZnccMatcher
{
    /// <summary>比较同尺寸灰度补丁的有效像素，允许输入为带步长的 ROI。</summary>
    internal static unsafe StructuralGateResult ComputeMaskedPearson(Mat patchGray, Mat templateGray, Mat mask)
    {
        int count = 0;
        double sumT = 0, sumP = 0, sumTT = 0, sumPP = 0, sumTP = 0;
        for (int y = 0; y < mask.Rows; y++)
        {
            var patchRow = (byte*)patchGray.Ptr(y);
            var templateRow = (byte*)templateGray.Ptr(y);
            var maskRow = (byte*)mask.Ptr(y);
            for (int x = 0; x < mask.Cols; x++)
            {
                if (maskRow[x] == 0)
                {
                    continue;
                }

                int t = templateRow[x], p = patchRow[x];
                count++;
                sumT += t;
                sumP += p;
                sumTT += t * t;
                sumPP += p * p;
                sumTP += t * p;
            }
        }

        if (count == 0)
        {
            return default;
        }

        float coverage = GetMaskCoverage(mask, count);
        double varT = Math.Max(0, (sumTT - sumT * sumT / count) / count);
        double varP = Math.Max(0, (sumPP - sumP * sumP / count) / count);
        float correlation = varT > 0 && varP > 0
            ? (float)Math.Clamp((sumTP - sumT * sumP / count) / count / Math.Sqrt(varT * varP), -1, 1)
            : 0f;
        return new(coverage >= MiniMapMatchConfig.MinimumMaskCoverage && varT >= 9 && varP >= 9, correlation, coverage);
    }

    /// <summary>计算有效像素相对于内切圆面积的比例。</summary>
    internal static float GetMaskCoverage(Mat mask, int validCount)
    {
        float radius = Math.Min(mask.Rows, mask.Cols) / 2f;
        return validCount / (MathF.PI * radius * radius);
    }

    /// <summary>在隔离的灰度块上去除缓变亮度，返回由调用方释放的浮点高通图。</summary>
    internal static Mat ComputeHighPassFloat(Mat grayU8, int kernelSize)
    {
        using var source = new Mat();
        using var blur = new Mat();
        grayU8.ConvertTo(source, MatType.CV_32FC1);
        Cv2.GaussianBlur(source, blur, new Size(kernelSize, kernelSize), 0, 0, BorderTypes.Reflect101 | BorderTypes.Isolated);
        using var difference = source - blur;
        return difference.ToMat();
    }

    /// <summary>填平模板无效像素，再腐蚀匹配掩膜以避开图标和圆形边缘。</summary>
    internal static Mat PrepareTemplate(Mat gray, Mat mask, int kernelSize, Mat maskF)
    {
        using var outside = new Mat();
        using var filled = gray.Clone();
        Cv2.Compare(mask, Scalar.All(0), outside, CmpType.EQ);
        filled.SetTo(Cv2.Mean(gray, mask), outside);

        using var eroded = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(3, 3));
        Cv2.Erode(mask, eroded, kernel, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        Cv2.Compare(eroded, Scalar.All(0), eroded, CmpType.GT);
        eroded.ConvertTo(maskF, MatType.CV_32FC1, 1.0 / 255);
        return ComputeHighPassFloat(filled, kernelSize);
    }

    /// <summary>三次无掩膜互相关生成 ZNCC 分数，返回最佳位置、分数及同层峰差。</summary>
    internal static unsafe (Point2f Loc, float Score, float IntraMargin) MatchMaskedZncc(
        Mat srcHpF32, Mat tplHpF32, Mat maskF32, float minStd, int exclRadius)
    {
        double mSum = Cv2.Sum(maskF32).Val0;
        if (mSum < 16 || srcHpF32.Width < tplHpF32.Width || srcHpF32.Height < tplHpF32.Height)
        {
            return default;
        }

        using var tplZero = new Mat();
        Cv2.Multiply(tplHpF32, maskF32, tplZero);
        double meanT = Cv2.Sum(tplZero).Val0 / mSum;
        Cv2.Subtract(tplHpF32, Scalar.All(meanT), tplZero);
        Cv2.Multiply(tplZero, maskF32, tplZero);
        double tplVarSum = Cv2.Norm(tplZero, NormTypes.L2SQR);
        double varFloor = mSum * minStd * minStd;
        if (!double.IsFinite(tplVarSum) || tplVarSum <= 0 || tplVarSum < varFloor * 0.25)
        {
            return default;
        }

        using var scoreMap = new Mat();
        using var sumI = new Mat();
        using var sumI2 = new Mat();
        using var srcSquared = new Mat();
        Cv2.Multiply(srcHpF32, srcHpF32, srcSquared);
        Cv2.MatchTemplate(srcHpF32, tplZero, scoreMap, TemplateMatchModes.CCorr);
        Cv2.MatchTemplate(srcHpF32, maskF32, sumI, TemplateMatchModes.CCorr);
        Cv2.MatchTemplate(srcSquared, maskF32, sumI2, TemplateMatchModes.CCorr);

        // 低方差窗口直接归零，其他窗口的分母也至少使用标准差下限。
        for (int y = 0; y < scoreMap.Rows; y++)
        {
            var scoreRow = (float*)scoreMap.Ptr(y);
            var sumRow = (float*)sumI.Ptr(y);
            var squareRow = (float*)sumI2.Ptr(y);
            for (int x = 0; x < scoreMap.Cols; x++)
            {
                double sum = sumRow[x];
                double variance = Math.Max(0, squareRow[x] - sum * sum / mSum);
                double zncc = variance > 0 && variance >= varFloor * 0.25 && double.IsFinite(variance)
                    ? scoreRow[x] / Math.Sqrt(Math.Max(variance, varFloor) * tplVarSum)
                    : 0;
                scoreRow[x] = double.IsFinite(zncc) ? (float)Math.Clamp(zncc, -1, 1) : 0f;
            }
        }

        Cv2.MinMaxLoc(scoreMap, out _, out double maxVal, out _, out Point maxLoc);
        if (maxVal <= 0)
        {
            return default;
        }

        // 拟合读取原始邻域，随后再屏蔽主峰附近计算同层竞争峰。
        Point2f subPix = FitMaxSubPix(scoreMap, maxLoc);
        var exclusion = new Rect(maxLoc.X - exclRadius, maxLoc.Y - exclRadius, 2 * exclRadius + 1, 2 * exclRadius + 1)
            .Intersect(new Rect(0, 0, scoreMap.Width, scoreMap.Height));
        double secondPeak = 0;
        if (exclusion.Size != scoreMap.Size())
        {
            using var peak = new Mat(scoreMap, exclusion);
            peak.SetTo(Scalar.All(-1));
            Cv2.MinMaxLoc(scoreMap, out _, out secondPeak);
        }

        return (subPix, (float)maxVal, (float)(maxVal - secondPeak));
    }

    /// <summary>以 3×3 邻域拟合局部二次曲面，仅接受内部最大值。</summary>
    internal static Point2f FitMaxSubPix(Mat scoreMap, Point maxLoc)
    {
        int x = maxLoc.X, y = maxLoc.Y;
        if (x < 1 || x >= scoreMap.Width - 1 || y < 1 || y >= scoreMap.Height - 1)
        {
            return maxLoc;
        }

        var (a, b, c, d, e) = SubPixMatch.FitCoefficients(scoreMap, x, y);
        double determinant = 4 * a * b - c * c;
        if (a >= 0 || b >= 0 || !double.IsFinite(determinant) || determinant <= 0)
        {
            return maxLoc;
        }

        double offsetX = (c * e - 2 * b * d) / determinant;
        double offsetY = (c * d - 2 * a * e) / determinant;
        return offsetX is >= -1 and <= 1 && offsetY is >= -1 and <= 1
            ? new Point2f(x + (float)offsetX, y + (float)offsetY)
            : maxLoc;
    }
}
