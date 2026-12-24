using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.GameTask.AutoTrackPath;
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

    /// <summary>识别地图并定位视口，全部地图都匹配失败时返回 null。</summary>
    /// <param name="greyBigMap">大地图界面的灰度截图。</param>
    /// <param name="preferred">最先匹配的地图，通常是上一次的结果。</param>
    /// <param name="positioning">优先模式附加背景几何校验，默认沿用原有匹配。</param>
    public MaskMapViewport? Locate(Mat greyBigMap, MapTypes preferred, BigMapPositioning positioning = default)
    {
        using var resized = new Mat();
        Cv2.Resize(greyBigMap, resized, new Size(QueryWidth, QueryWidth * greyBigMap.Height / greyBigMap.Width),
            interpolation: InterpolationFlags.Area);
        using var query = _sift.ExtractQueryFeatures(resized);

        foreach (var mapType in Enum.GetValues<MapTypes>().OrderByDescending(type => type == preferred))
        {
            double? limit = positioning.Enabled ? positioning.ErrorLimit(mapType.ToString()) : null;
            if (Match(query, mapType, limit) is { } viewport)
            {
                return new MaskMapViewport(mapType, viewport);
            }
        }

        return null;
    }

    /// <summary>与一张地图匹配并校验，返回该地图底图坐标下的视口，失败返回 null。</summary>
    private WpfRect? Match(QueryFeatures query, MapTypes mapType, double? errorLimit)
    {
        var scene = GetScene(mapType);
        if (Feature2DExtensions.KnnMatchTransform(query, scene.Features, errorLimit) is not { } transform ||
            transform.InlierCount < MinInliers || !transform.IsUniformScale(ScaleTolerance))
        {
            return null;
        }

        // 特征坐标换算为底图坐标，再求视口的中心和大小
        var scale = transform.Scale * scene.FeatureScale;
        var width = query.ImageSize.Width * scale;
        var height = query.ImageSize.Height * scale;
        var centerX = transform.Center.X * scene.FeatureScale;
        var centerY = transform.Center.Y * scene.FeatureScale;

        return CheckViewport(scene.Map, centerX, centerY, width, height, errorLimit.HasValue ? query.ImageSize : null);
    }

    /// <summary>地标直接从世界坐标转换到所属底图，不经过提瓦特 256 级特征坐标。</summary>
    internal static MaskMapViewport? LocateLandmarks(Mat gray, BigMapPositioning positioning, double? zoom)
    {
        if (positioning.GetSceneGrid(gray, zoom ?? positioning.ReadZoom(gray)) is not { } match) return null;
        var map = (SceneBaseMap)MapManager.GetMap(match.Map, "SIFT");
        var image = map.ConvertGenshinMapCoordinatesToImageCoordinates(match.Grid.WorldRect(gray.Width, gray.Height));
        var rect = CheckViewport(map, image.X + image.Width / 2d, image.Y + image.Height / 2d,
            image.Width, image.Height, gray.Size());
        return rect is { } valid ? new MaskMapViewport(match.Map, valid) : null;
    }

    /// <summary>校验底图中心及视口宽度。仅优先模式传入截图尺寸，附加高度和等比校验。</summary>
    internal static WpfRect? CheckViewport(SceneBaseMap map, double centerX, double centerY, double width, double height, Size? querySize)
    {
        double worldWidth = width / map.MapImageScale;
        var isValid = worldWidth is >= MinViewportWidth and <= MaxViewportWidth &&
                      centerX >= 0 && centerX < map.MapSize.Width &&
                      centerY >= 0 && centerY < map.MapSize.Height;
        if (!isValid) return null;

        if (querySize is { } size)
        {
            // 原 256 级每像素对应 4 个游戏单位。换算后各地图共用同一高度范围和等比容差。
            double worldHeight = height / map.MapImageScale;
            if (worldHeight is < 160 or > 7200 ||
                Math.Abs(worldWidth * size.Height - worldHeight * size.Width) > 44d * (size.Width + size.Height)) return null;
        }
        return new WpfRect(centerX - width / 2, centerY - height / 2, width, height);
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
        scene = new SceneFeatures(map, new IndexedTrainFeatures(layer.TrainKeyPoints, layer.TrainDescriptors),
            isTeyvat ? BigMapTeyvat256Layer.BigMap256ScaleTo2048 : 1);
        _scenes[mapType] = scene;
        return scene;
    }

    /// <summary>一张地图用于大地图匹配的特征。</summary>
    /// <param name="Map">所属地图。</param>
    /// <param name="Features">底图特征及索引。</param>
    /// <param name="FeatureScale">特征坐标换算为底图坐标的倍数。</param>
    private sealed record SceneFeatures(SceneBaseMap Map, IndexedTrainFeatures Features, int FeatureScale);
}
