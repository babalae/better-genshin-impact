using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

// 根据 RANSAC 内点判断大地图特征匹配结果是否可信。
internal static class BigMapMatchValidator
{
    // 大地图只平移和等比缩放。用内点独立估计缩放，再检验原算法给出的中心，不替换其坐标。
    public static bool IsValid(IReadOnlyList<Point2f> query, IReadOnlyList<Point2f> train, Mat mask,
        Point2f queryCenter, Point2f trainCenter, double errorLimit,
        Point2f[]? queryCorners = null, Point2f[]? trainCorners = null)
    {
        if (query.Count != train.Count || mask.Rows != query.Count || mask.Cols != 1 ||
            mask.Type() != MatType.CV_8UC1 || !double.IsFinite(errorLimit) || errorLimit <= 0 ||
            !IsFinite(queryCenter) || !IsFinite(trainCenter))
            return false;

        var inliers = new List<(Point2f From, Point2f To)>();
        var queryPoints = new HashSet<Point2f>();
        var trainPoints = new HashSet<Point2f>();
        double mx = 0, my = 0, nx = 0, ny = 0;
        for (int i = 0; i < query.Count; i++)
        {
            if (mask.At<byte>(i, 0) == 0) continue;
            var p = query[i];
            var q = train[i];
            if (!IsFinite(p) || !IsFinite(q)) return false;
            inliers.Add((p, q));
            queryPoints.Add(p);
            trainPoints.Add(q);
            mx += p.X;
            my += p.Y;
            nx += q.X;
            ny += q.Y;
        }

        // SIFT 同一位置可产生多个方向的特征，不能将重复点计作独立的几何约束。
        if (!HasEnoughPoints(queryPoints) || !HasEnoughPoints(trainPoints)) return false;

        // 先消除平移，再通过最小二乘估计等比缩放系数。
        mx /= inliers.Count;
        my /= inliers.Count;
        nx /= inliers.Count;
        ny /= inliers.Count;
        double spread = 0, dot = 0;
        foreach (var (p, q) in inliers)
        {
            double dx = p.X - mx, dy = p.Y - my;
            spread += dx * dx + dy * dy;
            dot += dx * (q.X - nx) + dy * (q.Y - ny);
        }

        double scale = dot / spread;
        if (!double.IsFinite(scale) || scale <= 0) return false;

        // 范围定位还要验证视口边界。中央内点无法单独约束远处的透视变形。
        if (queryCorners != null || trainCorners != null)
        {
            if (queryCorners?.Length != 4 || trainCorners?.Length != 4) return false;
            for (int i = 0; i < 4; i++)
            {
                double dx = trainCorners[i].X - nx - scale * (queryCorners[i].X - mx);
                double dy = trainCorners[i].Y - ny - scale * (queryCorners[i].Y - my);
                if (!double.IsFinite(dx + dy) || dx * dx + dy * dy > errorLimit * errorLimit) return false;
            }
        }

        // 以候选中心为基准，在底图像素坐标系中计算均方根误差。
        double sum = 0;
        foreach (var (p, q) in inliers)
        {
            double dx = q.X - (double)trainCenter.X - scale * (p.X - (double)queryCenter.X);
            double dy = q.Y - (double)trainCenter.Y - scale * (p.Y - (double)queryCenter.Y);
            sum += dx * dx + dy * dy;
        }
        return Math.Sqrt(sum / inliers.Count) <= errorLimit;
    }

    // 排除投影产生的无效坐标。
    private static bool IsFinite(Point2f p) => float.IsFinite(p.X) && float.IsFinite(p.Y);

    // 单应变换至少需要四个不同位置，并排除全部共线的情况。
    private static bool HasEnoughPoints(HashSet<Point2f> points)
    {
        if (points.Count < 4) return false;
        using var it = points.GetEnumerator();
        it.MoveNext();
        var a = it.Current;
        it.MoveNext();
        var b = it.Current;
        // 所有位置共线时无法确定单应变换。
        while (it.MoveNext())
        {
            var c = it.Current;
            if ((b.X - (double)a.X) * (c.Y - (double)a.Y) != (b.Y - (double)a.Y) * (c.X - (double)a.X))
                return true;
        }
        return false;
    }
}
