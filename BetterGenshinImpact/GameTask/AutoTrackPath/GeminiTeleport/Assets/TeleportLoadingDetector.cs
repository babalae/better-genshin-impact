using OpenCvSharp;
using System;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 传送过渡页（loading screen）与画面渐白/渐暗亮度检测器。
/// 基于中央 ROI 在 HSV 下的低饱和度方差、灰度极端亮/暗像素比例及均值亮度计算。
/// </summary>
internal static class TeleportLoadingDetector
{
    private const double SaturationStdThreshold = 25.0;
    private const double DarkOrLightRatioThreshold = 0.85;
    private const int DarkGrayUpperBound = 70;
    private const int LightGrayLowerBound = 220;

    private const int RoiX1080P = 480;
    private const int RoiY1080P = 80;
    private const int RoiW1080P = 960;
    private const int RoiH1080P = 540;

    public static double ComputeCenterLuminance(Mat bgr, double scale)
    {
        if (bgr == null || bgr.Empty())
        {
            return 0.0;
        }

        int x = Math.Clamp((int)(RoiX1080P * scale), 0, Math.Max(0, bgr.Width - 1));
        int y = Math.Clamp((int)(RoiY1080P * scale), 0, Math.Max(0, bgr.Height - 1));
        int w = Math.Min((int)(RoiW1080P * scale), bgr.Width - x);
        int h = Math.Min((int)(RoiH1080P * scale), bgr.Height - y);
        if (w <= 0 || h <= 0)
        {
            return 0.0;
        }

        using var roi = new Mat(bgr, new Rect(x, y, w, h));
        var mean = Cv2.Mean(roi);
        return roi.Channels() == 1
            ? mean.Val0
            : 0.114 * mean.Val0 + 0.587 * mean.Val1 + 0.299 * mean.Val2;
    }

    public static bool IsLoadingScreen(Mat bgr, double scale)
    {
        if (bgr == null || bgr.Empty())
        {
            return false;
        }

        int x = (int)(RoiX1080P * scale);
        int y = (int)(RoiY1080P * scale);
        int w = (int)(RoiW1080P * scale);
        int h = (int)(RoiH1080P * scale);
        return IsLoadingScreen(bgr, x, y, w, h);
    }

    public static bool IsLoadingScreen(Mat bgr, int roiX, int roiY, int roiW, int roiH)
    {
        if (bgr == null || bgr.Empty())
        {
            return false;
        }

        int x = Math.Max(0, roiX);
        int y = Math.Max(0, roiY);
        int w = Math.Min(roiW, bgr.Width - x);
        int h = Math.Min(roiH, bgr.Height - y);
        if (w <= 0 || h <= 0)
        {
            return false;
        }

        using var roi = new Mat(bgr, new Rect(x, y, w, h));

        Mat? hsv = null;
        Mat? gray = null;
        try
        {
            if (roi.Channels() == 1)
            {
                gray = roi.Clone();
            }
            else
            {
                hsv = new Mat();
                Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
                gray = new Mat();
                Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);
            }

            double saturationStd = 0.0;
            if (hsv != null)
            {
                Cv2.MeanStdDev(hsv, out _, out var stdDev);
                saturationStd = stdDev.Val1;
            }

            int total = gray.Rows * gray.Cols;
            if (total <= 0)
            {
                return false;
            }

            using var darkMask = new Mat();
            using var lightMask = new Mat();
            Cv2.Threshold(gray, darkMask, DarkGrayUpperBound, 255, ThresholdTypes.BinaryInv);
            Cv2.Threshold(gray, lightMask, LightGrayLowerBound, 255, ThresholdTypes.Binary);
            double darkRatio = (double)Cv2.CountNonZero(darkMask) / total;
            double lightRatio = (double)Cv2.CountNonZero(lightMask) / total;

            return saturationStd < SaturationStdThreshold
                   && (darkRatio > DarkOrLightRatioThreshold || lightRatio > DarkOrLightRatioThreshold);
        }
        finally
        {
            hsv?.Dispose();
            gray?.Dispose();
        }
    }
}
