using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using BetterGenshinImpact.Service;
using OpenCvSharp;
using OpenCvSharp.Features2D;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

/// <summary>
/// 地图匹配优化选项与 SIFT 优化资源管理（移植自 Rust 版 <c>bettergi-rs</c>）：
/// 涵盖 H-IVF RootSIFT <c>u7</c> 索引缓存、调优 SIFT 提取器、3-DOF RANSAC 拟合、大地图静态 UI 掩膜及 CLAHE 救援。
/// </summary>
internal static class SiftOptimizationHelper
{
    /// <summary>小地图 SIFT 优化查询尺寸（对齐 Rust 版 156×156）。</summary>
    public const int MiniMapSiftQuerySize = 156;

    /// <summary>暗图/分层地图亮度门限：低于此值直接启用 CLAHE 增强。</summary>
    public const double DarkBigMapMeanThreshold = 60.0;

    /// <summary>首轮大地图内点数低于此值时触发 CLAHE 救援回退。</summary>
    public const int ClaheRescueInlierThreshold = 10;

    /// <summary>触发 64×64 网格 Top-K 抽稀的特征点数量门槛（仅用于超大底图，不影响子图与分层）。</summary>
    private const int GridThinThreshold = 100_000;

    private static readonly ConditionalWeakTable<Mat, CachedHivfEntry> HivfCache = new();
    private static readonly object MiniMapSiftLock = new();
    private static readonly object BigMapSiftLock = new();
    private static readonly object BigMapClaheSiftLock = new();
    private static readonly object UiMaskLock = new();
    private static readonly ThreadLocal<CLAHE> ClaheLocal = new(() => Cv2.CreateCLAHE(3.0, new Size(8, 8)));

    private static SIFT? _miniMapSift;
    private static SIFT? _bigMapSift;
    private static SIFT? _bigMapClaheSift;
    private static Mat? _uiMask480x270;

    /// <summary>读取是否启用 0.5x 小地图模板匹配优化（未初始化配置时安全返回 false）。</summary>
    public static bool IsHalfResTemplateMatchEnabled()
    {
        try
        {
            return ConfigService.Config?.PathingConditionConfig.EnableHalfResTemplateMatch ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>读取是否启用 SIFT 特征匹配优化（未初始化配置时安全返回 false）。</summary>
    public static bool IsSiftOptimizationEnabled()
    {
        try
        {
            return ConfigService.Config?.PathingConditionConfig.EnableSiftOptimization ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>获取小地图优化 SIFT 提取器（nOctaveLayers=2, contrastThreshold=0.03, edgeThreshold=10, sigma=1.4）。</summary>
    public static SIFT GetMiniMapSift()
    {
        if (_miniMapSift != null)
        {
            return _miniMapSift;
        }

        lock (MiniMapSiftLock)
        {
            return _miniMapSift ??= SIFT.Create(0, 2, 0.03, 10.0, 1.4);
        }
    }

    /// <summary>获取大地图优化 SIFT 提取器（nOctaveLayers=2, contrastThreshold=0.04, edgeThreshold=10, sigma=1.4）。</summary>
    public static SIFT GetBigMapSift()
    {
        if (_bigMapSift != null)
        {
            return _bigMapSift;
        }

        lock (BigMapSiftLock)
        {
            return _bigMapSift ??= SIFT.Create(0, 2, 0.04, 10.0, 1.4);
        }
    }

    /// <summary>获取大地图 CLAHE 救援用 SIFT 提取器（contrastThreshold=0.03）。</summary>
    public static SIFT GetBigMapClaheSift()
    {
        if (_bigMapClaheSift != null)
        {
            return _bigMapClaheSift;
        }

        lock (BigMapClaheSiftLock)
        {
            return _bigMapClaheSift ??= SIFT.Create(0, 2, 0.03, 10.0, 1.4);
        }
    }

    /// <summary>对单通道灰度图执行 CLAHE(3.0, 8×8) 对比度增强（线程隔离实例）。</summary>
    public static void ApplyClahe(Mat graySrc, Mat dst)
    {
        ClaheLocal.Value!.Apply(graySrc, dst);
    }

    /// <summary>
    /// 按需生成大地图 16:9 静态 UI 掩膜（480×270 校准，遮蔽左上横幅、右上状态栏、左侧缩放条、左下齿轮和右下地区/UID）。
    /// 非 16:9 或小图返回 null。
    /// </summary>
    public static Mat? GetOrCreateBigMapUiMask(Size querySize, out bool shouldDispose)
    {
        shouldDispose = false;
        int w = querySize.Width;
        int h = querySize.Height;
        if (w < 320 || h < 180 || Math.Abs((float)w / h - 16f / 9f) > 0.12f)
        {
            return null;
        }

        var baseMask = GetBaseUiMask480x270();
        if (w == 480 && h == 270)
        {
            return baseMask;
        }

        var scaled = new Mat();
        Cv2.Resize(baseMask, scaled, querySize, interpolation: InterpolationFlags.Nearest);
        shouldDispose = true;
        return scaled;
    }

    /// <summary>提取带可选掩膜的查询特征，并一次性量化为 RootSIFT <c>u7</c> 结构。</summary>
    public static QueryU7Features ExtractQueryU7(SIFT sift, Mat queryGray, Mat? mask = null)
    {
        using var desc = new Mat();
        sift.DetectAndCompute(queryGray, mask, out var kps, desc);
        HIvfIndex.ExtractFeaturesToU7(kps, desc, thinGridTopK: false, out var pts, out var angles, out var u7, out var norms);
        return new QueryU7Features(pts, angles, u7, norms, queryGray.Size());
    }

    /// <summary>将已有 <see cref="QueryFeatures"/> 量化为 RootSIFT <c>u7</c> 结构。</summary>
    public static QueryU7Features ToQueryU7(QueryFeatures query)
    {
        HIvfIndex.ExtractFeaturesToU7(query.KeyPoints, query.Descriptors, thinGridTopK: false, out var pts, out var angles, out var u7, out var norms);
        return new QueryU7Features(pts, angles, u7, norms, query.ImageSize);
    }

    /// <summary>
    /// 获取或创建训练特征对应的 H-IVF 缓存条目（以 <paramref name="trainDescriptors"/> 为弱键，随 Mat 回收自动释放）。
    /// </summary>
    public static CachedHivfEntry GetOrBuildCachedTrain(
        KeyPoint[] trainKeyPoints,
        Mat trainDescriptors,
        bool isBigMap,
        bool allowGridThin)
    {
        if (HivfCache.TryGetValue(trainDescriptors, out var existing) &&
            existing.Count == trainKeyPoints.Length &&
            existing.IsBigMap == isBigMap)
        {
            return existing;
        }

        var entry = BuildTrainEntry(trainKeyPoints, trainDescriptors, isBigMap, allowGridThin);
        HivfCache.Remove(trainDescriptors);
        HivfCache.Add(trainDescriptors, entry);
        return entry;
    }

    /// <summary>使用已构建的训练条目与查询 u7 特征执行匹配，返回 3-DOF 平移缩放拟合。</summary>
    public static TranslationScaleFit? MatchFit(QueryU7Features query, CachedHivfEntry train, double reprojThresh = 3.0)
    {
        if (query.IsEmpty || train.Count < 2)
        {
            return null;
        }

        var src = new List<Point2d>();
        var dst = new List<Point2d>();

        if (train.Index != null)
        {
            train.Index.MatchRatio(
                query.Points, query.Angles, query.U7, query.Norms,
                train.Nprobe1, train.Nprobe2,
                HIvfIndex.DefaultAngleTolU8, HIvfIndex.RatioSqNum, HIvfIndex.RatioSqDen,
                src, dst);
            // 正北方向角过滤后候选不足时，放宽至全角度 (±180°) 重试一次
            if (src.Count < 7)
            {
                train.Index.MatchRatio(
                    query.Points, query.Angles, query.U7, query.Norms,
                    train.Nprobe1, train.Nprobe2,
                    128, HIvfIndex.RatioSqNum, HIvfIndex.RatioSqDen,
                    src, dst);
            }
        }
        else
        {
            HIvfIndex.MatchRatioBruteU7(
                train.BrutePts!, train.BruteAngles!, train.BruteU7!, train.BruteNorms!,
                query.Points, query.Angles, query.U7, query.Norms,
                HIvfIndex.DefaultAngleTolU8, HIvfIndex.RatioSqNum, HIvfIndex.RatioSqDen,
                src, dst);
            if (src.Count < 7)
            {
                HIvfIndex.MatchRatioBruteU7(
                    train.BrutePts!, train.BruteAngles!, train.BruteU7!, train.BruteNorms!,
                    query.Points, query.Angles, query.U7, query.Norms,
                    128, HIvfIndex.RatioSqNum, HIvfIndex.RatioSqDen,
                    src, dst);
            }
        }

        return src.Count < 7 ? null : TranslationScaleRansac.Fit(src, dst, reprojThresh);
    }

    /// <summary>直接对临时特征（如未缓存的分块合并结果）执行优化匹配，不写入全局缓存。</summary>
    public static TranslationScaleFit? MatchTransientFit(
        QueryU7Features query,
        KeyPoint[] trainKeyPoints,
        Mat trainDescriptors,
        bool isBigMap,
        double reprojThresh = 3.0)
    {
        if (query.IsEmpty || trainKeyPoints.Length < 2)
        {
            return null;
        }

        var entry = BuildTrainEntry(trainKeyPoints, trainDescriptors, isBigMap, allowGridThin: false);
        return MatchFit(query, entry, reprojThresh);
    }

    /// <summary>使用已缓存的 H-IVF 训练条目匹配并返回 <see cref="FeatureTransform"/>。</summary>
    public static FeatureTransform? MatchTransform(
        QueryU7Features query,
        KeyPoint[] trainKeyPoints,
        Mat trainDescriptors,
        bool isBigMap = false,
        bool allowGridThin = false,
        double reprojThresh = 3.0)
    {
        var entry = GetOrBuildCachedTrain(trainKeyPoints, trainDescriptors, isBigMap, allowGridThin);
        var fit = MatchFit(query, entry, reprojThresh);
        return fit?.ToFeatureTransform(query.ImageSize);
    }

    /// <summary>
    /// 优化版大地图匹配入口（含 UI 掩膜、暗图/低内点 CLAHE 救援、H-IVF 缓存与 3-DOF RANSAC 拟合）。
    /// </summary>
    public static TranslationScaleFit? MatchBigMapWithClaheRescue(
        Mat resizedGray,
        KeyPoint[] trainKeyPoints,
        Mat trainDescriptors,
        bool cacheTrain = true,
        double reprojThresh = 3.0)
    {
        var train = cacheTrain
            ? GetOrBuildCachedTrain(trainKeyPoints, trainDescriptors, isBigMap: true, allowGridThin: false)
            : BuildTrainEntry(trainKeyPoints, trainDescriptors, isBigMap: true, allowGridThin: false);
        return MatchBigMapWithClaheRescue(resizedGray, train, reprojThresh);
    }

    /// <summary>使用已准备好的训练条目执行优化版大地图匹配与 CLAHE 救援。</summary>
    public static TranslationScaleFit? MatchBigMapWithClaheRescue(
        Mat resizedGray,
        CachedHivfEntry train,
        double reprojThresh = 3.0)
    {
        var uiMask = GetOrCreateBigMapUiMask(resizedGray.Size(), out bool disposeMask);
        try
        {
            double meanLuma = Cv2.Mean(resizedGray).Val0;
            bool isDark = meanLuma < DarkBigMapMeanThreshold;
            TranslationScaleFit? primary = null;

            if (!isDark)
            {
                var q = ExtractQueryU7(GetBigMapSift(), resizedGray, uiMask);
                primary = MatchFit(q, train, reprojThresh);
            }

            if (primary is { Inliers: >= ClaheRescueInlierThreshold })
            {
                return primary;
            }

            using var claheMat = new Mat();
            ApplyClahe(resizedGray, claheMat);
            var qClahe = ExtractQueryU7(GetBigMapClaheSift(), claheMat, uiMask);
            var rescued = MatchFit(qClahe, train, reprojThresh);

            if (primary is { } p && rescued is { } r)
            {
                return r.Inliers >= p.Inliers ? r : p;
            }

            return rescued ?? primary;
        }
        finally
        {
            if (disposeMask)
            {
                uiMask?.Dispose();
            }
        }
    }

    /// <summary>构建大地图训练条目（大地图使用 K1=16, K2=16, nprobe1=2, nprobe2=8）。</summary>
    public static CachedHivfEntry BuildTrainEntry(
        KeyPoint[] trainKeyPoints,
        Mat trainDescriptors,
        bool isBigMap,
        bool allowGridThin)
    {
        bool shouldThin = allowGridThin && !isBigMap && trainKeyPoints.Length >= GridThinThreshold;
        HIvfIndex.ExtractFeaturesToU7(trainKeyPoints, trainDescriptors, shouldThin,
            out var pts, out var angles, out var u7, out var norms);

        int count = pts.Length;
        if (count == 0)
        {
            return new CachedHivfEntry(trainKeyPoints.Length, isBigMap, null, 0, 0, [], [], [], []);
        }

        if (!isBigMap && count < HIvfIndex.BlockHivfThreshold)
        {
            return new CachedHivfEntry(trainKeyPoints.Length, false, null, 0, 0, pts, angles, u7, norms);
        }

        var (k1, k2, np1, np2) = isBigMap
            ? (16, 16, 2, 8)
            : count >= 40_000
                ? HIvfIndex.GetGlobalParams(count)
                : HIvfIndex.GetBlockParams(count);
        var index = HIvfIndex.BuildFromU7(pts, angles, u7, norms, k1, k2);
        return new CachedHivfEntry(trainKeyPoints.Length, isBigMap, index, np1, np2, null, null, null, null);
    }

    private static Mat GetBaseUiMask480x270()
    {
        if (_uiMask480x270 != null)
        {
            return _uiMask480x270;
        }

        lock (UiMaskLock)
        {
            if (_uiMask480x270 != null)
            {
                return _uiMask480x270;
            }

            var mask = new Mat(270, 480, MatType.CV_8UC1, Scalar.All(255));
            Rect[] rects =
            [
                new(0, 0, 106, 95),    // 左上活动横幅 + 任务/探索通知栏
                new(240, 0, 240, 24),  // 右上状态栏 + 关闭按钮 X
                new(0, 65, 20, 125),   // 左侧缩放滑条
                new(0, 242, 24, 28),   // 左下设置齿轮
                new(384, 234, 96, 36)  // 右下地区名/探索度/UID/切区钮
            ];
            foreach (var r in rects)
            {
                using var roi = new Mat(mask, r);
                roi.SetTo(Scalar.All(0));
            }

            _uiMask480x270 = mask;
            return mask;
        }
    }

    /// <summary>已缓存的 H-IVF 索引或小型暴力匹配数据。</summary>
    internal sealed class CachedHivfEntry(
        int count,
        bool isBigMap,
        HIvfIndex? index,
        int nprobe1,
        int nprobe2,
        Point2f[]? brutePts,
        byte[]? bruteAngles,
        byte[]? bruteU7,
        uint[]? bruteNorms)
    {
        public int Count { get; } = count;
        public bool IsBigMap { get; } = isBigMap;
        public HIvfIndex? Index { get; } = index;
        public int Nprobe1 { get; } = nprobe1;
        public int Nprobe2 { get; } = nprobe2;
        public Point2f[]? BrutePts { get; } = brutePts;
        public byte[]? BruteAngles { get; } = bruteAngles;
        public byte[]? BruteU7 { get; } = bruteU7;
        public uint[]? BruteNorms { get; } = bruteNorms;
    }

    /// <summary>查询图的 RootSIFT <c>u7</c> 特征。</summary>
    internal sealed class QueryU7Features(Point2f[] points, byte[] angles, byte[] u7, uint[] norms, Size imageSize)
    {
        public Point2f[] Points { get; } = points;
        public byte[] Angles { get; } = angles;
        public byte[] U7 { get; } = u7;
        public uint[] Norms { get; } = norms;
        public Size ImageSize { get; } = imageSize;
        public bool IsEmpty => Points.Length == 0;
    }
}
