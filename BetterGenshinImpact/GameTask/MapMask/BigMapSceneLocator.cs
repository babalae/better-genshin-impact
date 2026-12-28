using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Layer;
using OpenCvSharp;
using WpfRect = System.Windows.Rect;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 识别大地图界面显示的是哪张地图，并定位视口。
/// 截图只提取一次特征，依次与各地图底图匹配，第一个通过校验的就是结果。只在大地图后台线程上使用，不支持并发
/// </summary>
internal sealed class BigMapSceneLocator
{
    /// <summary>截图缩小后的宽度，在特征数量和耗时之间取平衡。</summary>
    private const int QueryWidth = 480;

    /// <summary>最少内点数，与小地图全局定位一致。</summary>
    private const int MinInliers = 12;

    /// <summary>变换允许的旋转和横纵缩放偏差。认错地图时内点可能不少，但变换是退化的，主要靠这条排除。</summary>
    private const float ScaleTolerance = 0.1f;

    /// <summary>视口宽度下限，单位为游戏单位。</summary>
    private const float MinViewportWidth = 200;

    /// <summary>视口宽度上限，单位为游戏单位。</summary>
    private const float MaxViewportWidth = 12000;

    /// <summary>已加载的底图，首次匹配到某张地图时才加载。</summary>
    private readonly Dictionary<MapTypes, SceneFeatures> _scenes = [];

    /// <summary>特征提取器，与底图特征使用同一算法。</summary>
    private readonly Feature2D _sift = Feature2DFactory.Get(Feature2DType.SIFT);

    /// <summary>是否启用 SIFT 优化路径（H-IVF + 静态 UI 掩膜 + CLAHE 救援 + 3-DOF RANSAC）。</summary>
    private readonly bool _useSiftOpt = SiftOptimizationHelper.IsSiftOptimizationEnabled();

    /// <summary>识别地图并定位视口，全部地图都匹配失败时返回 null。</summary>
    /// <param name="greyBigMap">大地图界面的灰度截图。</param>
    /// <param name="preferred">最先匹配的地图，通常是上一次的结果。</param>
    public MaskMapViewport? Locate(Mat greyBigMap, MapTypes preferred)
    {
        using var resized = new Mat();
        Cv2.Resize(greyBigMap, resized, new Size(QueryWidth, QueryWidth * greyBigMap.Height / greyBigMap.Width),
            interpolation: InterpolationFlags.Area);
        var orderedMaps = Enum.GetValues<MapTypes>().OrderByDescending(type => type == preferred).ToArray();

        if (!_useSiftOpt)
        {
            using var query = _sift.ExtractQueryFeatures(resized);
            foreach (var mapType in orderedMaps)
            {
                if (Match(query, mapType) is { } viewport)
                {
                    return new MaskMapViewport(mapType, viewport);
                }
            }

            return null;
        }

        // 优化模式：静态 16:9 UI 掩膜 + H-IVF RootSIFT u7 + 3-DOF RANSAC，暗图或首轮失败时执行 CLAHE 救援
        var uiMask = SiftOptimizationHelper.GetOrCreateBigMapUiMask(resized.Size(), out bool disposeMask);
        try
        {
            bool isDark = Cv2.Mean(resized).Val0 < SiftOptimizationHelper.DarkBigMapMeanThreshold;
            if (!isDark)
            {
                var qPrimary = SiftOptimizationHelper.ExtractQueryU7(SiftOptimizationHelper.GetBigMapSift(), resized, uiMask);
                foreach (var mapType in orderedMaps)
                {
                    if (MatchOptimized(qPrimary, mapType) is { } viewport)
                    {
                        return new MaskMapViewport(mapType, viewport);
                    }
                }
            }

            using var claheMat = new Mat();
            SiftOptimizationHelper.ApplyClahe(resized, claheMat);
            var qClahe = SiftOptimizationHelper.ExtractQueryU7(SiftOptimizationHelper.GetBigMapClaheSift(), claheMat, uiMask);
            foreach (var mapType in orderedMaps)
            {
                if (MatchOptimized(qClahe, mapType) is { } viewport)
                {
                    return new MaskMapViewport(mapType, viewport);
                }
            }

            return null;
        }
        finally
        {
            if (disposeMask)
            {
                uiMask?.Dispose();
            }
        }
    }

    /// <summary>优化模式下与一张地图匹配并校验，返回该地图底图坐标下的视口，失败返回 null。</summary>
    private WpfRect? MatchOptimized(SiftOptimizationHelper.QueryU7Features query, MapTypes mapType)
    {
        var scene = GetScene(mapType);
        if (scene.HivfFeatures == null)
        {
            return null;
        }

        var fit = SiftOptimizationHelper.MatchFit(query, scene.HivfFeatures);
        return fit is { } validFit ? ValidateViewport(validFit.ToFeatureTransform(query.ImageSize), query.ImageSize, scene) : null;
    }

    /// <summary>与一张地图匹配并校验，返回该地图底图坐标下的视口，失败返回 null。</summary>
    private WpfRect? Match(QueryFeatures query, MapTypes mapType)
    {
        var scene = GetScene(mapType);
        if (scene.Features == null || Feature2DExtensions.KnnMatchTransform(query, scene.Features) is not { } transform)
        {
            return null;
        }

        return ValidateViewport(transform, query.ImageSize, scene);
    }

    /// <summary>校验变换内点数、等比缩放、视口跨度与中心坐标范围。</summary>
    private static WpfRect? ValidateViewport(FeatureTransform transform, Size querySize, SceneFeatures scene)
    {
        if (transform.InlierCount < MinInliers || !transform.IsUniformScale(ScaleTolerance))
        {
            return null;
        }

        // 特征坐标换算为底图坐标，再求视口的中心和大小
        var scale = transform.Scale * scene.FeatureScale;
        var width = querySize.Width * scale;
        var height = querySize.Height * scale;
        var centerX = transform.Center.X * scene.FeatureScale;
        var centerY = transform.Center.Y * scene.FeatureScale;

        var isValid = width / scene.Map.MapImageScale is >= MinViewportWidth and <= MaxViewportWidth &&
                      centerX >= 0 && centerX < scene.Map.MapSize.Width &&
                      centerY >= 0 && centerY < scene.Map.MapSize.Height;
        return isValid ? new WpfRect(centerX - width / 2, centerY - height / 2, width, height) : null;
    }

    /// <summary>取得底图特征，首次使用时加载并建立索引。</summary>
    private SceneFeatures GetScene(MapTypes mapType)
    {
        if (_scenes.TryGetValue(mapType, out var scene))
        {
            return scene;
        }

        // 只使用整图特征，与用户设置的小地图匹配方式无关
        var map = (SceneBaseMap)MapManager.GetMap(mapType, "SIFT");
        // 提瓦特底图太大，大地图使用专门的 256 级特征；其他地图直接使用底图特征
        var isTeyvat = mapType == MapTypes.Teyvat;
        var layer = isTeyvat ? BigMapTeyvat256Layer.GetInstance(map) : map.Layers[0];
        var featureScale = isTeyvat ? BigMapTeyvat256Layer.BigMap256ScaleTo2048 : 1;
        scene = _useSiftOpt
            ? new SceneFeatures(map, null, SiftOptimizationHelper.GetOrBuildCachedTrain(layer.TrainKeyPoints, layer.TrainDescriptors, isBigMap: true, allowGridThin: false), featureScale)
            : new SceneFeatures(map, new IndexedTrainFeatures(layer.TrainKeyPoints, layer.TrainDescriptors), null, featureScale);
        _scenes[mapType] = scene;
        return scene;
    }

    /// <summary>一张地图用于大地图匹配的特征。</summary>
    /// <param name="Map">所属地图。</param>
    /// <param name="Features">底图 FLANN 索引（未启用优化时使用）。</param>
    /// <param name="HivfFeatures">底图 H-IVF RootSIFT u7 索引（启用优化时使用）。</param>
    /// <param name="FeatureScale">特征坐标换算为底图坐标的倍数。</param>
    private sealed record SceneFeatures(
        SceneBaseMap Map,
        IndexedTrainFeatures? Features,
        SiftOptimizationHelper.CachedHivfEntry? HivfFeatures,
        int FeatureScale);
}
