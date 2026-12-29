using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Layer;
using BetterGenshinImpact.Helpers.Extensions;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCvSharp.Features2D;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 大地图局部区块 SIFT 定位器：
/// 1. 提瓦特 256 尺度热全图及局部区块中心匹配 <see cref="GetBigMapPositionInRange"/>；
/// 2. 提瓦特 256 尺度带先验围栏的矩形匹配 <see cref="GetBigMapRectInRange"/>；
/// 3. 非提瓦特独立地图特征子集中心/矩形匹配（含旧日之海 0.5x 快速降采样匹配，避开宿主未赋值的 <c>SceneBaseMap.MapImageBlockWidth</c>）。
/// </summary>
internal static class BigMapRegionMatcher
{
    internal const int MinReliableTeyvatViewportKeyPoints = 260;
    internal const int CriticalLowTeyvatViewportKeyPoints = 160;

    internal static Task TryWarmUpTeyvatFlannAsync(SceneBaseMap? teyvat) => TeyvatFlannIndexCache.WarmUpAsync(teyvat);

    public static bool TryCountTeyvatViewportKeyPoints(
        SceneBaseMap? teyvat, Point2f centerGenshin, double zoomLevel, double mapScaleFactor, out int keyPointCount)
    {
        keyPointCount = 0;
        if (teyvat is null || !float.IsFinite(centerGenshin.X) || !float.IsFinite(centerGenshin.Y)
            || !(zoomLevel >= 1.0 && zoomLevel <= 6.0) || !double.IsFinite(mapScaleFactor) || mapScaleFactor <= 0)
        {
            return false;
        }

        try
        {
            var blocks = BigMapTeyvat256Layer.GetInstance(teyvat).SplitBlocks;
            const int scaleTo2048 = BigMapTeyvat256Layer.BigMap256ScaleTo2048;
            var mapSize = new Size(teyvat.MapSize.Width / scaleTo2048, teyvat.MapSize.Height / scaleTo2048);
            var center = teyvat.ConvertGenshinMapCoordinatesToImageCoordinates(centerGenshin);
            double imageScale = GetMapImageBlockWidthScale(teyvat);
            if (blocks.Length == 0 || blocks[0].Length == 0 || imageScale <= 0
                || !float.IsFinite(center.X) || !float.IsFinite(center.Y))
            {
                return false;
            }

            // 提瓦特的有效缩放即滑块档位。先按 1080p 视口求浮点边界，再用整数外接框选区块。
            double worldPixelTo256 = TeyvatScreenPixelTo256(zoomLevel, imageScale, mapScaleFactor);
            double left = center.X / scaleTo2048 - 960.0 * worldPixelTo256;
            double right = center.X / scaleTo2048 + 960.0 * worldPixelTo256;
            double top = center.Y / scaleTo2048 - 540.0 * worldPixelTo256;
            double bottom = center.Y / scaleTo2048 + 540.0 * worldPixelTo256;
            int x0 = (int)Math.Clamp(Math.Floor(left), 0, mapSize.Width);
            int x1 = (int)Math.Clamp(Math.Ceiling(right), 0, mapSize.Width);
            int y0 = (int)Math.Clamp(Math.Floor(top), 0, mapSize.Height);
            int y1 = (int)Math.Clamp(Math.Ceiling(bottom), 0, mapSize.Height);
            var (rowStart, rowEnd, colStart, colEnd) = KeyPointFeatureBlockHelper.GetCellRange(
                mapSize, blocks.Length, blocks[0].Length, new Rect(x0, y0, x1 - x0, y1 - y0));

            int count = 0;
            for (int row = rowStart; row <= rowEnd; row++)
            {
                for (int col = colStart; col <= colEnd; col++)
                {
                    if (blocks[row][col] is not { } block)
                    {
                        continue;
                    }

                    foreach (var kp in block.KeyPointList)
                    {
                        if (kp.Pt.X >= left && kp.Pt.X <= right && kp.Pt.Y >= top && kp.Pt.Y <= bottom)
                        {
                            count++;
                        }
                    }
                }
            }

            keyPointCount = count;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            return false;
        }
    }

    /// <summary>
    /// 通过坐标变换差分精确推算“图像坐标系相对原神 1024 坐标系的缩放比例”（提瓦特 = 2.0，其余 1024 块独立图 = 1.0）。
    /// </summary>
    public static double GetMapImageBlockWidthScale(SceneBaseMap? scene)
    {
        if (scene is null)
        {
            return 0;
        }

        var p0 = scene.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f(0, 0));
        var p1 = scene.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f(100, 0));
        var scale = Math.Abs(p0.X - p1.X) / 100.0;
        return double.IsFinite(scale) && scale > 0 ? scale : 0;
    }

    /// <summary>
    /// 提瓦特全图 Lowe 比例检验中心定位（返回 256 尺度图像中心坐标，杜绝黑海/黑雾帧 1-NN 幻觉，失败返回 default）。
    /// </summary>
    public static (Point2f Center, Rect Rect) TryTeyvatFullKnnPosition(
        SceneBaseMap teyvat, Mat greyBigMapMat, out bool usedWarm, bool includeRect = false, SiftQueryCache? queryCache = null, bool tryWarm = true)
    {
        usedWarm = false;
        if (teyvat is null || greyBigMapMat is null || greyBigMapMat.Empty())
        {
            return default;
        }

        using var ownedQueryCache = queryCache is null ? new SiftQueryCache(greyBigMapMat) : null;
        var queries = queryCache ?? ownedQueryCache!;
        if (tryWarm && TryTeyvatWarmPosition(teyvat, queries, includeRect, out var warm) && !warm.Center.IsEmpty())
        {
            usedWarm = true;
            return warm;
        }

        var layer = BigMapTeyvat256Layer.GetInstance(teyvat);
        if (layer.TrainKeyPoints.Length < 7 || layer.TrainDescriptors.Empty())
        {
            return default;
        }

        return FinitePosition(queries.Get(4).MatchPosition(layer.TrainKeyPoints, layer.TrainDescriptors, includeRect));
    }

    internal static bool TryTeyvatWarmPosition(
        SceneBaseMap teyvat, SiftQueryCache queries, bool includeRect, out (Point2f Center, Rect Rect) position)
    {
        position = default;
        if (!TeyvatFlannIndexCache.IsReadyFor(teyvat) || !queries.Get(4).TryMatchWarmPosition(teyvat, includeRect, out position))
        {
            return false;
        }

        position = FinitePosition(position);
        const int units = BigMapTeyvat256Layer.BigMap256ScaleTo2048;
        if (position.Center.X < 0 || position.Center.Y < 0
            || position.Center.X >= teyvat.MapSize.Width / units || position.Center.Y >= teyvat.MapSize.Height / units)
        {
            position = default;
        }

        return true;
    }

    private static (Point2f Center, Rect Rect) FinitePosition((Point2f Center, Rect Rect) match)
        => float.IsFinite(match.Center.X) && float.IsFinite(match.Center.Y) && !match.Center.IsEmpty() ? match : default;

    /// <summary>
    /// 提瓦特局部区块中心定位（含是否命中 1-NN 兜底标记，供上层对单目 1-NN 施加更严格的漂移门控）。
    /// </summary>
    public static (Point2f Center, Rect Rect) GetBigMapPositionInRange(
        SceneBaseMap teyvat,
        Mat greyBigMapMat,
        Point2f genshinCenter,
        double genshinRadius,
        double currentZoom,
        bool allowOneNnFallback,
        out bool usedOneNn,
        bool includeRect = false,
        SiftQueryCache? queryCache = null)
    {
        usedOneNn = false;
        double fetchRadius = genshinRadius > 0 ? Math.Max(genshinRadius, GetLocalPositionFetchRadius(teyvat, currentZoom)) : 0;
        if (!TryBuildTeyvatMergedBlock(teyvat, greyBigMapMat, genshinCenter, fetchRadius, out var merged, out _))
        {
            return default;
        }

        using var mergedDescriptor = merged.Descriptor;
        if (mergedDescriptor is null || mergedDescriptor.Empty() || merged.KeyPointArray.Length < 7)
        {
            return default;
        }

        using var ownedQueryCache = queryCache is null ? new SiftQueryCache(greyBigMapMat) : null;
        var query = (queryCache ?? ownedQueryCache!).Get(4);
        var match = query.MatchPosition(merged.KeyPointArray, mergedDescriptor, includeRect);
        // 单邻居只能提供拖动中的中心估计，无法生成供点击校验的视口。
        if (!match.Center.IsEmpty() || !allowOneNnFallback || includeRect)
        {
            return match;
        }

        try
        {
            var oneNn = query.MatchPosition(merged.KeyPointArray, mergedDescriptor, includeRect: false, useOneNn: true).Center;
            if (float.IsFinite(oneNn.X) && float.IsFinite(oneNn.Y) && !oneNn.IsEmpty())
            {
                usedOneNn = true;
                return (oneNn, default);
            }

            return default;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            return default;
        }
    }

    private static double TeyvatScreenPixelTo256(double zoom, double imageScale, double mapScaleFactor)
        => zoom * imageScale / (BigMapTeyvat256Layer.BigMap256ScaleTo2048 * mapScaleFactor);

    internal static (Rect2d Viewport, UndergroundMapPositioning.Match Match, bool UsedWarm, string? WarmRejection) TryMatchTeyvatUndergroundRectInRange(
        SceneBaseMap teyvat, Mat bgrFrame, Point2f prior, double priorRadius, double currentZoom, double mapScaleFactor,
        bool isOpeningFrame, Mat grey)
    {
        if (currentZoom is not (>= 1 and <= 6) || !double.IsFinite(mapScaleFactor) || mapScaleFactor <= 0
            || !double.IsFinite(priorRadius) || priorRadius <= 0 || !float.IsFinite(prior.X) || !float.IsFinite(prior.Y))
        {
            return (default, UndergroundMapPositioning.Match.Rejected("missing_prior_or_zoom"), false, null);
        }

        var gate = UndergroundMapPositioning.EvaluateUndergroundPreGate(bgrFrame);
        if (gate is not null)
        {
            return (default, UndergroundMapPositioning.Match.Rejected(gate), false, null);
        }

        // 宿主通常已缩至 1080p 基准。保持超宽视口的原比例，缩小截图按真实素材比例换算。
        double frameScale = Math.Min(bgrFrame.Width / 1920d, bgrFrame.Height / 1080d);
        double queryResize = Math.Min(1, 0.25 / frameScale);
        double imageScale = GetMapImageBlockWidthScale(teyvat);
        double scale = TeyvatScreenPixelTo256(currentZoom, imageScale, mapScaleFactor) / (queryResize * frameScale);
        using var warmQuery = TeyvatFlannIndexCache.IsReadyFor(teyvat) ? SiftQuery.CreateBrightened(grey, queryResize) : null;
        string? warmRejection = null;
        if (warmQuery is not null && warmQuery.TryMatchWarmKnownScale(teyvat, scale, isOpeningFrame, out var warmMatch))
        {
            var (viewport, match) = ValidateViewport(warmMatch);
            if (match.Rejection is null or "no_descriptors")
            {
                return (viewport, match, true, match.Rejection);
            }

            warmRejection = match.Rejection;
        }

        // 地区先验是中心的容差。特征范围另外至少覆盖按当前缩放计算的视口。
        double fetchRadius = Math.Max(priorRadius, GetLocalPositionFetchRadius(teyvat, currentZoom));
        if (!TryBuildTeyvatMergedBlock(teyvat, grey, prior, fetchRadius, out var merged, out _, padding: 0))
        {
            return (default, UndergroundMapPositioning.Match.Rejected("local_features"), false, warmRejection);
        }

        using var descriptors = merged.Descriptor;
        if (descriptors is null || descriptors.Empty() || descriptors.Rows < 2)
        {
            return (default, UndergroundMapPositioning.Match.Rejected("local_features"), false, warmRejection);
        }

        using var localQuery = warmQuery is null ? SiftQuery.CreateBrightened(grey, queryResize) : null;
        var (localViewport, localMatch) = ValidateViewport(
            (warmQuery ?? localQuery!).MatchKnownScale(merged.KeyPointArray, descriptors, scale, isOpeningFrame));
        return (localViewport, localMatch, false, warmRejection);

        (Rect2d Viewport, UndergroundMapPositioning.Match Match) ValidateViewport(UndergroundMapPositioning.Match match)
        {
            if (match.Rejection is not null)
            {
                return (default, match);
            }

            const int units = BigMapTeyvat256Layer.BigMap256ScaleTo2048;
            var center = match.Center;
            var priorImage = teyvat.ConvertGenshinMapCoordinatesToImageCoordinates(prior);
            double priorDx = center.X - priorImage.X / units;
            double priorDy = center.Y - priorImage.Y / units;
            double priorLimit = priorRadius * imageScale / units;
            if (center.X < 0 || center.Y < 0 || center.X >= teyvat.MapSize.Width / units || center.Y >= teyvat.MapSize.Height / units)
            {
                return (default, match with { Center = default, Scale = 0, Rejection = "map_bounds" });
            }

            if (Math.Abs(priorDx) > priorLimit || Math.Abs(priorDy) > priorLimit)
            {
                return (default, match with { Center = default, Scale = 0, Rejection = "prior_bounds" });
            }

            // 点击发生在画布停稳后，首帧只沿用拟合中心。
            double rectScale = isOpeningFrame ? scale : match.Scale;
            double width = bgrFrame.Width * queryResize * rectScale;
            double height = bgrFrame.Height * queryResize * rectScale;
            return (new Rect2d(center.X - width / 2, center.Y - height / 2, width, height), match);
        }
    }

    /// <summary>
    /// 提瓦特局部区块矩形定位（返回 256 尺度视野矩形；若几何校验不过则返回 default 由上层降级全图）。
    /// </summary>
    public static Rect GetBigMapRectInRange(
        SceneBaseMap teyvat,
        Mat greyBigMapMat,
        Point2f genshinCenter,
        double genshinRadius,
        double currentZoom,
        out bool usedWarm,
        SiftQueryCache? queryCache = null,
        bool tryWarm = true)
    {
        usedWarm = false;
        if (teyvat is null || greyBigMapMat is null || greyBigMapMat.Empty())
        {
            return default;
        }

        double effectiveRadius = GetLocalRectRadius(teyvat, genshinRadius, currentZoom);
        using var ownedQueryCache = queryCache is null ? new SiftQueryCache(greyBigMapMat) : null;
        var queries = queryCache ?? ownedQueryCache!;
        if (tryWarm && TryTeyvatWarmPosition(teyvat, queries, includeRect: true, out var warm)
            && IsLocalRectValid(warm.Rect, teyvat, greyBigMapMat.Size(), genshinCenter, effectiveRadius, isTeyvat: true))
        {
            usedWarm = true;
            return warm.Rect;
        }

        if (!TryBuildTeyvatMergedBlock(teyvat, greyBigMapMat, genshinCenter, effectiveRadius, out var merged, out _))
        {
            return default;
        }

        using var mergedDescriptor = merged.Descriptor;
        if (mergedDescriptor is null || mergedDescriptor.Empty() || merged.KeyPointArray.Length < 7)
        {
            return default;
        }

        var rect256 = queries.Get(4).MatchRect(merged.KeyPointArray, mergedDescriptor);
        return IsLocalRectValid(rect256, teyvat, greyBigMapMat.Size(), genshinCenter, effectiveRadius, isTeyvat: true)
            ? rect256
            : default;
    }

    /// <summary>
    /// 非提瓦特独立地图局部中心定位（返回本图图像坐标；旧日之海仅走 0.5x 降采样快速通道，未命中直接交由其原生锚点构型处理）。
    /// </summary>
    public static (Point2f Center, Rect Rect) TryNonTeyvatLocalPosition(
        SceneBaseMap scene,
        Mat greyBigMapMat,
        Point2f priorGenshin,
        double radiusGenshin,
        double currentZoom,
        bool includeRect = false,
        SiftQueryCache? queryCache = null)
    {
        double effectiveRadius = radiusGenshin > 0 || scene is MoonCanonMap
            ? Math.Max(radiusGenshin, GetLocalPositionFetchRadius(scene, currentZoom))
            : 0;

        if (!TryBuildNonTeyvatSubFeatures(scene, priorGenshin, effectiveRadius, minKeyPoints: 7, out var subKps, out var subDesc))
        {
            return default;
        }

        using (subDesc)
        {
            return MatchPositionWithDownscaleFallback(
                subKps, subDesc, greyBigMapMat, includeRect,
                allowFullResFallback: scene is not SeaOfBygoneErasMap,
                queryCache);
        }
    }

    /// <summary>
    /// 非提瓦特独立地图全图 Lowe 比例检验中心定位（优先 0.5x 降采样提速，使用 KnnMatch 替代宿主 1-NN，防止暗边误匹配反转）。
    /// </summary>
    public static (Point2f Center, Rect Rect) TryNonTeyvatFullKnnPosition(
        SceneBaseMap scene, Mat greyBigMapMat, bool includeRect = false, SiftQueryCache? queryCache = null)
    {
        if (scene is null
            || greyBigMapMat is null
            || greyBigMapMat.Empty()
            || scene.Layers.Count == 0)
        {
            return default;
        }

        var layer = scene.Layers[0];
        if (layer.TrainKeyPoints.Length < 7 || layer.TrainDescriptors.Empty())
        {
            return default;
        }

        return MatchPositionWithDownscaleFallback(
            layer.TrainKeyPoints, layer.TrainDescriptors, greyBigMapMat, includeRect,
            allowFullResFallback: scene is not SeaOfBygoneErasMap,
            queryCache);
    }

    /// <summary>
    /// 非提瓦特独立地图全图 Lowe 比例检验矩形定位（优先 0.5x 降采样提速，带长宽比合理性校验）。
    /// </summary>
    public static Rect TryNonTeyvatFullKnnRect(SceneBaseMap scene, Mat greyBigMapMat, SiftQueryCache? queryCache = null)
    {
        if (scene is null
            || greyBigMapMat is null
            || greyBigMapMat.Empty()
            || scene.Layers.Count == 0)
        {
            return default;
        }

        var layer = scene.Layers[0];
        if (layer.TrainKeyPoints.Length < 10 || layer.TrainDescriptors.Empty())
        {
            return default;
        }

        return MatchRectWithDownscaleFallback(
            layer.TrainKeyPoints, layer.TrainDescriptors, greyBigMapMat,
            rect => IsRectSizeAndAspectValid(rect, minWidth: 40, minHeight: 25, greyBigMapMat.Width, greyBigMapMat.Height),
            allowFullResFallback: scene is not SeaOfBygoneErasMap,
            queryCache);
    }

    /// <summary>
    /// 非提瓦特独立地图局部矩形定位（返回本图图像视野矩形；旧日之海仅尝试 0.5x 快速 SIFT，未命中不走高耗时全分辨率）。
    /// </summary>
    public static Rect TryNonTeyvatLocalRect(
        SceneBaseMap scene,
        Mat greyBigMapMat,
        Point2f priorGenshin,
        double radiusGenshin,
        double currentZoom,
        SiftQueryCache? queryCache = null)
    {
        double effectiveRadius = GetLocalRectRadius(scene, radiusGenshin, currentZoom);

        if (!TryBuildNonTeyvatSubFeatures(scene, priorGenshin, effectiveRadius, minKeyPoints: 10, out var subKps, out var subDesc))
        {
            return default;
        }

        using (subDesc)
        {
            return MatchRectWithDownscaleFallback(
                subKps, subDesc, greyBigMapMat,
                rect => IsLocalRectValid(rect, scene, greyBigMapMat.Size(), priorGenshin, effectiveRadius, isTeyvat: false),
                allowFullResFallback: scene is not SeaOfBygoneErasMap,
                queryCache);
        }
    }

    internal static double GetLocalPositionFetchRadius(SceneBaseMap scene, double currentZoom)
    {
        double zoom = double.IsFinite(currentZoom) ? Math.Clamp(currentZoom, 1.5, 6.0) : 4.4;
        return scene is MoonCanonMap
            ? 480.0 * TeleportClickSafeZone.GetEffectiveZoom(MapTypes.MoonCanon.ToString(), zoom)
            : 450.0 * zoom;
    }

    internal static double GetLocalRectRadius(SceneBaseMap scene, double radiusGenshin, double currentZoom)
    {
        double zoom = double.IsFinite(currentZoom) ? Math.Clamp(currentZoom, 1.5, 6.0) : 4.4;
        double viewportRadius = scene is MoonCanonMap
            ? 500.0 * TeleportClickSafeZone.GetEffectiveZoom(MapTypes.MoonCanon.ToString(), zoom)
            : 480.0 * zoom;
        return Math.Max(radiusGenshin, viewportRadius);
    }

    private static (Point2f Center, Rect Rect) MatchPositionWithDownscaleFallback(
        KeyPoint[] kps, Mat desc, Mat greyBigMapMat, bool includeRect, bool allowFullResFallback, SiftQueryCache? queryCache)
    {
        using var ownedQueryCache = queryCache is null ? new SiftQueryCache(greyBigMapMat) : null;
        var queries = queryCache ?? ownedQueryCache!;
        if (greyBigMapMat.Width > 1000)
        {
            var match = queries.Get(2).MatchPosition(kps, desc, includeRect);
            if (!match.Center.IsEmpty())
            {
                return match;
            }
        }

        return allowFullResFallback ? queries.Get(1).MatchPosition(kps, desc, includeRect) : default;
    }

    internal static (Point2f Center, Rect Rect) GetViewportFromCorners(Point2f[] corners)
    {
        if (corners.Length != 4)
        {
            return default;
        }

        // 单应性保持直线相交。两条对角线的交点就是 KnnMatch 投影的原图中心。
        var p0 = corners[0];
        var p1 = corners[1];
        double ax = (double)corners[2].X - p0.X;
        double ay = (double)corners[2].Y - p0.Y;
        double bx = (double)corners[3].X - p1.X;
        double by = (double)corners[3].Y - p1.Y;
        double dx = (double)p1.X - p0.X;
        double dy = (double)p1.Y - p0.Y;
        double determinant = ax * by - ay * bx;
        double t = (dx * by - dy * bx) / determinant;
        double u = (dx * ay - dy * ax) / determinant;
        var center = new Point2f((float)(p0.X + t * ax), (float)(p0.Y + t * ay));
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y))
        {
            return default;
        }

        // 跨越投影奇点或跨黑沟外推产生明显梯形/旋转畸变时，不能把外接框当作可靠点击框。
        bool validQuad = t is > 0 and < 1 && u is > 0 and < 1 && IsAxisAlignedViewportQuad(corners);
        return validQuad ? (center, Cv2.BoundingRect(corners)) : default;
    }

    internal static bool IsAxisAlignedViewportQuad(Point2f[] corners)
    {
        if (corners.Length != 4)
        {
            return false;
        }

        // ProjectCorners 顺序：p0=左上, p1=左下, p2=右下, p3=右上
        var p0 = corners[0];
        var p1 = corners[1];
        var p2 = corners[2];
        var p3 = corners[3];
        double topW = p3.X - p0.X;
        double botW = p2.X - p1.X;
        double leftH = p1.Y - p0.Y;
        double rightH = p2.Y - p3.Y;
        if (topW <= 1 || botW <= 1 || leftH <= 1 || rightH <= 1)
        {
            return false;
        }

        double maxW = Math.Max(topW, botW);
        double maxH = Math.Max(leftH, rightH);
        return Math.Abs(topW - botW) <= maxW * 0.06
               && Math.Abs(leftH - rightH) <= maxH * 0.06
               && Math.Abs(p3.Y - p0.Y) <= maxW * 0.04
               && Math.Abs(p2.Y - p1.Y) <= maxW * 0.04
               && Math.Abs(p1.X - p0.X) <= maxH * 0.04
               && Math.Abs(p2.X - p3.X) <= maxH * 0.04;
    }

    private static Rect MatchRectWithDownscaleFallback(
        KeyPoint[] kps, Mat desc, Mat greyBigMapMat, Func<Rect, bool> validator,
        bool allowFullResFallback, SiftQueryCache? queryCache)
    {
        using var ownedQueryCache = queryCache is null ? new SiftQueryCache(greyBigMapMat) : null;
        var queries = queryCache ?? ownedQueryCache!;
        if (greyBigMapMat.Width > 1000)
        {
            var fastRect = queries.Get(2).MatchRect(kps, desc);
            if (validator(fastRect))
            {
                return fastRect;
            }
        }

        if (!allowFullResFallback)
        {
            return default;
        }

        var fullRect = queries.Get(1).MatchRect(kps, desc);
        return validator(fullRect) ? fullRect : default;
    }

    // A single frame can use different training radii for Rect and center matching.
    internal sealed class SiftQueryCache(Mat greyFrame) : IDisposable
    {
        private readonly Dictionary<int, SiftQuery> _queries = [];

        internal SiftQuery Get(int downscale)
        {
            if (!_queries.TryGetValue(downscale, out var query))
            {
                using var resized = downscale == 1 ? null : ResizeHelper.Resize(greyFrame, 1.0 / downscale);
                query = new SiftQuery(resized ?? greyFrame);
                _queries.Add(downscale, query);
            }

            return query;
        }

        public void Dispose()
        {
            foreach (var query in _queries.Values)
            {
                query.Dispose();
            }
        }
    }

    internal sealed class SiftQuery : IDisposable
    {
        private readonly Mat _descriptors = new();
        private readonly KeyPoint[] _keyPoints;
        private readonly Size _size;

        internal SiftQuery(Mat grey)
        {
            try
            {
                using var sift = SIFT.Create();
                sift.DetectAndCompute(grey, null!, out _keyPoints, _descriptors);
                _size = grey.Size();
            }
            catch
            {
                _descriptors.Dispose();
                throw;
            }
        }

        public void Dispose() => _descriptors.Dispose();

        // 先降到 SIFT 查询尺寸再提亮，保留原灰度帧。
        internal static SiftQuery CreateBrightened(Mat grey, double resize)
        {
            using var resized = new Mat();
            Cv2.Resize(grey, resized, default, resize, resize, InterpolationFlags.Linear);
            using var brightened = new Mat();
            Cv2.ConvertScaleAbs(resized, brightened, UndergroundMapPositioning.BrightenGain, 0);
            return new SiftQuery(brightened);
        }

        internal (Point2f Center, Rect Rect) MatchPosition(
            KeyPoint[] trainPoints, Mat trainDesc, bool includeRect, bool useOneNn = false)
        {
            using var homography = FindHomography(trainPoints, trainDesc, useOneNn);
            return PositionFromHomography(homography, includeRect);
        }

        internal bool TryMatchWarmPosition(SceneBaseMap teyvat, bool includeRect, out (Point2f Center, Rect Rect) position)
        {
            position = default;
            if (_descriptors.Empty())
            {
                return true;
            }

            if (!TeyvatFlannIndexCache.TryMatchKnn(teyvat, _descriptors, out var points, out var neighbors))
            {
                return false;
            }

            using var homography = FindHomography(points, LoweMatches(neighbors), minMatches: 7);
            position = PositionFromHomography(homography, includeRect);
            return true;
        }

        private (Point2f Center, Rect Rect) PositionFromHomography(Mat? homography, bool includeRect)
        {
            if (homography is null || homography.Empty())
            {
                return default;
            }

            return includeRect
                ? GetViewportFromCorners(ProjectCorners(homography))
                : (Cv2.PerspectiveTransform([new Point2f(_size.Width / 2f, _size.Height / 2f)], homography)[0], default);
        }

        internal Rect MatchRect(KeyPoint[] trainPoints, Mat trainDesc)
        {
            using var homography = FindHomography(trainPoints, trainDesc, useOneNn: false);
            return homography is not null && !homography.Empty()
                ? GetViewportFromCorners(ProjectCorners(homography)).Rect
                : default;
        }

        private Point2f[] ProjectCorners(Mat homography) => Cv2.PerspectiveTransform(
            [new Point2f(0, 0), new(0, _size.Height), new(_size.Width, _size.Height), new(_size.Width, 0)], homography);

        internal UndergroundMapPositioning.Match MatchKnownScale(KeyPoint[] trainPoints, Mat trainDesc, double scale, bool isOpeningFrame)
        {
            if (_descriptors.Empty())
            {
                return UndergroundMapPositioning.Match.Rejected("no_descriptors");
            }

            using var matcher = DescriptorMatcher.Create(DescriptorMatcherType.FlannBased.ToString());
            return UndergroundMapPositioning.SolveTranslation(
                LoweMatches(matcher.KnnMatch(_descriptors, trainDesc, k: 2)), _keyPoints, trainPoints, _size, scale, isOpeningFrame);
        }

        internal bool TryMatchWarmKnownScale(SceneBaseMap teyvat, double scale, bool isOpeningFrame, out UndergroundMapPositioning.Match match)
        {
            if (_descriptors.Empty())
            {
                match = UndergroundMapPositioning.Match.Rejected("no_descriptors");
                return true;
            }

            match = default;
            if (!TeyvatFlannIndexCache.TryMatchKnn(teyvat, _descriptors, out var points, out var neighbors))
            {
                return false;
            }

            match = UndergroundMapPositioning.SolveTranslation(LoweMatches(neighbors), _keyPoints, points, _size, scale, isOpeningFrame);
            return true;
        }

        private static DMatch[] LoweMatches(DMatch[][] neighbors)
            => neighbors.Where(pair => pair.Length == 2 && pair[0].Distance < 0.75 * pair[1].Distance)
                .Select(pair => pair[0]).ToArray();

        private Mat? FindHomography(KeyPoint[] trainPoints, Mat trainDesc, bool useOneNn)
        {
            if (_descriptors.Empty())
            {
                return null;
            }

            using var matcher = DescriptorMatcher.Create(DescriptorMatcherType.FlannBased.ToString());
            DMatch[] matches;
            if (useOneNn)
            {
                var nearest = matcher.Match(_descriptors, trainDesc);
                double minDistance = nearest.Select(m => (double)m.Distance).DefaultIfEmpty(1000).Min();
                double cutoff = Math.Max(Math.Min(minDistance, 1000) * 2, 0.02);
                matches = nearest.Where(m => m.Distance < cutoff).ToArray();
            }
            else
            {
                matches = LoweMatches(matcher.KnnMatch(_descriptors, trainDesc, k: 2));
            }

            return FindHomography(trainPoints, matches, useOneNn ? 4 : 7);
        }

        private Mat? FindHomography(KeyPoint[] trainPoints, DMatch[] matches, int minMatches)
        {
            if (matches.Length < minMatches)
            {
                return null;
            }

            var source = matches.Select(m => new Point2d(_keyPoints[m.QueryIdx].Pt.X, _keyPoints[m.QueryIdx].Pt.Y));
            var target = matches.Select(m => new Point2d(trainPoints[m.TrainIdx].Pt.X, trainPoints[m.TrainIdx].Pt.Y));
            return Cv2.FindHomography(source, target, HomographyMethods.Ransac, 3.0);
        }
    }

    private static bool TryBuildTeyvatMergedBlock(
        SceneBaseMap teyvat,
        Mat greyBigMapMat,
        Point2f genshinCenter,
        double genshinRadius,
        out BetterGenshinImpact.Core.Recognition.OpenCv.Model.KeyPointFeatureBlock merged,
        out double blockWidthScale,
        int padding = 1)
    {
        merged = default!;
        blockWidthScale = 0;

        if (teyvat is null
            || greyBigMapMat is null
            || greyBigMapMat.Empty()
            || genshinRadius <= 0
            || !float.IsFinite(genshinCenter.X)
            || !float.IsFinite(genshinCenter.Y))
        {
            return false;
        }

        var layer = BigMapTeyvat256Layer.GetInstance(teyvat);
        var splitBlocks = layer.SplitBlocks;
        if (splitBlocks is null || splitBlocks.Length == 0 || splitBlocks[0].Length == 0 || layer.TrainDescriptors.Empty())
        {
            return false;
        }

        int rows = splitBlocks.Length;
        int cols = splitBlocks[0].Length;

        const int scaleTo2048 = BigMapTeyvat256Layer.BigMap256ScaleTo2048;
        var mapSize256 = new Size(teyvat.MapSize.Width / scaleTo2048, teyvat.MapSize.Height / scaleTo2048);
        if (mapSize256.Width <= 0 || mapSize256.Height <= 0)
        {
            return false;
        }

        var centerImg2048 = teyvat.ConvertGenshinMapCoordinatesToImageCoordinates(genshinCenter);
        if (!float.IsFinite(centerImg2048.X) || !float.IsFinite(centerImg2048.Y))
        {
            return false;
        }

        double cx256 = centerImg2048.X / scaleTo2048;
        double cy256 = centerImg2048.Y / scaleTo2048;
        blockWidthScale = GetMapImageBlockWidthScale(teyvat);
        if (blockWidthScale <= 0)
        {
            return false;
        }

        double r256 = genshinRadius * blockWidthScale / scaleTo2048;
        if (cx256 + r256 < 0 || cy256 + r256 < 0 || cx256 - r256 >= mapSize256.Width || cy256 - r256 >= mapSize256.Height)
        {
            return false;
        }

        var priorRect = new Rect(
            (int)Math.Floor(cx256 - r256),
            (int)Math.Floor(cy256 - r256),
            Math.Max(1, (int)Math.Ceiling(r256 * 2)),
            Math.Max(1, (int)Math.Ceiling(r256 * 2)));

        var (rowStart, rowEnd, colStart, colEnd) = KeyPointFeatureBlockHelper.GetCellRange(mapSize256, rows, cols, priorRect);
        merged = KeyPointFeatureBlockHelper.MergeFeaturesInRange(
            splitBlocks,
            layer.TrainDescriptors,
            rowStart - padding,
            rowEnd + padding,
            colStart - padding,
            colEnd + padding);
        return true;
    }

    private static bool TryBuildNonTeyvatSubFeatures(
        SceneBaseMap scene,
        Point2f priorGenshin,
        double radiusGenshin,
        int minKeyPoints,
        out KeyPoint[] subKps,
        out Mat subDesc)
    {
        subKps = [];
        subDesc = null!;

        if (scene is null
            || scene.Layers.Count == 0
            || !float.IsFinite(priorGenshin.X)
            || !float.IsFinite(priorGenshin.Y)
            || radiusGenshin <= 0)
        {
            return false;
        }

        var layer = scene.Layers[0];
        if (layer.TrainKeyPoints.Length == 0 || layer.TrainDescriptors.Empty())
        {
            return false;
        }

        var centerImg = scene.ConvertGenshinMapCoordinatesToImageCoordinates(priorGenshin);
        if (!float.IsFinite(centerImg.X) || !float.IsFinite(centerImg.Y))
        {
            return false;
        }

        double blockWidthScale = GetMapImageBlockWidthScale(scene);
        if (blockWidthScale <= 0)
        {
            return false;
        }

        double rImg = radiusGenshin * blockWidthScale;
        if (centerImg.X + rImg < 0 || centerImg.Y + rImg < 0
            || centerImg.X - rImg > scene.MapSize.Width || centerImg.Y - rImg > scene.MapSize.Height)
        {
            return false;
        }

        var idx = new List<int>();
        for (int i = 0; i < layer.TrainKeyPoints.Length; i++)
        {
            var kp = layer.TrainKeyPoints[i].Pt;
            if (Math.Abs(kp.X - centerImg.X) <= rImg && Math.Abs(kp.Y - centerImg.Y) <= rImg)
            {
                idx.Add(i);
            }
        }

        if (idx.Count < minKeyPoints)
        {
            return false;
        }

        subKps = new KeyPoint[idx.Count];
        var descriptors = new Mat(idx.Count, layer.TrainDescriptors.Cols, MatType.CV_32FC1);
        try
        {
            for (int j = 0; j < idx.Count; j++)
            {
                subKps[j] = layer.TrainKeyPoints[idx[j]];
                using var source = layer.TrainDescriptors.Row(idx[j]);
                using var destination = descriptors.Row(j);
                source.CopyTo(destination);
            }
        }
        catch
        {
            descriptors.Dispose();
            throw;
        }

        subDesc = descriptors;
        return true;
    }

    internal static bool IsBigMapRectPlausible(
        Rect rect,
        bool isTeyvat,
        int captureWidth,
        int captureHeight,
        double zoomOutMax1080PRatio,
        double currentZoom,
        double mapScaleFactor,
        SceneBaseMap scene,
        Point2f? expectedCenterGenshin,
        double maxCenterDistGenshin)
    {
        if (!IsRectSizeAndAspectValid(
                rect,
                minWidth: isTeyvat ? 20 : 40,
                minHeight: isTeyvat ? 12 : 25,
                captureWidth,
                captureHeight,
                minAspectRatio: isTeyvat ? 0.80 : 0.65,
                maxAspectRatio: isTeyvat ? 1.25 : 1.45))
        {
            return false;
        }

        int scale = isTeyvat ? BigMapTeyvat256Layer.BigMap256ScaleTo2048 : 1;
        var scaledRect = new Rect(rect.X * scale, rect.Y * scale, rect.Width * scale, rect.Height * scale);
        if (scene.ConvertImageCoordinatesToGenshinMapCoordinates(scaledRect) is not { Width: > 0, Height: > 0 } converted)
        {
            return false;
        }

        if ((isTeyvat || scene is MoonCanonMap)
            && currentZoom is >= 1.0 and <= 6.0 && mapScaleFactor > 0 && zoomOutMax1080PRatio > 0)
        {
            double effectiveZoom = TeleportClickSafeZone.GetEffectiveZoom(
                isTeyvat ? MapTypes.Teyvat.ToString() : MapTypes.MoonCanon.ToString(), currentZoom);
            double expectedWorldWidth = captureWidth / zoomOutMax1080PRatio * effectiveZoom / mapScaleFactor;
            if (converted.Width < expectedWorldWidth * 0.65 || converted.Width > expectedWorldWidth * 1.50)
            {
                return false;
            }
        }

        if (expectedCenterGenshin is Point2f prior && maxCenterDistGenshin > 0)
        {
            var center = new Point2f(converted.X + converted.Width / 2f, converted.Y + converted.Height / 2f);
            double distance = Math.Sqrt(Math.Pow(center.X - prior.X, 2) + Math.Pow(center.Y - prior.Y, 2));
            return distance <= maxCenterDistGenshin;
        }

        return true;
    }

    private static bool IsRectSizeAndAspectValid(
        Rect rect,
        int minWidth,
        int minHeight,
        int captureWidth,
        int captureHeight,
        double minAspectRatio = 0.65,
        double maxAspectRatio = 1.45)
    {
        if (rect == default || rect.Width <= minWidth || rect.Height <= minHeight)
        {
            return false;
        }

        double targetAspect = captureWidth / (double)Math.Max(1, captureHeight);
        double foundAspect = rect.Width / (double)rect.Height;
        double aspectRatio = foundAspect / targetAspect;
        return double.IsFinite(aspectRatio) && aspectRatio >= minAspectRatio && aspectRatio <= maxAspectRatio;
    }

    internal static bool IsLocalRectValid(
        Rect rect,
        SceneBaseMap scene,
        Size captureSize,
        Point2f expectedCenterGenshin,
        double effectiveRadius,
        bool isTeyvat)
    {
        if (!IsRectSizeAndAspectValid(
                rect,
                minWidth: isTeyvat ? 20 : 40,
                minHeight: isTeyvat ? 12 : 25,
                captureSize.Width,
                captureSize.Height,
                minAspectRatio: isTeyvat ? 0.80 : 0.65,
                maxAspectRatio: isTeyvat ? 1.25 : 1.45))
        {
            return false;
        }

        int scaleTo2048 = isTeyvat ? BigMapTeyvat256Layer.BigMap256ScaleTo2048 : 1;
        var centerImg = new Point2f(
            (rect.X + rect.Width / 2f) * scaleTo2048,
            (rect.Y + rect.Height / 2f) * scaleTo2048);
        var foundGenshin = scene.ConvertImageCoordinatesToGenshinMapCoordinates(centerImg);
        if (foundGenshin is not Point2f fg)
        {
            return false;
        }

        double dist = Math.Sqrt(
            Math.Pow(fg.X - expectedCenterGenshin.X, 2) +
            Math.Pow(fg.Y - expectedCenterGenshin.Y, 2));
        return double.IsFinite(dist) && dist <= effectiveRadius * 1.25;
    }
}
