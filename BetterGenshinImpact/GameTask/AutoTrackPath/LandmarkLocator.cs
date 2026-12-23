using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using static BetterGenshinImpact.GameTask.AutoTrackPath.LandmarkKind;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

// 直接拟合世界坐标到截图像素的等比例变换。游戏世界坐标 X 向左、Y 向上。
internal sealed record LandmarkGrid(double OffsetX, double OffsetY, double PixelsPerUnit, double ErrorPx, int LandmarkCount)
{
    // 把视口中心从截图像素换算为世界坐标。
    public Point2f WorldCenter(int width, int height) =>
        new((float)((OffsetX - width / 2d) / PixelsPerUnit), (float)((OffsetY - height / 2d) / PixelsPerUnit));

    // 大地图轴向与世界坐标相反，世界坐标矩形的最小值对应屏幕右下角。
    public Rect WorldRect(int width, int height) =>
        new((int)Math.Round((OffsetX - width) / PixelsPerUnit), (int)Math.Round((OffsetY - height) / PixelsPerUnit),
            (int)Math.Round(width / PixelsPerUnit), (int)Math.Round(height / PixelsPerUnit));
}

// 将可见图标与场景内已知地标配对，估计当前视口的位置和缩放。
internal sealed class LandmarkLocator
{
    // 拟合比例与滑块估计值之间允许的最大相对偏差。
    private const double MaxScaleDeviation = .04;
    // 按世界坐标 X 排序的当前场景地标，供区间查找。
    private readonly GiTpPosition[] _points;

    // 仅加载目标地图在 tp.json 中的地标，避免跨场景配对。
    public static LandmarkLocator ForMap(string mapName)
    {
        if (!MapLazyAssets.Get().ScenesDic.TryGetValue(mapName, out var scene))
            throw new InvalidOperationException($"tp.json 缺少地图「{mapName}」的地标数据。");
        return new LandmarkLocator(scene.Points);
    }

    // 只收录检测器能识别的神像和传送锚点。
    public LandmarkLocator(IEnumerable<GiTpPosition> points)
    {
        _points = points.Where(p => p.Type is "Goddess" or "TeleportWaypoint").OrderBy(p => p.X).ToArray();
    }

    // 仅允许同类图标和地标配对。
    private static bool Compatible(GiTpPosition point, MapLandmark target) =>
        (point.Type == "Goddess") == (target.Kind == Statue);

    // 查找世界坐标 X 不小于给定值的第一个地标。
    private int LowerBound(double x)
    {
        int lo = 0, hi = _points.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_points[mid].X < x) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    // 选择内点最多、误差最小的候选解。缩放冲突或结果有歧义时返回空值。
    public LandmarkGrid? EstimateGrid(List<MapLandmark> visible, int width, double zoom, double mapScaleFactor, out double? networkScale)
    {
        networkScale = null;
        if (visible.Count < 3 || zoom is < .95 or > 6.05 || !double.IsFinite(zoom)) return null;
        double scale = Math.Min(width / 1920d, 1);
        double prior = mapScaleFactor * scale / zoom;
        if (!double.IsFinite(prior) || prior <= 0) return null;

        // 用间隔较远的地标对推导候选比例。优先从数量较少的神像出发。
        var seeds = (from a in visible
                     from b in visible
                     where a.Kind != b.Kind ? a.Kind == Statue : a.X < b.X || (a.X == b.X && a.Y < b.Y)
                     let length = Math.Sqrt(Square(b.X - a.X) + Square(b.Y - a.Y))
                     where length >= 120 * scale
                     orderby length descending
                     select (a, b, length)).ToArray();
        var solutions = new List<LandmarkGrid>();
        // 按间距分散选取，避免画面边缘新增的锚点占满全部最长点对。
        int seedCount = Math.Min(24, seeds.Length);
        for (int i = 0; i < seedCount; i++)
        {
            var (a, b, length) = seeds[i * seeds.Length / seedCount];
            double dx = a.X - b.X, dy = a.Y - b.Y;
            double tolerance = (.05 * length + 5 * scale) / prior;
            foreach (var p in _points)
            {
                if (!Compatible(p, a)) continue;
                double expectedX = p.X + dx / prior;
                for (int j = LowerBound(expectedX - tolerance); j < _points.Length && _points[j].X <= expectedX + tolerance; j++)
                {
                    var q = _points[j];
                    if (!Compatible(q, b)) continue;
                    double vx = q.X - p.X, vy = q.Y - p.Y;
                    if (Math.Abs(vy - dy / prior) > tolerance) continue;
                    double k = (dx * vx + dy * vy) / (vx * vx + vy * vy);
                    if (!double.IsFinite(k) || Math.Abs(k / prior - 1) > .06 ||
                        Math.Abs(dx - k * vx) > 4 * scale || Math.Abs(dy - k * vy) > 4 * scale) continue;
                    var result = Fit(visible, a.X + p.X * k, a.Y + p.Y * k, k, scale);
                    if (result != null) solutions.Add(result);
                }
            }
        }

        var best = solutions.OrderByDescending(s => s.LandmarkCount).ThenBy(s => s.ErrorPx).FirstOrDefault();
        if (best == null) return null;
        // 滑块只约束候选范围和最终验收，不参与最小二乘计算。
        networkScale = best.PixelsPerUnit;
        if (Math.Abs(best.PixelsPerUnit / prior - 1) > MaxScaleDeviation) return null;
        // 同等数量的内点能把同一图标映射到明显不同的世界坐标时，拒绝本次结果。
        var anchor = visible[0];
        return solutions.Any(s => s.LandmarkCount == best.LandmarkCount &&
            (Math.Abs((s.OffsetX - anchor.X) / s.PixelsPerUnit - (best.OffsetX - anchor.X) / best.PixelsPerUnit) +
             Math.Abs((s.OffsetY - anchor.Y) / s.PixelsPerUnit - (best.OffsetY - anchor.Y) / best.PixelsPerUnit)) * prior > 10 * scale) ? null : best;
    }

    // 按候选变换为图标寻找最近的同类地标，每个地标只参与一次拟合。
    private LandmarkGrid? Fit(List<MapLandmark> visible, double offsetX, double offsetY, double k, double scale)
    {
        var matches = new List<(MapLandmark Icon, GiTpPosition Point)>();
        double limit = 6 * scale / k;
        foreach (var icon in visible)
        {
            double u = (offsetX - icon.X) / k, v = (offsetY - icon.Y) / k;
            double best = limit * limit;
            GiTpPosition? nearest = null;
            for (int i = LowerBound(u - limit); i < _points.Length && _points[i].X <= u + limit; i++)
            {
                var p = _points[i];
                if (!Compatible(p, icon)) continue;
                double d = Square(u - p.X) + Square(v - p.Y);
                if (d >= best) continue;
                nearest = p;
                best = d;
            }
            if (nearest != null && !matches.Any(m => m.Point.Id == nearest.Id))
                matches.Add((icon, nearest));
        }
        // 未显示的地标不计入分母。画面中的新增锚点可以不匹配，仅用已对应的地标拟合。
        if (matches.Count < 3 || matches.Count < visible.Count * .6) return null;

        // 对所有内点做等比例最小二乘拟合，同时校正缩放读数的量化偏差和像素偏移。
        double mx = matches.Average(m => m.Point.X), my = matches.Average(m => m.Point.Y);
        double sx = matches.Average(m => m.Icon.X), sy = matches.Average(m => m.Icon.Y);
        double spread = matches.Sum(m => Square(m.Point.X - mx) + Square(m.Point.Y - my));
        if (spread * k * k < Square(80 * scale)) return null;
        k = matches.Sum(m => (m.Point.X - mx) * (sx - m.Icon.X) + (m.Point.Y - my) * (sy - m.Icon.Y)) / spread;
        if (k <= 0) return null;
        var rms = Math.Sqrt(matches.Average(m => Square(m.Icon.X - sx + k * (m.Point.X - mx)) +
                                                  Square(m.Icon.Y - sy + k * (m.Point.Y - my))));
        if (rms > 3 * scale) return null;
        return new LandmarkGrid(sx + k * mx, sy + k * my, k, rms, matches.Count);
    }

    // 计算距离与残差的平方项。
    private static double Square(double x) => x * x;
}
