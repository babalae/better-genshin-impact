using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using Vanara.PInvoke;

namespace BetterGI.Plugin.GeminiTeleport;

internal readonly record struct DragRunwaySelection(
    bool Found,
    double StartX1080,
    double StartY1080,
    double ClampedDx1080,
    double ClampedDy1080,
    double RunwayScale,
    double MaxAvailableRunwayPx1080,
    int AvoidedIconCount);

/// <summary>
/// 拖动跑道规划与零耗时数学投影图标避让器（1080p 基准空间计算，避免截屏模板扫描）。
/// </summary>
internal static class DragRunwayPlanner
{
    private const double RunwayScreenMargin1080 = 22.0;
    private const double IconAvoidRadius1080 = 45.0;
    private const double FailedStartAvoidRadius1080 = 55.0;
    private const double OuterEdgeSafeMinInset1080 = 1.0;
    private const double OuterEdgeSafeMaxInset1080 = 4.0;
    private const double OuterEdgeAnchorInset1080 = 2.0;
    private const double InteriorStartMinX1080 = 195.0;
    private const double InteriorStartMaxX1080 = 1724.0;
    private const double InteriorStartMinY1080 = 181.0;
    private const double InteriorStartMaxY1080 = 901.0;

    private static readonly double[] GridXs = [80, 180, 320, 480, 640, 800, 960, 1120, 1280, 1440, 1600, 1740, 1840];
    private static readonly double[] GridYs = [70, 180, 300, 420, 540, 660, 780, 900, 1005];

    /// <summary>
    /// 纯数学投影：把当前视图内可见的传送点/神像/秘境坐标投影为 1080p 屏幕坐标，零截图开销。
    /// </summary>
    public static IReadOnlyList<Point2d> ProjectVisibleIconsTo1080P(
        IReadOnlyList<GiTpPosition>? points,
        Point2f centerGenshin,
        double zoomLevel,
        double mapScaleFactor,
        string? mapName = null)
    {
        double effectiveZoom = TeleportClickSafeZone.GetEffectiveZoom(mapName, zoomLevel);
        if (points is null || points.Count == 0 || effectiveZoom <= 0 || !double.IsFinite(effectiveZoom))
        {
            return [];
        }

        var list = new List<Point2d>(32);
        foreach (var pt in points)
        {
            double sx = 960.0 - mapScaleFactor * (pt.X - centerGenshin.X) / effectiveZoom;
            double sy = 540.0 - mapScaleFactor * (pt.Y - centerGenshin.Y) / effectiveZoom;
            if (sx >= -30 && sx <= TeleportClickSafeZone.ScreenWidth1080 + 30
                && sy >= -30 && sy <= TeleportClickSafeZone.ScreenHeight1080 + 30)
            {
                list.Add(new Point2d(sx, sy));
            }
        }

        return list;
    }

    /// <summary>
    /// 计算允许拖图光标移动的安全桌面物理边界（已预留安全边距）：
    /// 窗口模式下可扩展出游戏窗口外并自动避开 Windows 任务栏工作区，全屏/无边框模式下自然落回显示器内安全边界。
    /// </summary>
    public static RECT ComputeEffectiveDragBounds(
        RECT captureRect,
        RECT monitorRect,
        RECT monitorWorkRect,
        int marginPx = 20)
    {
        int margin = Math.Max(10, marginPx);
        int left = Math.Max(monitorRect.Left + margin, Math.Min(captureRect.Left + margin, monitorWorkRect.Left + margin));
        int top = Math.Max(monitorRect.Top + margin, Math.Min(captureRect.Top + margin, monitorWorkRect.Top + margin));
        int right = Math.Min(monitorRect.Right - margin, Math.Max(captureRect.Right - margin, monitorWorkRect.Right - margin));
        int bottom = Math.Min(monitorRect.Bottom - margin, Math.Max(captureRect.Bottom - margin, monitorWorkRect.Bottom - margin));

        if (right <= left + 100 || bottom <= top + 100)
        {
            return new RECT(
                monitorRect.Left + margin,
                monitorRect.Top + margin,
                monitorRect.Right - margin,
                monitorRect.Bottom - margin);
        }

        return new RECT(left, top, right, bottom);
    }

    /// <summary>
    /// 为本次期望位移选择最优安全拖动起点与截断后位移（起点严格在游戏窗口安全区，终点视开关可延展至显示器安全边界）。
    /// </summary>
    public static DragRunwaySelection SelectBestDragRunway(
        double intentDx1080,
        double intentDy1080,
        string? country,
        IReadOnlyList<Point2d>? iconCenters1080P = null,
        IReadOnlyList<Point2d>? failedStarts1080P = null,
        RECT? realCaptureRect = null,
        RECT? dragBoundsRect = null,
        double zoomOutMax1080PRatio = 1.0,
        double dpiAmplify = 1.0,
        bool allowRandomizeTopCandidates = true,
        bool allowDragOutsideWindow = true,
        DynamicBigMapOcclusions? dynamicOcclusions = null,
        bool useConservativeFallbackWhenNoOcclusions = false)
    {
        double dist = Math.Sqrt(intentDx1080 * intentDx1080 + intentDy1080 * intentDy1080);
        if (!double.IsFinite(dist) || dist < 1e-3)
        {
            return new DragRunwaySelection(false, 960, 540, 0, 0, 1.0, 0, iconCenters1080P?.Count ?? 0);
        }

        double ux = intentDx1080 / dist;
        double uy = intentDy1080 / dist;
        bool useConservativeInterior = useConservativeFallbackWhenNoOcclusions && dynamicOcclusions is null;

        // 外缘锚点在四角重合，候选池按坐标去重。
        var candidates = new HashSet<Point2d>(GridXs.Length * GridYs.Length + 50);
        foreach (double x in GridXs)
        {
            foreach (double y in GridYs)
            {
                candidates.Add(new Point2d(x, y));
            }
        }

        // 四边都提供内缩 2 px 的贴边候选，统一避让传送点图标和失败起点。
        const double edge = OuterEdgeAnchorInset1080;
        const double right = TeleportClickSafeZone.ScreenWidth1080 - edge;
        const double bottom = TeleportClickSafeZone.ScreenHeight1080 - edge;
        ReadOnlySpan<double> leftYs = [edge, 120, 220, 340, 460, 540, 640, 760, 880, 960, 1015, bottom];
        ReadOnlySpan<double> topXs = [edge, 150, 260, 420, 540, 680, 820, 960, 1120, 1300, 1500, 1680, 1840, right];
        ReadOnlySpan<double> rightYs = [edge, 120, 220, 340, 460, 540, 640, 760, 880, 960, 1015, bottom];
        ReadOnlySpan<double> bottomXs = [edge, 150, 260, 420, 620, 800, 960, 1120, 1300, 1500, 1680, 1840, right];
        foreach (double y in leftYs)
        {
            candidates.Add(new Point2d(edge, y));
        }

        foreach (double x in topXs)
        {
            candidates.Add(new Point2d(x, edge));
        }

        foreach (double y in rightYs)
        {
            candidates.Add(new Point2d(right, y));
        }

        foreach (double x in bottomXs)
        {
            candidates.Add(new Point2d(x, bottom));
        }

        var validStarts = new List<(Point2d Start, double MaxRunway, double Slack)>();

        foreach (var cand in candidates)
        {
            if (!IsSafeDragStart1080(cand.X, cand.Y, country, iconCenters1080P, failedStarts1080P,
                    dynamicOcclusions, useConservativeInterior))
            {
                continue;
            }

            double maxRunway = ComputeMaxRunway1080(
                cand.X,
                cand.Y,
                ux,
                uy,
                realCaptureRect,
                dragBoundsRect,
                zoomOutMax1080PRatio,
                dpiAmplify,
                allowDragOutsideWindow);

            if (maxRunway < 25)
            {
                continue;
            }

            validStarts.Add((cand, maxRunway, maxRunway - dist));
        }

        if (validStarts.Count == 0)
        {
            // 极端情况下只对常规起点放宽图标避让，外缘仍须避开图标。
            foreach (var cand in candidates)
            {
                if (IsInOuterEdgeSafeStrip1080(cand.X, cand.Y)
                    || !IsSafeDragStart1080(cand.X, cand.Y, country, null, failedStarts1080P,
                        dynamicOcclusions, useConservativeInterior))
                {
                    continue;
                }

                double maxRunway = ComputeMaxRunway1080(
                    cand.X,
                    cand.Y,
                    ux,
                    uy,
                    realCaptureRect,
                    dragBoundsRect,
                    zoomOutMax1080PRatio,
                    dpiAmplify,
                    allowDragOutsideWindow);
                if (maxRunway >= 25)
                {
                    validStarts.Add((cand, maxRunway, maxRunway - dist));
                }
            }
        }

        if (validStarts.Count == 0)
        {
            return new DragRunwaySelection(false, 960, 540, 0, 0, 0, 0, iconCenters1080P?.Count ?? 0);
        }

        validStarts.Sort((a, b) =>
        {
            bool aCompletes = a.Slack >= -1e-6;
            bool bCompletes = b.Slack >= -1e-6;
            if (aCompletes != bCompletes)
            {
                return aCompletes ? -1 : 1;
            }

            if (aCompletes)
            {
                // 同样能一步拖到位时，优先画布内安全起点，降低极边缘起拖无响应的风险。
                bool aEdge = IsInOuterEdgeSafeStrip1080(a.Start.X, a.Start.Y);
                bool bEdge = IsInOuterEdgeSafeStrip1080(b.Start.X, b.Start.Y);
                if (aEdge != bEdge)
                {
                    return aEdge ? 1 : -1;
                }
            }

            return b.MaxRunway.CompareTo(a.MaxRunway);
        });

        int pickPoolSize = allowRandomizeTopCandidates
            ? Math.Max(1, Math.Min(validStarts.Count, (int)Math.Ceiling(validStarts.Count * 0.15)))
            : 1;

        // 只在同样能一次拖完（或无法一次拖完时仅取 >=98% 最长跑道的头部候选）的池子里随机微选，避免无端折损跑道长度
        bool topCompletes = validStarts[0].Slack >= -1e-6;
        bool topIsInterior = !IsInOuterEdgeSafeStrip1080(validStarts[0].Start.X, validStarts[0].Start.Y);
        double minRunwayForPool = validStarts[0].MaxRunway * 0.98;
        int filteredPool = 1;
        for (int i = 1; i < pickPoolSize; i++)
        {
            if (topCompletes && (validStarts[i].Slack < 0
                || (topIsInterior && IsInOuterEdgeSafeStrip1080(validStarts[i].Start.X, validStarts[i].Start.Y))))
            {
                break;
            }

            if (!topCompletes && validStarts[i].MaxRunway < minRunwayForPool)
            {
                break;
            }

            filteredPool++;
        }

        var chosen = validStarts[allowRandomizeTopCandidates ? Random.Shared.Next(filteredPool) : 0];
        double t = Math.Clamp(chosen.MaxRunway / dist, 0.0, 1.0);
        return new DragRunwaySelection(
            true,
            chosen.Start.X,
            chosen.Start.Y,
            intentDx1080 * t,
            intentDy1080 * t,
            t,
            chosen.MaxRunway,
            iconCenters1080P?.Count ?? 0);
    }

    /// <summary>
    /// 基于仿射死区模型估算将 <paramref name="needDx1080"/>、<paramref name="needDy1080"/> 拖到位所需的分段数及单段平均像素长。
    /// </summary>
    public static (int Segments, double AvgSegmentPx) EstimateDragSegments(
        double needDx1080,
        double needDy1080,
        string? country,
        double dragSlope,
        double deadzonePx = 55.0,
        RECT? realCaptureRect = null,
        RECT? dragBoundsRect = null,
        bool allowDragOutsideWindow = true)
    {
        double dist = Math.Sqrt(needDx1080 * needDx1080 + needDy1080 * needDy1080);
        if (!double.IsFinite(dist) || dist <= 5.0)
        {
            return (0, 0);
        }

        double slope = Math.Clamp(dragSlope, 0.55, 1.15);
        double dz = Math.Clamp(deadzonePx, 0.0, 120.0);
        double physScale = (dist / slope + dz) / dist;
        var probe = SelectBestDragRunway(
            needDx1080 * physScale,
            needDy1080 * physScale,
            country,
            iconCenters1080P: null,
            failedStarts1080P: null,
            realCaptureRect: realCaptureRect,
            dragBoundsRect: dragBoundsRect,
            zoomOutMax1080PRatio: 1.0,
            dpiAmplify: 1.0,
            allowRandomizeTopCandidates: false,
            allowDragOutsideWindow: allowDragOutsideWindow);
        double maxRunway = probe.Found && probe.MaxAvailableRunwayPx1080 > 150
            ? probe.MaxAvailableRunwayPx1080
            : 850.0;

        double maxEffectiveWorldPxPerDrag = Math.Max(200.0, (maxRunway * 0.98 - dz) * slope);
        int segments = Math.Max(1, (int)Math.Ceiling(dist / maxEffectiveWorldPxPerDrag));
        double totalPhysicalPx = dist / slope + segments * dz;
        return (segments, totalPhysicalPx / segments);
    }

    private static bool IsInOuterEdgeSafeStrip1080(double x, double y)
    {
        if (x < OuterEdgeSafeMinInset1080 || x > TeleportClickSafeZone.ScreenWidth1080 - OuterEdgeSafeMinInset1080
            || y < OuterEdgeSafeMinInset1080 || y > TeleportClickSafeZone.ScreenHeight1080 - OuterEdgeSafeMinInset1080)
        {
            return false;
        }

        return x < OuterEdgeSafeMaxInset1080 || x > TeleportClickSafeZone.ScreenWidth1080 - OuterEdgeSafeMaxInset1080
            || y < OuterEdgeSafeMaxInset1080 || y > TeleportClickSafeZone.ScreenHeight1080 - OuterEdgeSafeMaxInset1080;
    }

    private static bool IsSafeDragStart1080(
        double x,
        double y,
        string? country,
        IReadOnlyList<Point2d>? iconCenters1080P,
        IReadOnlyList<Point2d>? failedStarts1080P,
        DynamicBigMapOcclusions? dynamicOcclusions,
        bool useConservativeInterior)
    {
        if (!IsInOuterEdgeSafeStrip1080(x, y))
        {
            if ((useConservativeInterior
                    && (x < InteriorStartMinX1080 || x > InteriorStartMaxX1080
                        || y < InteriorStartMinY1080 || y > InteriorStartMaxY1080))
                || !TeleportClickSafeZone.IsSafelyClickable(x, y, 1.0, 45.0, 22.0, country, dynamicOcclusions))
            {
                return false;
            }
        }

        if (BigMapDynamicOcclusionDetector.IsPointOccluded1080(x, y, dynamicOcclusions,
                BigMapDynamicOcclusionDetector.DragIndicatorRadius1080))
        {
            return false;
        }

        if (iconCenters1080P is not null)
        {
            double r2 = IconAvoidRadius1080 * IconAvoidRadius1080;
            foreach (var icon in iconCenters1080P)
            {
                double dx = x - icon.X;
                double dy = y - icon.Y;
                if (dx * dx + dy * dy <= r2)
                {
                    return false;
                }
            }
        }

        if (failedStarts1080P is not null)
        {
            double f2 = FailedStartAvoidRadius1080 * FailedStartAvoidRadius1080;
            foreach (var failed in failedStarts1080P)
            {
                double dx = x - failed.X;
                double dy = y - failed.Y;
                if (dx * dx + dy * dy <= f2)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static double ComputeMaxRunway1080(
        double startX1080,
        double startY1080,
        double ux,
        double uy,
        RECT? realCaptureRect,
        RECT? dragBoundsRect,
        double zoomOutMax1080PRatio,
        double dpiAmplify,
        bool allowDragOutsideWindow)
    {
        double maxDist = double.PositiveInfinity;
        bool hasValidBounds = dragBoundsRect is { } b && b.Right > b.Left && b.Bottom > b.Top;

        if (!(allowDragOutsideWindow && realCaptureRect is { Width: > 0, Height: > 0 } && hasValidBounds))
        {
            double minX = RunwayScreenMargin1080;
            double maxX = TeleportClickSafeZone.ScreenWidth1080 - RunwayScreenMargin1080;
            double minY = RunwayScreenMargin1080;
            double maxY = TeleportClickSafeZone.ScreenHeight1080 - RunwayScreenMargin1080;

            if (ux > 1e-6)
            {
                maxDist = Math.Min(maxDist, (maxX - startX1080) / ux);
            }
            else if (ux < -1e-6)
            {
                maxDist = Math.Min(maxDist, (minX - startX1080) / ux);
            }

            if (uy > 1e-6)
            {
                maxDist = Math.Min(maxDist, (maxY - startY1080) / uy);
            }
            else if (uy < -1e-6)
            {
                maxDist = Math.Min(maxDist, (minY - startY1080) / uy);
            }
        }

        if (realCaptureRect is { Width: > 0, Height: > 0 } cap && hasValidBounds && dragBoundsRect is { } bounds)
        {
            double capScaleX = Math.Max(1e-6, cap.Width / TeleportClickSafeZone.ScreenWidth1080);
            double capScaleY = Math.Max(1e-6, cap.Height / TeleportClickSafeZone.ScreenHeight1080);
            double physStartX = cap.X + startX1080 * capScaleX;
            double physStartY = cap.Y + startY1080 * capScaleY;
            double amp = Math.Max(1.0, dpiAmplify);

            if (ux > 1e-6)
            {
                double physDistX = (bounds.Right - physStartX) / (ux * capScaleX * amp);
                maxDist = Math.Min(maxDist, physDistX);
            }
            else if (ux < -1e-6)
            {
                double physDistX = (bounds.Left - physStartX) / (ux * capScaleX * amp);
                maxDist = Math.Min(maxDist, physDistX);
            }

            if (uy > 1e-6)
            {
                double physDistY = (bounds.Bottom - physStartY) / (uy * capScaleY * amp);
                maxDist = Math.Min(maxDist, physDistY);
            }
            else if (uy < -1e-6)
            {
                double physDistY = (bounds.Top - physStartY) / (uy * capScaleY * amp);
                maxDist = Math.Min(maxDist, physDistY);
            }
        }

        return double.IsFinite(maxDist) ? Math.Max(0, maxDist) : 0;
    }
}
