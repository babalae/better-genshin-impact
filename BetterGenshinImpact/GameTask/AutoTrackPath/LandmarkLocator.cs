using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using static BetterGenshinImpact.GameTask.AutoTrackPath.LandmarkKind;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

// 直接拟合世界坐标到截图像素的等比例变换。游戏世界坐标 X 向左、Y 向上。
internal sealed record LandmarkGrid(double OffsetX, double OffsetY, double PixelsPerUnit, double ErrorPx, int LandmarkCount)
{
    // 局部拟合可靠但外推过远的候选只能用于消歧。
    public bool CanExtrapolate { get; init; } = true;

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
    // 点对搜索范围也用于稀疏解消歧，防止滑块读数临界时漏掉竞争解。
    internal const double SearchScaleDeviation = .06;
    // 拟合比例与滑块估计值之间允许的最大相对偏差。
    private const double MaxScaleDeviation = .04;
    // 最终定位至少要匹配画面中六成图标。
    internal const double MinInlierRatio = .6;
    // 场景数据由 MapLazyAssets 在进程内只加载一次，索引跟随场景复用。
    private static readonly ConcurrentDictionary<GiWorldScene, LandmarkLocator> _locators = new();
    // 保存坐标快照，避免热循环中反复将 decimal 转换为 double。
    private readonly record struct Anchor(string Id, bool IsStatue, double X, double Y);

    // 按世界坐标 X 排序的当前场景地标，供区间查找。
    private readonly Anchor[] _points;

    // 仅加载目标地图在 tp.json 中的地标，避免跨场景配对。
    public static LandmarkLocator ForMap(string mapName)
    {
        if (!MapLazyAssets.Get().ScenesDic.TryGetValue(mapName, out var scene))
            throw new InvalidOperationException($"tp.json 缺少地图「{mapName}」的地标数据。");
        return _locators.GetOrAdd(scene, static s => new LandmarkLocator(s.Points));
    }

    // 只收录检测器能识别的神像和传送锚点。
    public LandmarkLocator(IEnumerable<GiTpPosition> points)
    {
        _points = points.Where(p => p.Type is "Goddess" or "TeleportWaypoint")
            .Select(p => new Anchor(p.Id, p.Type == "Goddess", p.X, p.Y)).OrderBy(p => p.X).ToArray();
    }

    // 仅允许同类图标和地标配对。
    private static bool Compatible(Anchor point, MapLandmark target) =>
        point.IsStatue == (target.Kind == Statue);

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
    public LandmarkGrid? EstimateGrid(List<MapLandmark> visible, int width, double zoom, double mapScaleFactor, out double? networkScale, int height = 1080)
    {
        networkScale = null;
        if (visible.Count < 3 || zoom is < .95 or > 6.05 || !double.IsFinite(zoom)) return null;
        double prior = mapScaleFactor / zoom;
        if (!double.IsFinite(prior) || prior <= 0) return null;

        // 用间隔较远的地标对推导候选比例。优先从数量较少的神像出发。
        // 固定遍历顺序，使等长点对抽样及同一地标的重复命中不受轮廓枚举顺序影响。
        var icons = visible.OrderByDescending(p => p.Kind).ThenBy(p => p.X).ThenBy(p => p.Y).ToArray();
        var seeds = new List<(int A, int B, double Length)>();
        for (int i = 0; i < icons.Length; i++)
        for (int j = i + 1; j < icons.Length; j++)
        {
            double length = Math.Sqrt(Square(icons[i].X - icons[j].X) + Square(icons[i].Y - icons[j].Y));
            if (length >= 120) seeds.Add((i, j, length));
        }
        seeds.Sort(static (a, b) => b.Length.CompareTo(a.Length));
        var solutions = new HashSet<LandmarkGrid>();
        // 每帧复用拟合工作区，不在候选循环中分配集合。
        var matches = new List<(MapLandmark Icon, Anchor Point)>(icons.Length);
        var used = new HashSet<string>();
        // 按间距分散选取，避免画面边缘新增的锚点占满全部最长点对。
        int seedCount = Math.Min(24, seeds.Count);
        for (int i = 0; i < seedCount; i++)
        {
            var (first, second, length) = seeds[i * seeds.Count / seedCount];
            var a = icons[first];
            var b = icons[second];
            double dx = a.X - b.X, dy = a.Y - b.Y;
            // 由单轴残差不超过 4 px 和比例下界反推世界坐标搜索范围，保留 5 px 余量。
            double tolerance = (SearchScaleDeviation * length + 5) / ((1 - SearchScaleDeviation) * prior);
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
                    if (!double.IsFinite(k) || Math.Abs(k / prior - 1) > SearchScaleDeviation ||
                        Math.Abs(dx - k * vx) > 4 || Math.Abs(dy - k * vy) > 4) continue;
                    var result = Fit(icons, a.X + p.X * k, a.Y + p.Y * k, k, width, height, matches, used);
                    if (result != null) solutions.Add(result);
                }
            }
        }

        var best = solutions.OrderByDescending(s => s.LandmarkCount).ThenBy(s => s.ErrorPx).FirstOrDefault();
        if (best == null || best.LandmarkCount < icons.Length * MinInlierRatio) return null;
        // 滑块只约束候选范围和最终验收，不参与最小二乘计算。
        networkScale = best.PixelsPerUnit;
        if (!best.CanExtrapolate || Math.Abs(best.PixelsPerUnit / prior - 1) > MaxScaleDeviation) return null;
        // 四点解可能只因多一个误命中而胜出。像素取整会改变残差比，不能据此排除三点竞争解。
        // 稀疏解在搜索范围内均参与消歧，只有满足更严格的比例和外推条件才能返回。
        double conflictLimit = best.LandmarkCount <= 4 ? SearchScaleDeviation : MaxScaleDeviation;
        foreach (var other in solutions)
        {
            if (other == best || Math.Abs(other.PixelsPerUnit / prior - 1) > conflictLimit) continue;
            if (best.LandmarkCount > 4 && other.LandmarkCount != best.LandmarkCount) continue;

            // 两个逆变换之差对各轴都是线性的，端点的最大偏差覆盖整个视口（含中心）。
            double ratio = prior / best.PixelsPerUnit;
            double otherRatio = prior / other.PixelsPerUnit;
            double dx = best.OffsetX * ratio - other.OffsetX * otherRatio;
            double dy = best.OffsetY * ratio - other.OffsetY * otherRatio;
            double maxX = Math.Max(Math.Abs(dx), Math.Abs(dx - width * (ratio - otherRatio)));
            double maxY = Math.Max(Math.Abs(dy), Math.Abs(dy - height * (ratio - otherRatio)));
            if (maxX + maxY > 10) return null;
        }
        return best;
    }

    // 按候选变换为图标寻找最近的同类地标，每个地标只参与一次拟合。
    private LandmarkGrid? Fit(MapLandmark[] visible, double offsetX, double offsetY, double k,
        int width, int height, List<(MapLandmark Icon, Anchor Point)> matches, HashSet<string> used)
    {
        matches.Clear();
        used.Clear();
        double limit = 6 / k;
        foreach (var icon in visible)
        {
            double u = (offsetX - icon.X) / k, v = (offsetY - icon.Y) / k;
            double best = limit * limit;
            Anchor? nearest = null;
            for (int i = LowerBound(u - limit); i < _points.Length && _points[i].X <= u + limit; i++)
            {
                var p = _points[i];
                if (!Compatible(p, icon)) continue;
                double d = Square(u - p.X) + Square(v - p.Y);
                if (d >= best) continue;
                nearest = p;
                best = d;
            }
            if (nearest is { } point && used.Add(point.Id))
                matches.Add((icon, point));
        }
        // 未显示的地标不计入分母。画面中的新增锚点可以不匹配，仅用已对应的地标拟合。
        // 四点解仍能达标时，保留三点竞争解用于消歧。需要五点及以上时提前淘汰支持不足的候选。
        double required = visible.Length * MinInlierRatio;
        if (matches.Count < 3 || (required > 4 && matches.Count < required)) return null;

        // 对所有内点做等比例最小二乘拟合，同时校正缩放读数的量化偏差和像素偏移。
        double mx = 0, my = 0, sx = 0, sy = 0;
        foreach (var (icon, point) in matches)
        {
            mx += point.X;
            my += point.Y;
            sx += icon.X;
            sy += icon.Y;
        }
        mx /= matches.Count;
        my /= matches.Count;
        sx /= matches.Count;
        sy /= matches.Count;
        double spread = 0, dot = 0;
        foreach (var (icon, point) in matches)
        {
            spread += Square(point.X - mx) + Square(point.Y - my);
            dot += (point.X - mx) * (sx - icon.X) + (point.Y - my) * (sy - icon.Y);
        }
        if (spread * k * k < Square(80)) return null;
        k = dot / spread;
        if (k <= 0) return null;
        double sum = 0;
        foreach (var (icon, point) in matches)
            sum += Square(icon.X - sx + k * (point.X - mx)) + Square(icon.Y - sy + k * (point.Y - my));
        double rms = Math.Sqrt(sum / matches.Count);
        if (rms > 3) return null;

        // 稀疏点集中在边缘时，比例误差会被外推放大。按至少一个模板像素的定位误差
        // 估算中心偏移，超过视口消歧容差时不采用该解。
        bool canExtrapolate = true;
        if (matches.Count <= 4)
        {
            double distance = Math.Sqrt(Square(sx - width / 2d) + Square(sy - height / 2d));
            double radius = k * Math.Sqrt(spread / matches.Count);
            canExtrapolate = Math.Max(1, rms) * distance <= 10 * radius;
        }
        return new LandmarkGrid(sx + k * mx, sy + k * my, k, rms, matches.Count) { CanExtrapolate = canExtrapolate };
    }

    // 计算距离与残差的平方项。
    private static double Square(double x) => x * x;
}
