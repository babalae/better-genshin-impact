using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using System;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 大地图传送点击安全区与拖图安全停靠偏移纯函数计算（1080p 基准坐标系）。
/// </summary>
public static class TeleportClickSafeZone
{
    public readonly struct DangerRect
    {
        public readonly double X0;
        public readonly double Y0;
        public readonly double W;
        public readonly double H;

        public DangerRect(double x0, double y0, double w, double h)
        {
            X0 = x0;
            Y0 = y0;
            W = w;
            H = h;
        }
    }

    public const double ScreenWidth1080 = 1920;
    public const double ScreenHeight1080 = 1080;
    public const double CalibratedMapScaleFactor = 2.3386d;
    public const double DefaultEarlyStopMargin = 40;
    public const double DirectClickScreenEdgeMargin = 25.0;
    public const double DirectClickUiDangerMargin = 8.0;
    public const double DragEarlyStopScreenEdgeMargin = 35.0;
    public const double DragEarlyStopUiDangerMargin = 18.0;

    /// <summary>六个通用静态界面 UI 危险矩形（1080p 基准）。</summary>
    public static readonly DangerRect[] DangerRects =
    {
        new DangerRect(8,    8,   392, 422),   // 左上：任务/派蒙栏
        new DangerRect(930,  8,   982, 92),    // 右上：树脂显示
        new DangerRect(8,    422, 65, 234),    // 左中：缩放滑块与加减按钮
        new DangerRect(1780, 350, 132, 374),   // 右中：图层按钮竖条
        new DangerRect(8,    975, 99, 97),     // 左下：设置与分层地图按钮
        new DangerRect(1457, 975, 455, 97),    // 右下：地区、探索度与切区按钮
    };

    /// <summary>至冬地图底部额外覆盖层危险矩形。</summary>
    public static readonly DangerRect[] DangerRectsSnezhnaya =
    {
        new DangerRect(799, 984, 329, 88),
    };

    public static bool IsInDangerZone(double clickX, double clickY, double ratio, string? country = null)
    {
        foreach (var r in DangerRects)
        {
            if (clickX >= r.X0 * ratio && clickX < (r.X0 + r.W) * ratio
                && clickY >= r.Y0 * ratio && clickY < (r.Y0 + r.H) * ratio)
            {
                return true;
            }
        }

        if (string.Equals(country, "至冬", StringComparison.Ordinal))
        {
            foreach (var r in DangerRectsSnezhnaya)
            {
                if (clickX >= r.X0 * ratio && clickX < (r.X0 + r.W) * ratio
                    && clickY >= r.Y0 * ratio && clickY < (r.Y0 + r.H) * ratio)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool IsWithinScreen(double clickX, double clickY, double ratio)
        => clickX >= 0 && clickX <= ScreenWidth1080 * ratio
           && clickY >= 0 && clickY <= ScreenHeight1080 * ratio;

    public static bool IsClickable(
        double clickX, double clickY, double ratio, string? country = null, DynamicBigMapOcclusions? dynamicOcclusions = null)
        => IsWithinScreen(clickX, clickY, ratio) && !IsInDangerZone(clickX, clickY, ratio, country)
            && !IsDynamicallyOccluded(clickX, clickY, ratio, dynamicOcclusions);

    public static bool IsInDangerZoneWithMargin(
        double clickX, double clickY, double ratio, double margin, string? country = null, DynamicBigMapOcclusions? dynamicOcclusions = null)
        => IsInDangerZoneWithMargins(clickX, clickY, ratio, margin, margin, country, dynamicOcclusions);

    public static bool IsInDangerZoneWithMargins(
        double clickX,
        double clickY,
        double ratio,
        double screenEdgeMargin,
        double uiDangerMargin,
        string? country = null,
        DynamicBigMapOcclusions? dynamicOcclusions = null)
    {
        if (clickX < screenEdgeMargin * ratio
            || clickY < screenEdgeMargin * ratio
            || clickX > (ScreenWidth1080 - screenEdgeMargin) * ratio
            || clickY > (ScreenHeight1080 - screenEdgeMargin) * ratio)
        {
            return true;
        }

        foreach (var r in DangerRects)
        {
            if (clickX >= (r.X0 - uiDangerMargin) * ratio && clickX < (r.X0 + r.W + uiDangerMargin) * ratio
                && clickY >= (r.Y0 - uiDangerMargin) * ratio && clickY < (r.Y0 + r.H + uiDangerMargin) * ratio)
            {
                return true;
            }
        }

        if (string.Equals(country, "至冬", StringComparison.Ordinal))
        {
            foreach (var r in DangerRectsSnezhnaya)
            {
                if (clickX >= (r.X0 - uiDangerMargin) * ratio && clickX < (r.X0 + r.W + uiDangerMargin) * ratio
                    && clickY >= (r.Y0 - uiDangerMargin) * ratio && clickY < (r.Y0 + r.H + uiDangerMargin) * ratio)
                {
                    return true;
                }
            }
        }

        return IsDynamicallyOccluded(clickX, clickY, ratio, dynamicOcclusions);
    }

    private static bool IsDynamicallyOccluded(
        double clickX, double clickY, double ratio, DynamicBigMapOcclusions? dynamicOcclusions)
        => dynamicOcclusions is not null && dynamicOcclusions != DynamicBigMapOcclusions.Empty
            && BigMapDynamicOcclusionDetector.IsPointOccluded1080(clickX / ratio, clickY / ratio, dynamicOcclusions);

    public static bool IsSafelyClickable(
        double clickX, double clickY, double ratio, double margin, string? country = null, DynamicBigMapOcclusions? dynamicOcclusions = null)
        => !IsInDangerZoneWithMargin(clickX, clickY, ratio, margin, country, dynamicOcclusions);

    public static bool IsSafelyClickable(
        double clickX,
        double clickY,
        double ratio,
        double screenEdgeMargin,
        double uiDangerMargin,
        string? country = null,
        DynamicBigMapOcclusions? dynamicOcclusions = null)
        => !IsInDangerZoneWithMargins(clickX, clickY, ratio, screenEdgeMargin, uiDangerMargin, country, dynamicOcclusions);

    /// <summary>将缩放滑块读数换算为各地图实测的等效缩放倍率。</summary>
    public static double GetEffectiveZoom(string? mapName, double zoomLevel)
    {
        if (!double.IsFinite(zoomLevel) || zoomLevel <= 0)
        {
            return zoomLevel;
        }

        if (string.IsNullOrEmpty(mapName)
            || string.Equals(mapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal))
        {
            return zoomLevel;
        }

        if (string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal))
        {
            return Math.Max(0.5, 1.6 * zoomLevel - 0.6);
        }

        return 0.6 * zoomLevel + 0.4;
    }

    /// <summary>
    /// 预测在当前中心与缩放下，给定世界坐标在 1080p 屏幕的落点。
    /// </summary>
    public static (double ClickX1080, double ClickY1080) PredictScreenPoint1080(
        double targetX,
        double targetY,
        double centerX,
        double centerY,
        double mapScaleFactor,
        double zoomLevel,
        string? mapName = null)
    {
        double effectiveZoom = GetEffectiveZoom(mapName, zoomLevel);
        double clickX = 960.0 - mapScaleFactor * (targetX - centerX) / effectiveZoom;
        double clickY = 540.0 - mapScaleFactor * (targetY - centerY) / effectiveZoom;
        return (clickX, clickY);
    }

    public static bool IsStandard16By9(int width, int height)
        => width > 0 && height > 0 && Math.Abs((double)width / height - 16.0 / 9.0) <= 0.02;

    public static bool TryComputeGeometricClick(
        double targetX,
        double targetY,
        double centerX,
        double centerY,
        double mapScaleFactor,
        double zoomLevel,
        string? mapName,
        int captureWidth,
        int captureHeight,
        double zoomOutMax1080PRatio,
        string? country,
        out double clickX,
        out double clickY,
        DynamicBigMapOcclusions? dynamicOcclusions = null)
    {
        clickX = clickY = 0;
        if (!IsStandard16By9(captureWidth, captureHeight)
            || !double.IsFinite(zoomLevel) || zoomLevel is < 1.0 or > 6.0
            || !double.IsFinite(targetX) || !double.IsFinite(targetY)
            || !double.IsFinite(centerX) || !double.IsFinite(centerY)
            || !double.IsFinite(mapScaleFactor) || mapScaleFactor <= 0
            || !double.IsFinite(zoomOutMax1080PRatio) || zoomOutMax1080PRatio <= 0)
        {
            return false;
        }

        var (x1080, y1080) = PredictScreenPoint1080(targetX, targetY, centerX, centerY, mapScaleFactor, zoomLevel, mapName);
        double projectedX = x1080 * (captureWidth / ScreenWidth1080);
        double projectedY = y1080 * (captureHeight / ScreenHeight1080);
        if (!double.IsFinite(projectedX) || !double.IsFinite(projectedY)
            || !IsSafelyClickable(projectedX, projectedY, zoomOutMax1080PRatio,
                DirectClickScreenEdgeMargin, DirectClickUiDangerMargin, country)
            || IsDynamicallyOccluded(x1080, y1080, 1.0, dynamicOcclusions))
        {
            return false;
        }

        clickX = projectedX;
        clickY = projectedY;
        return true;
    }

    public static bool ShouldEarlyStopClick(
        double x,
        double y,
        double centerX,
        double centerY,
        double mapScaleFactor,
        double currentZoomLevel,
        double margin,
        string? country = null,
        string? mapName = null)
    {
        if (currentZoomLevel <= 0 || !double.IsFinite(currentZoomLevel))
        {
            return false;
        }

        var (clickX, clickY) = PredictScreenPoint1080(x, y, centerX, centerY, mapScaleFactor, currentZoomLevel, mapName);
        return IsSafelyClickable(clickX, clickY, 1.0, margin, country);
    }

    /// <summary>
    /// 计算沿意图拖动向量 <paramref name="rawDxPx"/>、<paramref name="rawDyPx"/> 方向的最大安全停靠偏移（1080p 像素）：
    /// 让目标落入安全点击区边缘内侧（预留 <paramref name="safeMarginPx"/> 与缩放膨胀倍率 <paramref name="postZoomScale"/>），
    /// 不必每次把目标硬拖到屏幕正中心 (960, 540)，从而显著缩短所需拖动距离。
    /// </summary>
    public static double ComputeDragTargetOffset(
        double rawDxPx,
        double rawDyPx,
        double safeMarginPx = 90.0,
        string? country = null,
        double postZoomScale = 1.0,
        DynamicBigMapOcclusions? dynamicOcclusions = null)
    {
        double dist = Math.Sqrt(rawDxPx * rawDxPx + rawDyPx * rawDyPx);
        if (!double.IsFinite(dist) || dist <= 1e-6)
        {
            return 0;
        }

        double ux = rawDxPx / dist;
        double uy = rawDyPx / dist;
        double zoomScale = double.IsFinite(postZoomScale) && postZoomScale > 1.0 ? postZoomScale : 1.0;

        const double step = 20.0;
        double bestSafe = 0.0;
        double maxProbe = Math.Min(dist, 920.0);

        for (double d = step; d <= maxProbe; d += step)
        {
            // 检查目标点在 (d * zoomScale)（以及 +60px 欠拖容差）处是否均处于安全区
            double scaledD = d * zoomScale;
            double sx1 = 960.0 - ux * scaledD;
            double sy1 = 540.0 - uy * scaledD;
            double sx2 = 960.0 - ux * (scaledD + 60.0 * zoomScale);
            double sy2 = 540.0 - uy * (scaledD + 60.0 * zoomScale);

            if (!IsSafelyClickable(sx1, sy1, 1.0, safeMarginPx, country, dynamicOcclusions)
                || !IsSafelyClickable(sx2, sy2, 1.0, Math.Max(45.0, safeMarginPx - 35.0), country, dynamicOcclusions))
            {
                break;
            }

            bestSafe = d;
        }

        return bestSafe;
    }
}
