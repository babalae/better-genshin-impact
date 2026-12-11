using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Service;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

using static MiniMapPreprocessorUtils;

public class CameraOrientationCalculator : IDisposable
{
    private const float TplInnRad = 19.0f;
    private const float TplOutRad = 75.0f;
    private const int LegacyTplOutRad = 78;
    private const int LegacyTplInnRad = 19;
    private const int LegacyRLength = 60;
    private const int LegacyFLength = 256;
    private const int ThetaLength = 360;
    private const int Scale = 2;
    private const int ScaledLength = ThetaLength * Scale;
    private const int LegacyPeakWidth = ThetaLength / 4 * Scale + 1;
    private const float TangentStepPx = 1.5f;
    private const float ResidualSigma = 7.0f;
    private const float MinPurity = 0.25f;
    private const float MinValidWeight = 0.35f;
    private const float SingleSideWeight = 0.15f;
    private const float GenerativeConsistencyWeight = 0.25f;
    private const float GenInnerRadius = 65.0f;
    private const float ViolationAlphaScale = 0.90f;
    private const float ViolationPenaltyScale = 100.0f;
    private const int GrayBins = 32;
    private const int LutSize = 256;
    private const float LutScale = 4.0f; // 0.25 残差步长，覆盖 [0, 63.75]
    private static readonly float[] SmoothKernel = [0.15f, 0.20f, 0.30f, 0.20f, 0.15f];

    private readonly struct RingSample(
        byte y, byte x,
        byte ym, byte xm,
        byte yp, byte xp,
        ushort thetaBin,
        float ux, float uy,
        float oneMinusAlpha, float whiteAlpha,
        float weightNorm, float innerWeightNorm, float alpha1InvScale)
    {
        public readonly byte Y = y;
        public readonly byte X = x;
        public readonly byte Ym = ym;
        public readonly byte Xm = xm;
        public readonly byte Yp = yp;
        public readonly byte Xp = xp;
        public readonly ushort ThetaBin = thetaBin;
        public readonly float Ux = ux;
        public readonly float Uy = uy;
        public readonly float OneMinusAlpha = oneMinusAlpha;
        public readonly float WhiteAlpha = whiteAlpha;
        public readonly float WeightNorm = weightNorm;
        public readonly float InnerWeightNorm = innerWeightNorm;
        public readonly float Alpha1InvScale = alpha1InvScale;
    }

    private readonly RingSample[] _samples;
    private readonly float[] _expLut = new float[LutSize];

    // 原版直方图算法资源按需延迟初始化，仅在设置关闭新版算法时分配
    private readonly object _legacyInitLock = new();
    private volatile bool _legacyInitialized;
    private Mat? _rotationRemapDataX;
    private Mat? _rotationRemapDataY;
    private Mat? _alphaMask1Remap;
    private Mat? _alphaMask2Remap;

    public CameraOrientationCalculator()
    {
        const float center = Size / 2.0f;
        const float radToDeg = 180.0f / MathF.PI;

        float[] alphaParams1 = [18.632f, 20.157f, 24.093f, 34.617f, 38.566f, 41.94f, 47.654f, 51.087f, 58.561f, 63.925f, 67.759f, 71.77f, 75.214f];
        var rawList = new List<(byte y, byte x, byte ym, byte xm, byte yp, byte xp, ushort bin, float ux, float uy, float oma, float wa, float w, float wIn, float a1Inv)>(18000);
        var binWeightSum = new float[ThetaLength];
        var binInnerWeightSum = new float[ThetaLength];

        for (int y = 1; y < Size - 1; y++)
        {
            float dy = y - center;
            for (int x = 1; x < Size - 1; x++)
            {
                float dx = x - center;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                if (r < TplInnRad || r > TplOutRad)
                {
                    continue;
                }

                float angleDeg = MathF.Atan2(dy, dx) * radToDeg;
                if (angleDeg < 0.0f) angleDeg += 360.0f;
                int bin = (int)angleDeg;
                if (bin >= ThetaLength) bin -= ThetaLength;

                // 单位径向向量 (ux, uy) 与单位切向向量 (-uy, ux)
                float invR = 1.0f / r;
                float ux = dx * invR;
                float uy = dy * invR;
                float tx = -uy * TangentStepPx;
                float ty = ux * TangentStepPx;

                int xm = Math.Clamp((int)MathF.Round(x - tx), 0, Size - 1);
                int ym = Math.Clamp((int)MathF.Round(y - ty), 0, Size - 1);
                int xp = Math.Clamp((int)MathF.Round(x + tx), 0, Size - 1);
                int yp = Math.Clamp((int)MathF.Round(y + ty), 0, Size - 1);

                float oma = Math.Clamp((137.0f + 1.43f * r) / 255.0f, 0.0f, 1.0f);
                float alpha = 1.0f - oma;
                float wa = 255.0f * alpha;

                // 1/r 补偿笛卡尔网格外圈像素密度（2*pi*r）
                float w = MathF.Pow(alpha, 1.5f) * invR;
                float wIn = r <= GenInnerRadius ? invR : 0.0f;
                int a1Idx = Array.BinarySearch(alphaParams1, r);
                float a1Val = MathF.Min(229.0f + (a1Idx < 0 ? ~a1Idx : a1Idx), 255.0f);
                float a1Inv = 255.0f / a1Val;
                binWeightSum[bin] += w;
                binInnerWeightSum[bin] += wIn;

                rawList.Add(((byte)y, (byte)x, (byte)ym, (byte)xm, (byte)yp, (byte)xp, (ushort)bin, ux, uy, oma, wa, w, wIn, a1Inv));
            }
        }

        _samples = new RingSample[rawList.Count];
        for (int i = 0; i < rawList.Count; i++)
        {
            var s = rawList[i];
            float denom = MathF.Max(binWeightSum[s.bin], 1e-6f);
            float innerDenom = MathF.Max(binInnerWeightSum[s.bin], 1e-6f);
            _samples[i] = new RingSample(
                s.y, s.x, s.ym, s.xm, s.yp, s.xp,
                s.bin, s.ux, s.uy, s.oma, s.wa, s.w / denom, s.wIn / innerDenom, s.a1Inv);
        }

        float invTwoSigmaSq = 1.0f / (2.0f * ResidualSigma * ResidualSigma);
        for (int i = 0; i < LutSize; i++)
        {
            float e = i / LutScale;
            _expLut[i] = MathF.Exp(-e * e * invTwoSigmaSq);
        }
    }

    public (float, float) PredictRotation(Mat src, Mat mask)
    {
        bool useNew = ConfigService.Config?.PathingConditionConfig.UseNewCameraOrientation ?? false;
        return useNew ? PredictRotationCartesian(src, mask) : PredictRotationLegacy(src, mask);
    }

    private (float, float) PredictRotationCartesian(Mat src, Mat mask)
    {
        int channels = src.Channels();
        if (src.Empty() || src.Rows < Size || src.Cols < Size || src.Depth() != MatType.CV_8U || channels < 3)
        {
            return (0.0f, 0.0f);
        }

        bool hasMask = mask != null
                       && !mask.Empty()
                       && mask.Rows >= Size
                       && mask.Cols >= Size
                       && mask.Type() == MatType.CV_8UC1;

        Span<float> scoreL = stackalloc float[ThetaLength];
        Span<float> scoreR = stackalloc float[ThetaLength];
        Span<float> validWeights = stackalloc float[ThetaLength];
        Span<float> viol = stackalloc float[ThetaLength];
        Span<float> genRay = stackalloc float[ThetaLength];
        Span<float> histOut = stackalloc float[GrayBins];
        Span<float> histIn = stackalloc float[GrayBins];
        scoreL.Clear();
        scoreR.Clear();
        validWeights.Clear();
        viol.Clear();
        genRay.Clear();
        histOut.Clear();
        histIn.Clear();

        long srcStride = src.Step();
        long maskStride = hasMask ? mask!.Step() : 0;

        unsafe
        {
            byte* srcPtr = (byte*)src.Data;
            byte* maskPtr = hasMask ? (byte*)mask!.Data : null;

            fixed (RingSample* samplePtr = _samples)
            fixed (float* lutPtr = _expLut)
            {
                int count = _samples.Length;
                for (int i = 0; i < count; i++)
                {
                    RingSample s = samplePtr[i];
                    int bin = s.ThetaBin;
                    byte* centerPix = srcPtr + s.Y * srcStride + s.X * channels;

                    // 第一遍内圈统计：物理下界违背度 + 1D 32-bin 亮度逆 Alpha 联合直方图
                    if (s.InnerWeightNorm > 0.0f && (!hasMask || maskPtr[s.Y * maskStride + s.X] == 0))
                    {
                        float grayRaw = 0.114f * centerPix[0] + 0.587f * centerPix[1] + 0.299f * centerPix[2];
                        float vOut = Math.Clamp(grayRaw * s.Alpha1InvScale, 0.0f, 255.0f);
                        float vIn = ((grayRaw - s.WhiteAlpha) / MathF.Max(s.OneMinusAlpha, 0.1f)) * s.Alpha1InvScale;

                        float minC = Math.Min(centerPix[0], Math.Min(centerPix[1], centerPix[2]));
                        float minCOut = Math.Clamp(minC * s.Alpha1InvScale, 0.0f, 255.0f);
                        float minExpected = s.WhiteAlpha * ViolationAlphaScale;
                        if (minCOut < minExpected)
                        {
                            viol[bin] += ((minExpected - minCOut) * (1.0f / 255.0f)) * s.InnerWeightNorm;
                        }

                        int bOut = Math.Clamp((int)(vOut * (1.0f / 8.0f)), 0, GrayBins - 1);
                        histOut[bOut] += s.InnerWeightNorm;
                        if (vIn >= 0.0f)
                        {
                            int bIn = Math.Clamp((int)(vIn * (1.0f / 8.0f)), 0, GrayBins - 1);
                            histIn[bIn] += s.InnerWeightNorm;
                        }
                    }

                    if (hasMask && (maskPtr[s.Ym * maskStride + s.Xm] != 0 || maskPtr[s.Yp * maskStride + s.Xp] != 0))
                    {
                        continue;
                    }

                    float w = s.WeightNorm;
                    validWeights[bin] += w;

                    // 零 OpenCV 4 邻域内联中心差分（快速亮度 B + 2G + R）
                    byte* leftPix = centerPix - channels;
                    byte* rightPix = centerPix + channels;
                    byte* upPix = centerPix - srcStride;
                    byte* downPix = centerPix + srcStride;

                    float gx = (rightPix[0] + (rightPix[1] << 1) + rightPix[2])
                             - (leftPix[0]  + (leftPix[1]  << 1) + leftPix[2]);
                    float gy = (downPix[0]  + (downPix[1]  << 1) + downPix[2])
                             - (upPix[0]    + (upPix[1]    << 1) + upPix[2]);

                    // 切向纯度：gt^2 / (gt^2 + gr^2)，压制不指向圆心的弧线/斜边/圆形图标
                    float gt = -gx * s.Uy + gy * s.Ux;
                    float gr = gx * s.Ux + gy * s.Uy;
                    float gt2 = gt * gt;
                    float purity = gt2 / (gt2 + gr * gr + 1e-4f);
                    if (purity < MinPurity)
                    {
                        continue;
                    }

                    byte* pixMinus = srcPtr + s.Ym * srcStride + s.Xm * channels;
                    byte* pixPlus = srcPtr + s.Yp * srcStride + s.Xp * channels;

                    float bm = pixMinus[0];
                    float gm = pixMinus[1];
                    float rm = pixMinus[2];

                    float bp = pixPlus[0];
                    float gp = pixPlus[1];
                    float rp = pixPlus[2];

                    float e0 = (MathF.Abs(bp - bm)
                              + MathF.Abs(gp - gm)
                              + MathF.Abs(rp - rm)) * (LutScale / 3.0f);
                    int idx0 = (int)e0;
                    float p0 = idx0 < LutSize ? lutPtr[idx0] : 0.0f;

                    float oma = s.OneMinusAlpha;
                    float wa = s.WhiteAlpha;

                    // 按切向梯度符号分流：gt > 0 仅验进入扇形(L)，gt < 0 仅验离开扇形(R)
                    if (gt > 0.0f)
                    {
                        float eL = (MathF.Abs(bp - (oma * bm + wa))
                                  + MathF.Abs(gp - (oma * gm + wa))
                                  + MathF.Abs(rp - (oma * rm + wa))) * (LutScale / 3.0f);
                        int idxL = (int)eL;
                        float pL = idxL < LutSize ? lutPtr[idxL] : 0.0f;
                        if (pL > p0)
                        {
                            scoreL[bin] += (pL - p0) * purity * w;
                        }
                    }
                    else
                    {
                        float eR = (MathF.Abs(bm - (oma * bp + wa))
                                  + MathF.Abs(gm - (oma * gp + wa))
                                  + MathF.Abs(rm - (oma * rp + wa))) * (LutScale / 3.0f);
                        int idxR = (int)eR;
                        float pR = idxR < LutSize ? lutPtr[idxR] : 0.0f;
                        if (pR > p0)
                        {
                            scoreR[bin] += (pR - p0) * purity * w;
                        }
                    }
                }
            }
        }

        // 第二遍轻量内圈投票：利用 1D 32-bin 逆 Alpha 直方图计算每条射线的区域生成一致性
        unsafe
        {
            byte* srcPtr = (byte*)src.Data;
            byte* maskPtr = hasMask ? (byte*)mask!.Data : null;
            fixed (RingSample* samplePtr = _samples)
            {
                int count = _samples.Length;
                for (int i = 0; i < count; i++)
                {
                    RingSample s = samplePtr[i];
                    if (s.InnerWeightNorm <= 0.0f || (hasMask && maskPtr[s.Y * maskStride + s.X] != 0))
                    {
                        continue;
                    }

                    byte* centerPix = srcPtr + s.Y * srcStride + s.X * channels;
                    float grayRaw = 0.114f * centerPix[0] + 0.587f * centerPix[1] + 0.299f * centerPix[2];
                    float vOut = Math.Clamp(grayRaw * s.Alpha1InvScale, 0.0f, 255.0f);
                    float vIn = ((grayRaw - s.WhiteAlpha) / MathF.Max(s.OneMinusAlpha, 0.1f)) * s.Alpha1InvScale;

                    float vote;
                    if (vIn < 0.0f)
                    {
                        vote = -1.0f;
                    }
                    else if (vOut > 250.0f)
                    {
                        vote = 0.5f;
                    }
                    else
                    {
                        int bOut = Math.Clamp((int)(vOut * (1.0f / 8.0f)), 0, GrayBins - 1);
                        int bIn = Math.Clamp((int)(vIn * (1.0f / 8.0f)), 0, GrayBins - 1);
                        float pOut = histOut[bOut];
                        float pIn = histIn[bIn];
                        vote = (pIn - pOut) / (pIn + pOut + 1e-3f);
                    }

                    genRay[s.ThetaBin] += vote * s.InnerWeightNorm;
                }
            }
        }

        if (hasMask)
        {
            for (int t = 0; t < ThetaLength; t++)
            {
                float invDenom = 1.0f / MathF.Max(validWeights[t], MinValidWeight);
                scoreL[t] *= invDenom;
                scoreR[t] *= invDenom;
            }
        }

        // 90° 扇形内部物理下界违背度 + 1D 逆 Alpha 生成一致性滑动均值（前缀和 O(360)）
        Span<float> violPrefix = stackalloc float[ThetaLength * 2 + 1];
        Span<float> genPrefix = stackalloc float[ThetaLength * 2 + 1];
        violPrefix[0] = 0.0f;
        genPrefix[0] = 0.0f;
        for (int i = 0; i < ThetaLength * 2; i++)
        {
            int idx = i >= ThetaLength ? i - ThetaLength : i;
            violPrefix[i + 1] = violPrefix[i] + viol[idx];
            genPrefix[i + 1] = genPrefix[i] + genRay[idx];
        }

        Span<float> sectorGen = stackalloc float[ThetaLength];
        float gMin = float.PositiveInfinity;
        float gMax = float.NegativeInfinity;
        for (int t = 0; t < ThetaLength; t++)
        {
            int start = t - 44;
            if (start < 0) start += ThetaLength;
            float gVal = (genPrefix[start + 89] - genPrefix[start]) * (1.0f / 89.0f);
            sectorGen[t] = gVal;
            if (gVal < gMin) gMin = gVal;
            if (gVal > gMax) gMax = gVal;
        }
        float invGenSpan = 1.0f / MathF.Max(gMax - gMin, 0.15f);

        // 双线索联合打分 + 物理下界可行性惩罚
        Span<float> edge360 = stackalloc float[ThetaLength];
        for (int t = 0; t < ThetaLength; t++)
        {
            int idxL = t - 45;
            if (idxL < 0) idxL += ThetaLength;
            int idxR = t + 45;
            if (idxR >= ThetaLength) idxR -= ThetaLength;

            int start = t - 44;
            if (start < 0) start += ThetaLength;
            float sectorViol = (violPrefix[start + 89] - violPrefix[start]) * (1.0f / 89.0f);
            float genNorm = Math.Clamp((sectorGen[t] - gMin) * invGenSpan, 0.0f, 1.0f);
            float l = scoreL[idxL];
            float r = scoreR[idxR];
            edge360[t] = (MathF.Sqrt(l * r) + SingleSideWeight * (l + r) + GenerativeConsistencyWeight * genNorm)
                       * MathF.Exp(-ViolationPenaltyScale * sectorViol);
        }

        // 零分配 Catmull-Rom 2 倍循环上采样到 0.5° 网格（720 格）
        Span<float> edgeScaled = stackalloc float[ScaledLength];
        for (int i = 0; i < ThetaLength; i++)
        {
            int im1 = i == 0 ? ThetaLength - 1 : i - 1;
            int ip1 = i + 1 == ThetaLength ? 0 : i + 1;
            int ip2 = i + 2 >= ThetaLength ? i + 2 - ThetaLength : i + 2;

            edgeScaled[i * 2] = edge360[i];
            edgeScaled[i * 2 + 1] = (-edge360[im1] + 9.0f * edge360[i] + 9.0f * edge360[ip1] - edge360[ip2]) * 0.0625f;
        }

        // 循环 5 点平滑并寻找最大峰值
        Span<float> smoothed = stackalloc float[ScaledLength];
        int maxIdx = 0;
        float maxVal = float.NegativeInfinity;
        for (int i = 0; i < ScaledLength; i++)
        {
            float s = 0.0f;
            for (int k = -2; k <= 2; k++)
            {
                int j = i + k;
                if (j < 0) j += ScaledLength;
                else if (j >= ScaledLength) j -= ScaledLength;
                s += edgeScaled[j] * SmoothKernel[k + 2];
            }

            smoothed[i] = s;
            if (s > maxVal)
            {
                maxVal = s;
                maxIdx = i;
            }
        }

        // 3 点抛物线亚像素顶点插值
        int leftIdx = maxIdx == 0 ? ScaledLength - 1 : maxIdx - 1;
        int rightIdx = maxIdx + 1 == ScaledLength ? 0 : maxIdx + 1;
        float ym = smoothed[leftIdx];
        float y0 = maxVal;
        float yp = smoothed[rightIdx];
        float quadDenom = ym - 2.0f * y0 + yp;
        float delta = MathF.Abs(quadDenom) > 1e-6f
            ? Math.Clamp(0.5f * (ym - yp) / quadDenom, -0.5f, 0.5f)
            : 0.0f;

        float degree = (maxIdx + delta) / Scale;
        if (degree < 0.0f) degree += 360.0f;
        else if (degree >= 360.0f) degree -= 360.0f;

        float sumSmoothed = 0.0f;
        for (int i = 0; i < ScaledLength; i++)
        {
            sumSmoothed += smoothed[i];
        }
        float meanSmoothed = sumSmoothed / ScaledLength;
        float dominance = maxVal > 0.06f ? (maxVal / (maxVal + meanSmoothed * 2.0f + 1e-4f)) * 0.6f : 0.0f;
        float confidence = Math.Clamp(MathF.Max(maxVal, dominance), 0.0f, 1.0f);
        return (degree, confidence);
    }

    private void EnsureLegacyInitialized()
    {
        if (_legacyInitialized)
        {
            return;
        }

        lock (_legacyInitLock)
        {
            if (_legacyInitialized)
            {
                return;
            }

            float[] rArray = LinearSpaced(LegacyTplInnRad, LegacyTplOutRad, LegacyRLength);
            float[] thetaArray = LinearSpaced(0, 360, ThetaLength, false);
            float[] alphaParams1 = [18.632f, 20.157f, 24.093f, 34.617f, 38.566f, 41.94f, 47.654f, 51.087f, 58.561f, 63.925f, 67.759f, 71.77f, 75.214f];

            var remapX = new Mat();
            var remapY = new Mat();
            using (var r = Mat.FromPixelData(1, LegacyRLength, MatType.CV_32F, rArray))
            using (var theta = Mat.FromPixelData(ThetaLength, 1, MatType.CV_32F, thetaArray))
            using (var rMat = r.Repeat(ThetaLength, 1))
            using (var thetaMat = theta.Repeat(1, LegacyRLength))
            {
                Cv2.PolarToCart(rMat, thetaMat, remapX, remapY, true);
            }
            Cv2.Add(remapX, Size / 2, remapX);
            Cv2.Add(remapY, Size / 2, remapY);

            Mat alphaMask2Remap;
            using (var alphaMask2Row = Mat.FromPixelData(1, LegacyRLength, MatType.CV_32F, rArray.Select(v => (float)(137 + 1.43 * v)).ToArray()))
            {
                alphaMask2Remap = alphaMask2Row.Repeat(ThetaLength, 1);
            }

            Mat alphaMask1Remap;
            using (var alphaMask1Row = Mat.FromPixelData(1, LegacyRLength, MatType.CV_32F, rArray.Select(v =>
                   {
                       var index = Array.BinarySearch(alphaParams1, v);
                       return (float)(229 + (index < 0 ? ~index : index));
                   }).ToArray()))
            {
                alphaMask1Remap = alphaMask1Row.Repeat(ThetaLength, 1);
            }

            _rotationRemapDataX = remapX;
            _rotationRemapDataY = remapY;
            _alphaMask1Remap = alphaMask1Remap;
            _alphaMask2Remap = alphaMask2Remap;
            _legacyInitialized = true;
        }
    }

    private (float, float) PredictRotationLegacy(Mat src, Mat mask)
    {
        EnsureLegacyInitialized();

        using var remapSrc = new Mat();
        using var remapMask = new Mat();
        using var hImg = new Mat();
        using var faImg = new Mat();
        using var fbImg = new Mat();
        using var histA = new Mat();
        using var histB = new Mat();
        using var result = Mat.Zeros(1, ThetaLength, MatType.CV_32FC1).ToMat();
        using var resultShift = new Mat();
        Cv2.Remap(src, remapSrc, _rotationRemapDataX!, _rotationRemapDataY!, InterpolationFlags.Linear);
        Cv2.Remap(mask, remapMask, _rotationRemapDataX!, _rotationRemapDataY!, InterpolationFlags.Nearest);
        BgrToHue(remapSrc, hImg, faImg);
        using var temp = faImg.Clone();
        ApplyMask(faImg, _alphaMask1Remap!, new Scalar(0.0f));
        temp.CopyTo(faImg, remapMask);
        ApplyMask(temp, _alphaMask2Remap!, new Scalar(255.0f));
        temp.CopyTo(fbImg);
        ApplyMask(fbImg, _alphaMask1Remap!, new Scalar(0.0f));
        temp.CopyTo(fbImg, remapMask);
        int[] channels = [0, 1];
        int[] histSize = [LegacyFLength, LegacyFLength];
        Rangef[] ranges = [new(0, 256), new(0, 256)];
        Cv2.CalcHist([hImg, faImg], channels, null, histA, 2, histSize, ranges);
        Cv2.CalcHist([hImg, fbImg], channels, null, histB, 2, histSize, ranges);
        unsafe
        {
            var hImgPtr = (float*)hImg.Data;
            var faImgPtr = (float*)faImg.Data;
            var fbImgPtr = (float*)fbImg.Data;
            var histAPtr = (float*)histA.Data;
            var histBPtr = (float*)histB.Data;
            var resultPtr = (float*)result.Data;
            var totalElements = ThetaLength * LegacyRLength;
            for (var i = 0; i < totalElements; i++)
            {
                float h = hImgPtr[i];
                float fa = faImgPtr[i];
                float fb = fbImgPtr[i];
                if (h is < 0 or >= 256 || fa < 0 || fb >= 256) continue;
                if (fa >= 256)
                {
                    resultPtr[i / LegacyRLength] += 255.0f;
                }
                else if (fb < 0)
                {
                    resultPtr[i / LegacyRLength] += -255.0f;
                }
                else
                {
                    float ha = histAPtr[(int)(h / 256 * LegacyFLength) * LegacyFLength + (int)(fa / 256 * LegacyFLength)];
                    float hb = histBPtr[(int)(h / 256 * LegacyFLength) * LegacyFLength + (int)(fb / 256 * LegacyFLength)];
                    resultPtr[i / LegacyRLength] += (ha > hb) ? 0.0f :
                        (Math.Abs(ha - hb) < 0.0001) ? 100.0f :
                        255.0f;
                }
            }
        }
        Cv2.Resize(result, result, new Size(result.Width * Scale, 1), 0, 0, InterpolationFlags.Cubic);
        RightShiftCv(result, resultShift, LegacyPeakWidth);
        using var peakRegion = resultShift[0, 1, 0, LegacyPeakWidth];
        var peakRegionSum = Cv2.Sum(peakRegion).Val0;
        Cv2.Subtract(result, resultShift, resultShift);
        Cv2.Integral(resultShift, result);
        Cv2.MinMaxLoc(result, out _, out var maxVal, out _, out var maxLoc);
        var degree = (float)(maxLoc.X - 1) / ThetaLength * 360 / Scale - 45;
        if (degree < 0)
        {
            degree += 360;
        }
        var rotationConfidence = (float)(maxVal + peakRegionSum) / (LegacyPeakWidth * LegacyRLength * 255);
        return (degree, rotationConfidence);
    }

    public void Dispose()
    {
        lock (_legacyInitLock)
        {
            _rotationRemapDataX?.Dispose();
            _rotationRemapDataX = null;
            _rotationRemapDataY?.Dispose();
            _rotationRemapDataY = null;
            _alphaMask1Remap?.Dispose();
            _alphaMask1Remap = null;
            _alphaMask2Remap?.Dispose();
            _alphaMask2Remap = null;
            _legacyInitialized = false;
        }
    }
}
