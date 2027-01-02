using OpenCvSharp;
using System;
using System.Collections.Generic;
using static BetterGenshinImpact.GameTask.AutoTrackPath.LandmarkKind;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

// 参与大地图定位的图标类型。
internal enum LandmarkKind { Waypoint, Statue }

// 单个地标的类型和中心坐标，X、Y 的单位为原截图像素。
internal readonly record struct MapLandmark(LandmarkKind Kind, double X, double Y);

// 通过灰度模板识别大地图上的传送锚点和七天神像。
internal static class MapLandmarkDetector
{
    // 单批最多约 1 MiB 灰度窗口，超出时直接匹配该模板的完整图像。
    private const int MaxWindows = 1024;
    // 精验在预测位置左右、上下各搜索三个像素。
    private const int Radius = 3;
    // 单个窗口的有效分数矩阵边长。
    private const int Side = Radius * 2 + 1;

    // 共享模板只读。精验裁片止于图标中心上方，避开右下角的层级标识。
    private sealed record Template(Mat Fine, Mat Coarse, Mat? Shifted, LandmarkKind Kind, double Gate, double Threshold, double X, double Y);

    // 同类先匹配主模板。中心偏移从精验裁片左上角量起，保留亚像素精度。
    private static readonly Lazy<Template[]> _templates = new(() =>
    [
        Load("AutoTrackPath", "MapStatueCore", new Rect(0, 0, 23, 26), Statue, .60, .91, 11, 26),
        Load("QuickTeleport", "StatueOfTheSeven", new Rect(0, 0, 18, 22), Statue, .56, .88, 11.5, 22),
        Load("AutoTrackPath", "MapWaypointCore", new Rect(2, 3, 21, 15), Waypoint, .50, .77, 10, 15.15)
    ]);

    // 粗筛只取完整的 2×2 像素块，避免奇数边长改变采样比例。
    private static Template Load(string folder, string name, Rect upper, LandmarkKind kind, double gate, double threshold, double x, double y)
    {
        using var source = GameTaskManager.LoadAssetImage(folder, name + ".png", 1920, 1080, ImreadModes.Grayscale);
        var fine = new Mat(source, upper);
        // 锚点裁片的宽高均为奇数，额外保留从右下偏移一像素开始采样的版本。
        Mat Downsample(int offset)
        {
            using var even = new Mat(fine, new Rect(offset, offset, fine.Width & ~1, fine.Height & ~1));
            return even.Resize(new Size(), .5, .5, InterpolationFlags.Area);
        }
        return new Template(fine, Downsample(0), kind == Waypoint ? Downsample(1) : null, kind, gate, threshold, x, y);
    }

    // 捕获层已将高分辨率截图等比归一化，保留实际视口宽高。
    public static List<MapLandmark> Detect(Mat gray)
    {
        if (gray.Empty() || gray.Type() != MatType.CV_8UC1 || gray.Width < 18 || gray.Height < 15 ||
            gray.Width > 32768 || gray.Height > 32768 || gray.Total() > 8 * 1024 * 1024) return [];

        var hits = new List<MapLandmark>();
        using var contiguous = gray.IsContinuous() ? null : gray.Clone();
        var image = contiguous ?? gray;
        using var half = image.Resize(new Size(), .5, .5, InterpolationFlags.Area);
        foreach (var t in _templates.Value)
        {
            if (image.Width < t.Fine.Width || image.Height < t.Fine.Height) continue;
            if (!TryRefine(image, half, t, hits))
            {
                // 小图或过密候选退回原图匹配。异常密集的最终命中不送入后续两两配对。
                using var scores = new Mat();
                using var peaks = new Mat();
                Cv2.MatchTemplate(image, t.Fine, scores, TemplateMatchModes.CCoeffNormed);
                Cv2.InRange(scores, new Scalar(t.Threshold), new Scalar(1.001), peaks);
                if (Cv2.CountNonZero(peaks) > 65536) return [];
                Cv2.FindContours(peaks, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                foreach (var contour in contours)
                {
                    var bounds = Cv2.BoundingRect(contour);
                    using var local = new Mat(scores, bounds);
                    Cv2.MinMaxLoc(local, out _, out _, out _, out var peak);
                    AddHit(hits, t, bounds.X + peak.X, bounds.Y + peak.Y);
                    if (hits.Count >= MaxWindows) return [];
                }
            }
            if (hits.Count >= MaxWindows) return [];
        }
        return hits;
    }

    // 粗筛只生成候选。小图或异常密集的候选交给全图匹配，避免分配过大的坐标数组和窗口。
    private static bool TryRefine(Mat image, Mat half, Template t, List<MapLandmark> hits)
    {
        int w = t.Fine.Width + 2 * Radius, h = t.Fine.Height + 2 * Radius;
        if (image.Width < w || image.Height < h) return false;
        using var scores = new Mat();
        using var peaks = new Mat();
        Cv2.MatchTemplate(half, t.Coarse, scores, TemplateMatchModes.CCoeffNormed);
        // 两种采样相位共用候选窗口，原图精验始终使用同一份完整模板。
        if (t.Shifted != null)
        {
            using var other = new Mat();
            Cv2.MatchTemplate(half, t.Shifted, other, TemplateMatchModes.CCoeffNormed);
            Cv2.Max(scores, other, scores);
        }
        Cv2.InRange(scores, new Scalar(t.Gate), new Scalar(1.001), peaks);
        int count = Cv2.CountNonZero(peaks);
        if (count == 0) return true;
        if (count > 8192) return false;

        using var coords = new Mat();
        Cv2.FindNonZero(peaks, coords);
        var windows = SelectWindows(scores, coords.AsSpan<Point>(), image.Width - w, image.Height - h);
        if (windows.Length > MaxWindows) return false;
        Refine(image, t, windows, w, h, hits);
        return true;
    }

    // 原地压缩为局部极大点对应的原图窗口。相同分数只保留扫描顺序靠前的点。
    private static Span<Point> SelectWindows(Mat scores, Span<Point> points, int maxX, int maxY)
    {
        var values = scores.AsSpan<float>();
        int count = 0, width = scores.Width, height = scores.Height;
        foreach (var p in points)
        {
            int best = p.Y * width + p.X;
            for (int y = Math.Max(0, p.Y - 1); y <= Math.Min(height - 1, p.Y + 1); y++)
            for (int x = Math.Max(0, p.X - 1); x <= Math.Min(width - 1, p.X + 1); x++)
            {
                int i = y * width + x;
                if (values[i] > values[best] || (values[i] == values[best] && i < best)) best = i;
            }
            if (best != p.Y * width + p.X) continue;
            points[count++] = new Point(Math.Clamp(2 * p.X - Radius, 0, maxX), Math.Clamp(2 * p.Y - Radius, 0, maxY));
        }
        GC.KeepAlive(scores);
        return points[..count];
    }

    // 将同一模板的窗口纵向拼接，一次匹配。每段只读完整落在自身窗口内的 7×7 个分数。
    private static void Refine(Mat image, Template t, ReadOnlySpan<Point> windows, int w, int h, List<MapLandmark> hits)
    {
        using var strip = new Mat(h * windows.Length, w, MatType.CV_8UC1);
        var pixels = image.AsSpan<byte>();
        var buffer = strip.AsSpan<byte>();
        int stride = image.Width;
        for (int i = 0; i < windows.Length; i++)
        {
            int start = windows[i].Y * stride + windows[i].X;
            for (int row = 0; row < h; row++)
                pixels.Slice(start + row * stride, w).CopyTo(buffer.Slice((i * h + row) * w, w));
        }

        GC.KeepAlive(image); // 像素跨度只借用原图的非托管缓冲区。
        using var refined = new Mat();
        Cv2.MatchTemplate(strip, t.Fine, refined, TemplateMatchModes.CCoeffNormed);
        var scores = refined.AsSpan<float>();
        // 按粗筛位置逆序遍历，优先保留右下方的同类命中。
        for (int i = windows.Length - 1; i >= 0; i--)
        {
            var block = scores.Slice(i * h * Side, Side * Side);
            int best = 0;
            for (int j = 1; j < block.Length; j++)
                if (block[j] > block[best]) best = j;
            if (block[best] >= (float)t.Threshold)
                AddHit(hits, t, windows[i].X + best % Side, windows[i].Y + best / Side);
        }
    }

    // 两条匹配路径共用中心校准和同类去重距离。
    private static void AddHit(List<MapLandmark> hits, Template t, int x, int y)
    {
        double px = x + t.X, py = y + t.Y;
        foreach (var hit in hits)
            if (hit.Kind == t.Kind && Math.Abs(hit.X - px) < 10 && Math.Abs(hit.Y - py) < 10)
                return;
        hits.Add(new MapLandmark(t.Kind, px, py));
    }
}
