using System;
using System.Diagnostics;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Layer;

public class BigMapTeyvat256Layer : BaseMapLayer
{
    // 大地图使用256  相对 2048 区块的缩放比例  2048/256=8
    public const int BigMap256ScaleTo2048 = 8;

    private static BigMapTeyvat256Layer? _instance;
    private static readonly object LockObject = new();

    private readonly Size _mapSize256;
    private readonly Feature2D _siftMatcher;

    private BigMapTeyvat256Layer(SceneBaseMap baseMap) : base(baseMap)
    {
        Floor = 0;
        var layerDir = Path.Combine(Global.Absolute(@"Assets\Map\"), baseMap.Type.ToString());
        var kpFilePath = Path.Combine(layerDir, "Teyvat_0_256_SIFT.kp.bin");
        var matFilePath = Path.Combine(layerDir, "Teyvat_0_256_SIFT.mat.png");
        TrainKeyPoints = FeatureStorageHelper.LoadKeyPointArray(kpFilePath) ?? throw new Exception($"地图数据加载失败，文件: {kpFilePath}");
        TrainDescriptors = FeatureStorageHelper.LoadDescriptorMat(matFilePath) ?? throw new Exception($"地图数据加载失败，文件: {matFilePath}");

        _mapSize256 = new Size(baseMap.MapSize.Width / BigMap256ScaleTo2048, baseMap.MapSize.Height / BigMap256ScaleTo2048);
        SplitBlocks = KeyPointFeatureBlockHelper.SplitFeatures(_mapSize256, TeyvatMap.GameMapRows * 4, TeyvatMap.GameMapCols * 4, TrainKeyPoints, TrainDescriptors);

        _siftMatcher = baseMap.SiftMatcher;
    }

    public static BigMapTeyvat256Layer GetInstance(SceneBaseMap baseMap)
    {
        if (_instance != null)
        {
            return _instance;
        }

        lock (LockObject)
        {
            if (_instance == null)
            {
                _instance = new BigMapTeyvat256Layer(baseMap);
            }
        }

        return _instance;
    }

    public Point2f GetBigMapPosition(Mat greyBigMapMat)
    {
        using var resizedGrey = ResizeHelper.Resize(greyBigMapMat, 1d / 4);
        if (SiftOptimizationHelper.IsSiftOptimizationEnabled())
        {
            var fit = SiftOptimizationHelper.MatchBigMapWithClaheRescue(resizedGrey, TrainKeyPoints, TrainDescriptors);
            return fit is { Inliers: >= 4 } validFit
                ? validFit.MapPoint(resizedGrey.Cols * 0.5, resizedGrey.Rows * 0.5)
                : default;
        }

        return _siftMatcher.Match(TrainKeyPoints, TrainDescriptors, resizedGrey);
    }

    public Rect GetBigMapRect(Mat greyBigMapMat)
    {
        using var resizedGrey = ResizeHelper.Resize(greyBigMapMat, 1d / 4);
        if (SiftOptimizationHelper.IsSiftOptimizationEnabled())
        {
            return MatchRectOptimized(resizedGrey, TrainKeyPoints, TrainDescriptors, cacheTrain: true);
        }

        return _siftMatcher.KnnMatchRect(TrainKeyPoints, TrainDescriptors, resizedGrey);
    }

    public Point2f GetBigMapPosition(Mat greyBigMapMat, Point2f expectedCenter)
    {
        using var resizedGrey = ResizeHelper.Resize(greyBigMapMat, 1d / 4);
        if (SiftOptimizationHelper.IsSiftOptimizationEnabled())
        {
            var optFit = SiftOptimizationHelper.MatchBigMapWithClaheRescue(resizedGrey, TrainKeyPoints, TrainDescriptors);
            return optFit is { Inliers: >= 4 } validFit
                ? validFit.MapPoint(resizedGrey.Cols * 0.5, resizedGrey.Rows * 0.5)
                : default;
        }

        if (!IsValidPoint(expectedCenter) || SplitBlocks.Length == 0 || SplitBlocks[0].Length == 0)
        {
            return _siftMatcher.Match(TrainKeyPoints, TrainDescriptors, resizedGrey);
        }

        var searchRect = BuildLocalSearchRect(expectedCenter, resizedGrey.Size(), _mapSize256);
        var result = _siftMatcher.KnnMatchLocal(
            SplitBlocks,
            TrainDescriptors,
            _mapSize256,
            searchRect,
            resizedGrey);
        return result == default
            ? _siftMatcher.Match(TrainKeyPoints, TrainDescriptors, resizedGrey)
            : result;
    }

    /// <summary>
    /// 根据上一个矩形位置，自适应地扩大搜索范围
    /// 自适应扩展：
    /// - blockWidth = colEnd - colStart + 1 ， blockHeight 类似，得到该矩形覆盖了多少个块。
    /// - maxBlock = max(blockWidth, blockHeight) 作为尺度。
    /// - expand = Max(1, Min(4, maxBlock / 2)) ：
    /// - 小矩形（块数少）至少扩展 1 个块；
    /// - 大矩形（块数多）根据块数扩展，但最多扩展到 4 个块，避免一下子把全图拉进来。
    /// - 在块索引上做扩展，而不是继续固定 3×3，也就实现了“根据块多少决定扩展大小”。
    /// </summary>
    /// <param name="greyBigMapMat"></param>
    /// <param name="prevRect"></param>
    /// <returns></returns>
    public Rect GetBigMapRect(Mat greyBigMapMat, Rect prevRect)
    {
        var rows = SplitBlocks.Length;
        if (prevRect == default || rows == 0)
        {
            return GetBigMapRect(greyBigMapMat);
        }

        var cols = SplitBlocks[0].Length;

        var (rowStart, rowEnd, colStart, colEnd) = KeyPointFeatureBlockHelper.GetCellRange(_mapSize256, rows, cols, prevRect);

        var blockWidth = colEnd - colStart + 1;
        var blockHeight = rowEnd - rowStart + 1;
        var maxBlock = Math.Max(blockWidth, blockHeight);

        var expand = 1;
        // var expand = Math.Max(1, Math.Min(2, maxBlock / 2));
        // Debug.WriteLine($"[提瓦特大地图]自适应扩展搜索，块范围扩展: {expand}，原范围行({rowStart},{rowEnd})列({colStart},{colEnd})");

        rowStart -= expand;
        rowEnd += expand;
        colStart -= expand;
        colEnd += expand;

        using var resizedGrey = ResizeHelper.Resize(greyBigMapMat, 1d / 4);
        var mergedBlock = KeyPointFeatureBlockHelper.MergeFeaturesInRange(SplitBlocks, TrainDescriptors, rowStart, rowEnd, colStart, colEnd);
        var keyPoints = mergedBlock.KeyPointArray;
        using var descriptors = mergedBlock.Descriptor!;

        if (SiftOptimizationHelper.IsSiftOptimizationEnabled())
        {
            var localRes = MatchRectOptimized(resizedGrey, keyPoints, descriptors, cacheTrain: false);
            if (localRes != default)
            {
                return localRes;
            }

            Debug.WriteLine("[提瓦特大地图]自适应扩展搜索失败，退回全图搜索");
            return MatchRectOptimized(resizedGrey, TrainKeyPoints, TrainDescriptors, cacheTrain: true);
        }

        var res = _siftMatcher.KnnMatchRect(keyPoints, descriptors, resizedGrey);
        if (res == default)
        {
            Debug.WriteLine("[提瓦特大地图]自适应扩展搜索失败，退回全图搜索");
            return _siftMatcher.KnnMatchRect(TrainKeyPoints, TrainDescriptors, resizedGrey);
        }
        return res;
    }

    /// <summary>优化模式下将 3-DOF 拟合转换为视口包围矩形。</summary>
    private static Rect MatchRectOptimized(Mat resizedGrey, KeyPoint[] keyPoints, Mat descriptors, bool cacheTrain)
    {
        var fit = SiftOptimizationHelper.MatchBigMapWithClaheRescue(resizedGrey, keyPoints, descriptors, cacheTrain);
        if (fit is not { Inliers: >= 4 } validFit)
        {
            return default;
        }

        var tl = validFit.MapPoint(0, 0);
        var br = validFit.MapPoint(resizedGrey.Cols, resizedGrey.Rows);
        int x = (int)MathF.Round(tl.X);
        int y = (int)MathF.Round(tl.Y);
        int w = (int)MathF.Round(br.X - tl.X);
        int h = (int)MathF.Round(br.Y - tl.Y);
        return w > 0 && h > 0 ? new Rect(x, y, w, h) : default;
    }

    private static bool IsValidPoint(Point2f point)
    {
        return float.IsFinite(point.X) && float.IsFinite(point.Y) &&
               (Math.Abs(point.X) > float.Epsilon || Math.Abs(point.Y) > float.Epsilon);
    }

    private static Rect BuildLocalSearchRect(Point2f center, Size querySize, Size trainImageSize)
    {
        var width = Math.Min(trainImageSize.Width, Math.Max(querySize.Width * 2.0, trainImageSize.Width / 4.0));
        var height = Math.Min(trainImageSize.Height, Math.Max(querySize.Height * 2.0, trainImageSize.Height / 4.0));
        var rectWidth = (int)Math.Round(width);
        var rectHeight = (int)Math.Round(height);
        var x = Math.Clamp((int)Math.Round(center.X - rectWidth / 2.0), 0, Math.Max(0, trainImageSize.Width - rectWidth));
        var y = Math.Clamp((int)Math.Round(center.Y - rectHeight / 2.0), 0, Math.Max(0, trainImageSize.Height - rectHeight));
        return new Rect(x, y, rectWidth, rectHeight);
    }
}
