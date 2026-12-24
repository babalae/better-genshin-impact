using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.OpenCv.Model;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.Helpers;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

public static class Feature2DExtensions
{
    private static readonly Dictionary<DescriptorMatcherType, DescriptorMatcher> MatcherFactory = new()
    {
        { DescriptorMatcherType.BruteForce, DescriptorMatcher.Create(DescriptorMatcherType.BruteForce.ToString()) },
        { DescriptorMatcherType.FlannBased, DescriptorMatcher.Create(DescriptorMatcherType.FlannBased.ToString()) }
    };

    private static DescriptorMatcher GetMatcher(DescriptorMatcherType type)
    {
        return MatcherFactory[type];
    }

    #region 生成并保存特征

    public static void SaveFeatures(this Feature2D feature2D, string trainImagePath, string trainKeyPointsPath, string trainDescriptorsPath)
    {
        Mat trainDescriptors = new();
        var img = Bv.ImRead(trainImagePath, ImreadModes.Grayscale);

        feature2D.DetectAndCompute(img, null, out var trainKeyPoints, trainDescriptors);

        FeatureStorageHelper.SaveKeyPointArray(trainKeyPoints, trainKeyPointsPath);
        FeatureStorageHelper.SaveDescMat(trainDescriptors, trainDescriptorsPath);
    }

    #endregion

    #region 普通匹配

    /// <summary>
    /// 用于从训练图像和查询图像中找到匹配的特征点，计算透视变换并确定查询图像的中心点在训练图像中的位置。
    /// </summary>
    /// <param name="feature2D"></param>
    /// <param name="trainKeyPoints">训练图像中的关键点集合。</param>
    /// <param name="trainDescriptors">训练图像的特征描述子。</param>
    /// <param name="queryMat">查询图像的 Mat 对象。</param>
    /// <param name="queryMatMask">查询图像的 Mask，用于限定检测特征的区域。</param>
    /// <param name="matcherType">描述符匹配器的类型，默认为 DescriptorMatcherType.FlannBased</param>
    /// <param name="bigMapErrorLimit">大地图中心一致性误差上限，单位为底图像素。为空时保持原匹配逻辑。</param>
    /// <returns></returns>
    public static Point2f Match(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null,
        DescriptorMatcherType matcherType = DescriptorMatcherType.FlannBased, double? bigMapErrorLimit = null)
    {
        SpeedTimer speedTimer = new();

        using var queryDescriptors = new Mat();
#pragma warning disable CS8604 // 引用类型参数可能为 null。
        feature2D.DetectAndCompute(queryMat, queryMatMask, out var queryKeyPoints, queryDescriptors);
#pragma warning restore CS8604 // 引用类型参数可能为 null。
        speedTimer.Record("模板生成KeyPoint");

        if (bigMapErrorLimit.HasValue && queryKeyPoints.Length < 4) return default;
        var matches = GetMatcher(matcherType).Match(queryDescriptors, trainDescriptors);
        //Finding the Minimum and Maximum Distance
        double minDistance = 1000; //Backward approximation
        double maxDistance = 0;
        for (int i = 0; i < queryDescriptors.Rows; i++)
        {
            double distance = matches[i].Distance;
            if (distance > maxDistance)
            {
                maxDistance = distance;
            }

            if (distance < minDistance)
            {
                minDistance = distance;
            }
        }

        // Debug.WriteLine($"max distance : {maxDistance}");
        // Debug.WriteLine($"min distance : {minDistance}");

        var pointsQuery = new List<Point2f>();
        var pointsTrain = new List<Point2f>();
        //Screening better matching points
        // var goodMatches = new List<DMatch>();
        for (int i = 0; i < queryDescriptors.Rows; i++)
        {
            double distance = matches[i].Distance;
            if (distance < Math.Max(minDistance * 2, 0.02))
            {
                pointsQuery.Add(queryKeyPoints[matches[i].QueryIdx].Pt);
                pointsTrain.Add(trainKeyPoints[matches[i].TrainIdx].Pt);
                //Compression of new ones with distances less than ranges DMatch
                // goodMatches.Add(matches[i]);
            }
        }

        speedTimer.Record("FlannMatch");

        // var outMat = new Mat();

        // algorithm RANSAC Filter the matched results
        var pQuery = pointsQuery.ToPoint2d();
        var pTrain = pointsTrain.ToPoint2d();
        using var outMask = new Mat();
        // If the original matching result is null, Skip the filtering step
        if (pQuery.Count > 0 && pTrain.Count > 0)
        {
            if (bigMapErrorLimit.HasValue && pQuery.Count < 4) return default;
            using var hMat = Cv2.FindHomography(pQuery, pTrain, HomographyMethods.Ransac, mask: outMask);
            if (bigMapErrorLimit.HasValue && (hMat.Empty() || !Cv2.CheckRange(hMat, true))) return default;
            speedTimer.Record("FindHomography");

            // 1. 计算查询图像的中心点
            var queryCenterPoint = new Point2f(queryMat.Cols / 2f, queryMat.Rows / 2f);

            // 2. 使用单应矩阵进行透视变换
            Point2f[] queryCenterPoints = [queryCenterPoint];
            Point2f[] transformedCenterPoints = Cv2.PerspectiveTransform(queryCenterPoints, hMat);

            // 3. 获取变换后的中心点
            var trainCenterPoint = transformedCenterPoints[0];
            if (bigMapErrorLimit is double limit &&
                !BigMapMatchValidator.IsValid(pointsQuery, pointsTrain, outMask, queryCenterPoint, trainCenterPoint, limit))
                return default;
            speedTimer.Record("PerspectiveTransform");
            speedTimer.DebugPrint();
            return trainCenterPoint;
        }

        speedTimer.DebugPrint();
        return new Point2f();
    }

    #endregion 普通匹配

    #region Knn匹配

    /// <summary>
    /// https://github.com/tignioj/minimap/blob/main/matchmap/sifttest/sifttest5.py
    /// Copilot 生成
    /// </summary>
    /// <returns></returns>
    public static Point2f KnnMatch(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null,
        DescriptorMatcherType matcherType = DescriptorMatcherType.FlannBased, double? bigMapErrorLimit = null)
    {
        SpeedTimer speedTimer = new();
        using var queryDescriptors = new Mat();
#pragma warning disable CS8604 // 引用类型参数可能为 null。
        feature2D.DetectAndCompute(queryMat, queryMatMask, out var queryKeyPoints, queryDescriptors);
#pragma warning restore CS8604 // 引用类型参数可能为 null。
        speedTimer.Record("模板生成KeyPoint");
        if (queryKeyPoints.Length == 0 || queryDescriptors.Empty())
        {
            // 查询图未检测到任何特征点时，空描述子会让 knnMatch 抛出 OpenCVException（type=0），直接按匹配失败处理
            return new Point2f();
        }

        var matches = GetMatcher(matcherType).KnnMatch(queryDescriptors, trainDescriptors, k: 2);
        speedTimer.Record("FlannMatch");

        // 应用比例测试来过滤匹配点
        List<DMatch> goodMatches = [];
        foreach (var match in matches)
        {
            if (match.Length == 2 && match[0].Distance < 0.75 * match[1].Distance)
            {
                goodMatches.Add(match[0]);
            }
        }

        if (goodMatches.Count < 7)
        {
            return new Point2f();
        }

        // 获取匹配点的坐标
        var srcPts = goodMatches.Select(m => queryKeyPoints[m.QueryIdx].Pt).ToArray();
        var dstPts = goodMatches.Select(m => trainKeyPoints[m.TrainIdx].Pt).ToArray();

        speedTimer.Record("GetGoodMatchPoints");

        // 使用RANSAC找到变换矩阵
        using var mask = new Mat();
        using var hMat = Cv2.FindHomography(srcPts.ToList().ToPoint2d(), dstPts.ToList().ToPoint2d(), HomographyMethods.Ransac, 3.0, mask);
        if (hMat.Empty() || (bigMapErrorLimit.HasValue && !Cv2.CheckRange(hMat, true)))
        {
            return new Point2f();
        }

        speedTimer.Record("FindHomography");

        // 计算小地图的中心点
        var h = queryMat.Rows;
        var w = queryMat.Cols;
        var centerPoint = new Point2f(w / 2f, h / 2f);
        Point2f[] centerPoints = [centerPoint];
        Point2f[] transformedCenter = Cv2.PerspectiveTransform(centerPoints, hMat);
        if (bigMapErrorLimit is double limit &&
            !BigMapMatchValidator.IsValid(srcPts, dstPts, mask, centerPoint, transformedCenter[0], limit))
            return default;

        speedTimer.Record("PerspectiveTransform");
        speedTimer.DebugPrint();
        // 返回小地图在大地图中的中心坐标
        return transformedCenter[0];
    }

    /// <summary>提取查询图特征，供同一张图与多组训练特征匹配时复用。</summary>
    internal static QueryFeatures ExtractQueryFeatures(this Feature2D feature2D, Mat queryMat)
    {
        var descriptors = new Mat();
        feature2D.DetectAndCompute(queryMat, null, out var keyPoints, descriptors);
        return new QueryFeatures(keyPoints, descriptors, queryMat.Size());
    }

    /// <summary>
    /// 使用已提取的查询特征匹配，返回变换和内点数，匹配点不足时返回 null。
    /// 匹配规则与 <see cref="KnnMatch"/> 一致，结果是否可信由调用方校验
    /// </summary>
    /// <param name="query">查询图特征。</param>
    /// <param name="trainKeyPoints">训练图特征点。</param>
    /// <param name="trainDescriptors">训练图描述子，32 位浮点或 8 位整数。</param>
    /// <param name="matcherType">描述符匹配器的类型。FlannBased 只支持 32 位浮点。</param>
    internal static FeatureTransform? KnnMatchTransform(QueryFeatures query, KeyPoint[] trainKeyPoints, Mat trainDescriptors,
        DescriptorMatcherType matcherType = DescriptorMatcherType.BruteForce)
    {
        if (query.IsEmpty || trainDescriptors.Rows < 2)
        {
            return null;
        }

        var matches = GetMatcher(matcherType).KnnMatch(query.GetDescriptors(trainDescriptors.Type()), trainDescriptors, k: 2);
        return EstimateTransform(query, trainKeyPoints, matches);
    }

    /// <summary>与已建好索引的训练特征匹配，规则与上一个重载相同。</summary>
    /// <param name="query">查询图特征。</param>
    /// <param name="train">训练图特征及索引。</param>
    /// <param name="bigMapErrorLimit">优先模式下大地图的底图像素误差上限。</param>
    internal static FeatureTransform? KnnMatchTransform(QueryFeatures query, IndexedTrainFeatures train, double? bigMapErrorLimit = null)
    {
        return query.IsEmpty ? null : EstimateTransform(query, train.KeyPoints, train.KnnMatch(query.Descriptors), bigMapErrorLimit);
    }

    /// <summary>由最近邻匹配结果计算变换和内点数，匹配点不足时返回 null。</summary>
    /// <param name="query">查询图特征。</param>
    /// <param name="trainKeyPoints">训练图特征点。</param>
    /// <param name="matches">每个查询特征最接近的两个训练特征。</param>
    /// <param name="bigMapErrorLimit">仅大地图优先模式校验中心和四角。</param>
    private static FeatureTransform? EstimateTransform(QueryFeatures query, KeyPoint[] trainKeyPoints, DMatch[][] matches,
        double? bigMapErrorLimit = null)
    {
        // 应用比例测试来过滤匹配点
        var goodMatches = matches
            .Where(match => match.Length == 2 && match[0].Distance < 0.75 * match[1].Distance)
            .Select(match => match[0])
            .ToList();
        if (goodMatches.Count < 7)
        {
            return null;
        }

        // 使用RANSAC找到变换矩阵
        var srcPts = goodMatches.Select(m => query.KeyPoints[m.QueryIdx].Pt).ToList();
        var dstPts = goodMatches.Select(m => trainKeyPoints[m.TrainIdx].Pt).ToList();
        using var mask = new Mat();
        using var hMat = Cv2.FindHomography(srcPts.ToPoint2d(), dstPts.ToPoint2d(), HomographyMethods.Ransac, 3.0, mask);
        if (hMat.Empty())
        {
            return null;
        }

        // 用中心及其右侧、下侧各四分之一图宽处的点，求中心位置和两个方向的缩放
        var center = new Point2f(query.ImageSize.Width / 2f, query.ImageSize.Height / 2f);
        var step = query.ImageSize.Width / 4f;
        var points = Cv2.PerspectiveTransform(
            [center, new Point2f(center.X + step, center.Y), new Point2f(center.X, center.Y + step)], hMat);
        // 复用同一次单应变换和内点掩码，避免局部内点掩盖远端的透视畸变。
        if (bigMapErrorLimit is double limit)
        {
            var size = query.ImageSize;
            Point2f[] corners = [new(0, 0), new(0, size.Height), new(size.Width, size.Height), new(size.Width, 0)];
            if (!Cv2.CheckRange(hMat, true) || !BigMapMatchValidator.IsValid(srcPts, dstPts, mask, center, points[0],
                    limit, corners, Cv2.PerspectiveTransform(corners, hMat)))
                return null;
        }

        return new FeatureTransform(
            points[0],
            new Point2f((points[1].X - points[0].X) / step, (points[1].Y - points[0].Y) / step),
            new Point2f((points[2].X - points[0].X) / step, (points[2].Y - points[0].Y) / step),
            Cv2.CountNonZero(mask));
    }

    public static Point2f KnnMatchLocal(
        this Feature2D feature2D,
        KeyPointFeatureBlock[][] splitBlocks,
        Mat trainDescriptors,
        Size trainImageSize,
        Rect searchRect,
        Mat queryMat,
        Mat? queryMatMask = null,
        int expandCells = 2, double? bigMapErrorLimit = null)
    {
        if (splitBlocks.Length == 0 || splitBlocks[0].Length == 0)
        {
            return default;
        }

        try
        {
            var (rowStart, rowEnd, colStart, colEnd) = KeyPointFeatureBlockHelper.GetCellRange(
                trainImageSize,
                splitBlocks.Length,
                splitBlocks[0].Length,
                searchRect);
            var mergedBlock = KeyPointFeatureBlockHelper.MergeFeaturesInRange(
                splitBlocks,
                trainDescriptors,
                rowStart - expandCells,
                rowEnd + expandCells,
                colStart - expandCells,
                colEnd + expandCells);
            var descriptors = mergedBlock.Descriptor;
            if (mergedBlock.KeyPointArray.Length == 0 || descriptors == null || descriptors.Empty())
            {
                descriptors?.Dispose();
                return default;
            }

            using (descriptors)
            {
                return feature2D.KnnMatch(mergedBlock.KeyPointArray, descriptors, queryMat, queryMatMask,
                    bigMapErrorLimit: bigMapErrorLimit);
            }
        }
        catch
        {
            return default;
        }
    }

    public static Point2f[] KnnMatchCorners(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat, Mat? queryMatMask = null,
        DescriptorMatcherType matcherType = DescriptorMatcherType.FlannBased, double? bigMapErrorLimit = null)
    {
        SpeedTimer speedTimer = new();
        using var queryDescriptors = new Mat();
#pragma warning disable CS8604 // 引用类型参数可能为 null。
        feature2D.DetectAndCompute(queryMat, queryMatMask, out var queryKeyPoints, queryDescriptors);
#pragma warning restore CS8604 // 引用类型参数可能为 null。
        speedTimer.Record("模板生成KeyPoint");
        if (queryKeyPoints.Length == 0 || queryDescriptors.Empty())
        {
            // 查询图未检测到任何特征点时，空描述子会让 knnMatch 抛出 OpenCVException（type=0），直接按匹配失败处理
            return [];
        }

        var matches = GetMatcher(matcherType).KnnMatch(queryDescriptors, trainDescriptors, k: 2);
        speedTimer.Record("FlannMatch");

        // 应用比例测试来过滤匹配点
        List<DMatch> goodMatches = [];
        foreach (var match in matches)
        {
            if (match.Length == 2 && match[0].Distance < 0.75 * match[1].Distance)
            {
                goodMatches.Add(match[0]);
            }
        }

        if (goodMatches.Count < 7)
        {
            return [];
        }

        // 获取匹配点的坐标
        var srcPts = goodMatches.Select(m => queryKeyPoints[m.QueryIdx].Pt).ToArray();
        var dstPts = goodMatches.Select(m => trainKeyPoints[m.TrainIdx].Pt).ToArray();

        speedTimer.Record("GetGoodMatchPoints");
        return ProjectCorners(srcPts, dstPts, queryMat.Size(), bigMapErrorLimit, speedTimer);
    }

    // 从通过比例测试的点对推算视口，优先模式同时校验中心和四角。
    internal static Point2f[] ProjectCorners(Point2f[] srcPts, Point2f[] dstPts, Size size, double? bigMapErrorLimit, SpeedTimer speedTimer)
    {
        using var mask = new Mat();
        using var hMat = Cv2.FindHomography(srcPts.ToList().ToPoint2d(), dstPts.ToList().ToPoint2d(), HomographyMethods.Ransac, 3.0, mask);
        if (hMat.Empty() || (bigMapErrorLimit.HasValue && !Cv2.CheckRange(hMat, true)))
        {
            return [];
        }

        speedTimer.Record("FindHomography");

        // 返回四个角点
        Point2f[] objCorners = [new(0, 0), new(0, size.Height), new(size.Width, size.Height), new(size.Width, 0)];
        var sceneCorners = Cv2.PerspectiveTransform(objCorners, hMat);
        if (bigMapErrorLimit is double limit)
        {
            // 范围定位最终使用外接矩形。透视变形时其中心可能远离投影后的截图中心。
            if (sceneCorners.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y))) return [];
            var rect = Cv2.BoundingRect(sceneCorners);
            var center = new Point2f(rect.X + rect.Width / 2f, rect.Y + rect.Height / 2f);
            if (rect.Width <= 0 || rect.Height <= 0 ||
                !BigMapMatchValidator.IsValid(srcPts, dstPts, mask, new Point2f(size.Width / 2f, size.Height / 2f), center, limit, objCorners, sceneCorners))
                return [];
        }
        speedTimer.Record("PerspectiveTransform");
        speedTimer.DebugPrint();
        return sceneCorners;
    }

    public static Rect KnnMatchRect(this Feature2D feature2D, KeyPoint[] trainKeyPoints, Mat trainDescriptors, Mat queryMat,
        Mat? queryMatMask = null, double? bigMapErrorLimit = null)
    {
        var corners = KnnMatchCorners(feature2D, trainKeyPoints, trainDescriptors, queryMat, queryMatMask,
            bigMapErrorLimit: bigMapErrorLimit);
        if (corners.Length == 0)
        {
            return default;
        }

        return Cv2.BoundingRect(corners);
    }

    #endregion Knn匹配
}
