using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

/// <summary>
/// 小地图 SIFT 定位：决定底图和分层的搜索顺序，并校验匹配结果。
/// 由地图实例共享，多个调用方会同时使用，不保存任何一方的定位状态
/// </summary>
internal sealed class MiniMapSiftLocator(SceneBaseMap map)
{
    /// <summary>没有上一个点位时依次匹配的分区数。</summary>
    private const int CandidateCount = 5;

    /// <summary>没有上一个点位时的最少内点数。实测错误候选最多 8 个内点。</summary>
    private const int MinGlobalInliers = 12;

    /// <summary>有上一个点位时的最少内点数。搜索范围小，误匹配少，放宽以保留低纹理区域的定位。</summary>
    private const int MinNearbyInliers = 8;

    /// <summary>变换允许的旋转和横纵缩放偏差。</summary>
    private const float ScaleTolerance = 0.1f;

    /// <summary>层比例下限，普通地图为 1，留 10% 余量。</summary>
    private const float MinLayerScale = 0.9f;

    /// <summary>
    /// 层比例上限，城区和分层最大为 3，留 20% 余量。
    /// 视频作者放大小地图时常裁掉一圈边缘，画面比游戏中再大 5%～14%，城区会达到 3.4 左右
    /// </summary>
    private const float MaxLayerScale = 3.6f;

    /// <summary>点位距分层高亮范围多远以内时匹配该层，单位为游戏单位。</summary>
    private const int GroupLayerNearbyDistance = 100;

    /// <summary>分类器的地表格号是否与当前地图一致，不一致时只提示一次。</summary>
    private readonly Lazy<bool> _canClassify = new(() => CheckClassifier(map));

    /// <summary>是否启用 SIFT 优化路径（H-IVF RootSIFT u7 + 方向角预过滤 + 156×156 查询 + 3-DOF RANSAC）。</summary>
    private readonly bool _useSiftOpt = SiftOptimizationHelper.IsSiftOptimizationEnabled();

    /// <summary>
    /// 在上一个点位附近匹配，失败返回 null。
    /// 顺序为：上次命中的层、同组其他楼层、整图层邻近块、点位附近的其他分组分层
    /// </summary>
    /// <param name="miniMap">小地图外接正方形。</param>
    /// <param name="previous">上一次成功的结果。</param>
    public MiniMapMatchResult? LocateNearby(Mat miniMap, MiniMapMatchResult previous)
    {
        using var query = ExtractQuery(miniMap, out var queryU7);
        var sameGroup = map.GroupLayers
            .Where(layer => previous.IsGroupLayer && layer.LayerGroupId == previous.LayerGroupId)
            .ToList();
        var distance = GroupLayerNearbyDistance * map.MapImageScale;

        return MatchGroupLayers(query, queryU7, sameGroup.Where(layer => layer.LayerId == previous.LayerId), MinNearbyInliers)
               ?? MatchGroupLayers(query, queryU7, sameGroup.Where(layer => layer.LayerId != previous.LayerId), MinNearbyInliers)
               ?? MatchNearbyBlocks(query, queryU7, previous.ImagePosition)
               ?? MatchGroupLayers(query, queryU7, map.GroupLayers
                   .Except(sameGroup)
                   .Where(layer => Contains(layer.HighlightRect, previous.ImagePosition, distance)), MinNearbyInliers);
    }

    /// <summary>没有上一个点位时定位，失败返回 null。先按分类结果逐个分区匹配，再按需全图匹配。</summary>
    /// <param name="miniMap">小地图外接正方形。</param>
    /// <param name="allowFullSearch">
    /// 分类的分区全部失败后是否全图匹配，提瓦特需要数秒。分类不可用时忽略此参数，始终全图匹配
    /// </param>
    public MiniMapMatchResult? LocateGlobal(Mat miniMap, bool allowFullSearch)
    {
        using var query = ExtractQuery(miniMap, out var queryU7);
        var matchedLayers = new HashSet<BaseMapLayer>();

        if (miniMap.Type() == MatType.CV_8UC3 && _canClassify.Value)
        {
            foreach (var region in MiniMapRegionClassifier.Shared!.Classify(miniMap, map.Type, CandidateCount))
            {
                var groupLayers = map.GroupLayers.Where(layer => region.GroupLayers.Contains((layer.LayerGroupId, layer.Floor))).ToList();
                var result = MatchRegion(query, queryU7, region, groupLayers);
                Debug.WriteLine($"小地图分区 {region.ClassKey} 匹配{(result == null ? "失败" : "成功")}");
                if (result != null)
                {
                    return result;
                }

                matchedLayers.UnionWith(groupLayers);
            }

            if (!allowFullSearch)
            {
                return null;
            }
        }

        // 全图匹配：先整图层，再匹配还没试过的分组分层
        return MatchBase(query, queryU7, DescriptorMatcherType.FlannBased, MinGlobalInliers)
               ?? MatchGroupLayers(query, queryU7, map.GroupLayers.Where(layer => !matchedLayers.Contains(layer)), MinGlobalInliers);
    }

    /// <summary>匹配分类结果中的一个分区。</summary>
    /// <param name="query">小地图特征。</param>
    /// <param name="queryU7">优化模式下的 RootSIFT u7 特征。</param>
    /// <param name="region">分区。</param>
    /// <param name="groupLayers">分区包含的分组分层。</param>
    private MiniMapMatchResult? MatchRegion(QueryFeatures? query, SiftOptimizationHelper.QueryU7Features? queryU7,
        MiniMapRegion region, IReadOnlyList<BaseMapLayer> groupLayers)
    {
        if (region.GroupLayers.Count > 0)
        {
            return MatchGroupLayers(query, queryU7, groupLayers, MinGlobalInliers);
        }

        return region.SurfaceCells.Count > 0
            ? MatchSurfaceCells(query, queryU7, region.SurfaceCells)
            : MatchBase(query, queryU7, DescriptorMatcherType.BruteForce, MinGlobalInliers);
    }

    /// <summary>
    /// 逐层匹配分组分层，各层的匹配点不混用，返回内点最多的层。
    /// 同组楼层共用背景，先命中的不一定正确，因此不提前返回
    /// </summary>
    private MiniMapMatchResult? MatchGroupLayers(QueryFeatures? query, SiftOptimizationHelper.QueryU7Features? queryU7,
        IEnumerable<BaseMapLayer> layers, int minInliers)
    {
        MiniMapMatchResult? best = null;
        var bestInliers = 0;
        var querySize = queryU7?.ImageSize ?? query!.ImageSize;
        foreach (var layer in layers.Where(layer => layer.EnsureFeatureLoaded()))
        {
            var transform = Match(query, queryU7, layer.TrainKeyPoints, layer.TrainDescriptors, DescriptorMatcherType.BruteForce, allowGridThin: false);
            if (transform?.InlierCount > bestInliers &&
                Validate(querySize, transform, minInliers, position => Contains(layer.CropRect, position), layer) is { } result)
            {
                best = result;
                bestInliers = transform.Value.InlierCount;
            }
        }

        return best;
    }

    /// <summary>匹配地表分区覆盖的特征块。</summary>
    private MiniMapMatchResult? MatchSurfaceCells(QueryFeatures? query, SiftOptimizationHelper.QueryU7Features? queryU7, IReadOnlyList<int> cells)
    {
        var layer = map.Layers[0];
        var block = KeyPointFeatureBlockHelper.MergeFeaturesInCells(layer.SplitBlocks, layer.TrainDescriptors, cells);
        if (block.Descriptor == null)
        {
            return null;
        }

        using (block.Descriptor)
        {
            var querySize = queryU7?.ImageSize ?? query!.ImageSize;
            var transform = queryU7 != null
                ? MatchTransientOptimized(queryU7, block.KeyPointArray, block.Descriptor)
                : Match(query, null, block.KeyPointArray, block.Descriptor, DescriptorMatcherType.BruteForce, allowGridThin: false);
            return Validate(querySize, transform, MinGlobalInliers, position =>
                Contains(new Rect(default, map.MapSize), position) &&
                cells.Contains((int)(position.Y / (map.MapSize.Height / map.SplitRow)) * map.SplitCol +
                               (int)(position.X / (map.MapSize.Width / map.SplitCol))), layer);
        }
    }

    /// <summary>匹配底图上一个点位周围的 3×3 特征块，没有切块的地图匹配整张底图。</summary>
    private MiniMapMatchResult? MatchNearbyBlocks(QueryFeatures? query, SiftOptimizationHelper.QueryU7Features? queryU7, Point2f previous)
    {
        if (map.SplitRow <= 0 || map.SplitCol <= 0)
        {
            return MatchBase(query, queryU7, DescriptorMatcherType.BruteForce, MinNearbyInliers);
        }

        // 与 ChooseBlocks 选取的范围一致
        var (row, col) = KeyPointFeatureBlockHelper.GetCellIndex(map.MapSize, map.SplitRow, map.SplitCol, previous.X, previous.Y);
        var width = map.MapSize.Width / map.SplitCol;
        var height = map.MapSize.Height / map.SplitRow;
        var range = new Rect((col - 1) * width, (row - 1) * height, width * 3, height * 3);
        var querySize = queryU7?.ImageSize ?? query!.ImageSize;
        return MatchBaseLayers(layer =>
        {
            var (keyPoints, descriptors) = layer.ChooseBlocks(previous.X, previous.Y);
            return Validate(querySize, Match(query, queryU7, keyPoints, descriptors, DescriptorMatcherType.BruteForce, allowGridThin: false), MinNearbyInliers,
                position => Contains(range, position), layer);
        });
    }

    /// <summary>匹配整张底图。</summary>
    private MiniMapMatchResult? MatchBase(QueryFeatures? query, SiftOptimizationHelper.QueryU7Features? queryU7,
        DescriptorMatcherType matcherType, int minInliers)
    {
        var range = new Rect(default, map.MapSize);
        var querySize = queryU7?.ImageSize ?? query!.ImageSize;
        var allowGridThin = map.Type == MapTypes.Teyvat;
        return MatchBaseLayers(layer => Validate(querySize, Match(query, queryU7, layer.TrainKeyPoints, layer.TrainDescriptors, matcherType, allowGridThin), minInliers,
            position => Contains(range, position), layer));
    }

    /// <summary>从表到里逐层匹配整图层。有分组分层的地图只有 0 层。</summary>
    private MiniMapMatchResult? MatchBaseLayers(Func<BaseMapLayer, MiniMapMatchResult?> match)
    {
        return map.Layers.Select(match).FirstOrDefault(result => result != null);
    }

    /// <summary>按当前配置提取小地图查询特征（优化模式缩放到 156×156 灰度并量化为 RootSIFT u7）。</summary>
    private QueryFeatures? ExtractQuery(Mat miniMap, out SiftOptimizationHelper.QueryU7Features? queryU7)
    {
        if (!_useSiftOpt)
        {
            queryU7 = null;
            return map.SiftMatcher.ExtractQueryFeatures(miniMap);
        }

        using var gray = miniMap.Channels() == 1 ? miniMap.Clone() : new Mat();
        if (miniMap.Channels() == 3)
        {
            Cv2.CvtColor(miniMap, gray, ColorConversionCodes.BGR2GRAY);
        }
        else if (miniMap.Channels() == 4)
        {
            Cv2.CvtColor(miniMap, gray, ColorConversionCodes.BGRA2GRAY);
        }

        const int targetSize = SiftOptimizationHelper.MiniMapSiftQuerySize;
        if (gray.Cols == targetSize && gray.Rows == targetSize)
        {
            queryU7 = SiftOptimizationHelper.ExtractQueryU7(SiftOptimizationHelper.GetMiniMapSift(), gray);
        }
        else
        {
            using var resized = new Mat();
            Cv2.Resize(gray, resized, new Size(targetSize, targetSize), interpolation: InterpolationFlags.Cubic);
            queryU7 = SiftOptimizationHelper.ExtractQueryU7(SiftOptimizationHelper.GetMiniMapSift(), resized);
        }

        return null;
    }

    /// <summary>匹配一组特征，单组异常不影响其他候选。</summary>
    private FeatureTransform? Match(QueryFeatures? query, SiftOptimizationHelper.QueryU7Features? queryU7,
        KeyPoint[] keyPoints, Mat descriptors, DescriptorMatcherType matcherType, bool allowGridThin)
    {
        try
        {
            if (queryU7 != null)
            {
                return SiftOptimizationHelper.MatchTransform(queryU7, keyPoints, descriptors, isBigMap: false, allowGridThin: allowGridThin);
            }

            return Feature2DExtensions.KnnMatchTransform(query!, keyPoints, descriptors, matcherType);
        }
        catch (OpenCVException e)
        {
            Debug.WriteLine($"地图{map.Type}特征匹配失败:{e.Message}");
            return null;
        }
    }

    /// <summary>优化模式下匹配临时合并特征块，不写入全局 H-IVF 缓存。</summary>
    private FeatureTransform? MatchTransientOptimized(SiftOptimizationHelper.QueryU7Features queryU7, KeyPoint[] keyPoints, Mat descriptors)
    {
        try
        {
            var fit = SiftOptimizationHelper.MatchTransientFit(queryU7, keyPoints, descriptors, isBigMap: false);
            return fit?.ToFeatureTransform(queryU7.ImageSize);
        }
        catch (OpenCVException e)
        {
            Debug.WriteLine($"地图{map.Type}临时块特征匹配失败:{e.Message}");
            return null;
        }
    }

    /// <summary>校验内点数、缩放、层比例和中心位置，全部满足才算定位成功。</summary>
    private MiniMapMatchResult? Validate(Size querySize, FeatureTransform? match, int minInliers,
        Func<Point2f, bool> isInRange, BaseMapLayer layer)
    {
        if (match is not { } transform || transform.InlierCount < minInliers || !transform.IsUniformScale(ScaleTolerance))
        {
            return null;
        }

        // 换算为 1080P 下每个屏幕像素对应的底图像素数，再求层比例
        var imagePixelsPerScreenPixel = transform.Scale * querySize.Width / MapAssets.MimiMapRect1080P.Width;
        var layerScale = (float)MiniMapMatchConfig.ExactSize / MiniMapMatchConfig.OriginalSize * map.MapImageScale / imagePixelsPerScreenPixel;
        return layerScale is >= MinLayerScale and <= MaxLayerScale && isInRange(transform.Center)
            ? new MiniMapMatchResult(transform.Center, layerScale)
            {
                MapType = map.Type,
                LayerId = layer.LayerId,
                LayerGroupId = layer.LayerGroupId,
                LayerName = layer.Name,
                Floor = layer.Floor,
                IsGroupLayer = layer.IsGroupLayer
            }
            : null;
    }

    /// <summary>点是否在向四周扩张后的矩形内。</summary>
    private static bool Contains(Rect rect, Point2f point, float padding = 0)
    {
        return point.X >= rect.Left - padding && point.X < rect.Right + padding &&
               point.Y >= rect.Top - padding && point.Y < rect.Bottom + padding;
    }

    /// <summary>检查当前地图能否使用分类。只有一个分区的地图不需要分类，地表格号与特征块划分不一致时不能使用。</summary>
    private static bool CheckClassifier(SceneBaseMap map)
    {
        if (MiniMapRegionClassifier.Shared is not { } classifier || !classifier.HasMultipleRegions(map.Type))
        {
            return false;
        }

        var grid = classifier.SurfaceGrid;
        if (grid.MapType != map.Type.ToString() ||
            (grid.MapWidth == map.MapSize.Width && grid.MapHeight == map.MapSize.Height && grid.Rows == map.SplitRow && grid.Cols == map.SplitCol))
        {
            return true;
        }

        SceneBaseMap.Logger?.LogWarning("小地图区域分类的地表网格与地图 {MapType} 不匹配，将使用全图匹配", map.Type);
        return false;
    }
}
