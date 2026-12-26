using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 坐标、框和波纹半径使用截图像素。小地图距离按 1080P 记录，便于对照不同分辨率。
internal sealed record MapTarget(string Kind, int X, int Y, int Width, int Height, double Score)
{
    public bool Supplemental { get; init; } // 浅色背景补识别，大地图仅允许安全复用或回读，小地图首次锁定必须关联波纹
    public bool AlignmentOnly { get; init; } // 原圆心的局部扩张仅续接对齐，不能重新判定到达
    public bool RecoveryOnly { get; init; } // 停车复核只允许恢复转向和普通前进
    public double? PreviousRingDistance { get; init; } // 近身双帧复核的前一帧实测距离，只允许微调
    public bool Selected { get; init; } // 已选中的牛头不能作为批量清理依据
    public bool Tracking { get; set; } // 本帧已通过波纹验证的目标
    public Ripple? Wave { get; set; } // 已确认的波纹
    public double? Distance { get; init; } // 归一化的小地图距离
    public double? Angle { get; init; } // 相对屏幕右向的顺时针角度
    // 贴边时图标位置不能反映实际距离
    public bool Edge => Distance >= 88;
}

// 波纹的圆心、半径、覆盖率及方向分布。
internal sealed record Ripple(int X, int Y, int Radius, double Coverage,
    double? Distance = null, double? Angle = null, double Spread = 1);

// 新建前保留全图牛头，保存后只回读目标，停止追踪只需牛头。通用识别和清理复核使用全图。
internal enum MarkerScan { Full, Placement, Readback, Stop }

// 大地图识别牛头标记和遮挡物，小地图依据波纹确认当前目标。
internal sealed class MapTargetDetector : IDisposable
{
    public const string Bull = "牛头"; // 唯一可选的导航目标
    public const string Statue = "神像"; // 遮挡物或错误追踪目标
    public const string Waypoint = "锚点"; // 可能遮挡标点的传送锚点
    public const string StandaloneRipple = "独立波纹"; // 图标被箭头遮挡时的独立波纹

    private readonly Dictionary<string, Mat> _templates = new(); // 当前节点持有的灰度模板
    private readonly MiniRippleGuard _waveGuard = new(); // 跨帧验证波纹扩张
    private MapTarget? _lastTracked; // 最近一次由波纹锁定的目标
    private (MapTarget Bull, Ripple Wave, long Time)? _stoppedRing;
    private (Ripple Anchor, Ripple Wave, long Time)? _localRing;
    private (MapTarget Bull, Ripple Wave, long Time)? _nearRing;
    private bool _bullLocked;
    private long? _lastCompetition;
    private long _lastSeen; // 最近锁定时间，单位毫秒

    // 按需加载原始 1080p 模板。
    private Mat Template(string name)
    {
        if (!_templates.TryGetValue(name, out var value))
        {
            value = GameTaskManager.LoadAssetImage(name == "StatueOfTheSeven" ? "QuickTeleport" : @"AutoPathing\MapMarker", name + ".png", 1920, 1080, ImreadModes.Grayscale);
            _templates.Add(name, value);
        }
        return value;
    }

    // 切换界面后丢弃旧观测。
    public void Reset()
    {
        _lastTracked = null;
        _stoppedRing = null;
        _localRing = null;
        _nearRing = null;
        _bullLocked = false;
        _lastCompetition = null;
        _waveGuard.Reset();
    }

    // 释放本节点加载的模板。
    public void Dispose()
    {
        foreach (var image in _templates.Values)
            image.Dispose();
        _templates.Clear();
    }

    // 按画面类型归一化图标尺寸，输出原帧位置。
    public List<MapTarget> Detect(Mat gray, bool bigMap, Rect miniRect, long time,
        Ripple? aligning = null, bool requireExpansion = false, MapTarget? stoppedBull = null, MapTarget? nearBull = null) =>
        DetectCore(gray, bigMap, miniRect, time, null, aligning, requireExpansion, stoppedBull, nearBull);

    internal List<MapTarget> DetectForPlacement(Mat gray, Point projected, MarkerScan scan = MarkerScan.Placement) =>
        DetectCore(gray, true, default, 0, projected, scan: scan);

    private List<MapTarget> DetectCore(Mat gray, bool bigMap, Rect miniRect, long time, Point? projected,
        Ripple? aligning = null, bool requireExpansion = false, MapTarget? stoppedBull = null, MapTarget? nearBull = null,
        MarkerScan scan = MarkerScan.Full)
    {
        var hits = new List<MapTarget>();
        var area = bigMap ? new Rect(0, 0, gray.Width, gray.Height) : miniRect;
        double scale = bigMap ? Math.Min(gray.Width / 1920d, 1) : area.Width / 212d;
        using var crop = new Mat(gray, area);
        using var resized = new Mat();
        if (scale != 1)
            Cv2.Resize(crop, resized, new Size((int)Math.Round(area.Width / scale), (int)Math.Round(area.Height / scale)));
        var image = scale == 1 ? crop : resized;

        // 窗口仅用于相关匹配。面板按钮、主体校验和同类去重始终使用原图坐标。
        var region = default(Rect);
        if (scan != MarkerScan.Full && projected is Point pixel && scale == 1 &&
            MarkerPlacement.CanSearch(pixel, gray.Width, gray.Height))
        {
            // 半径 57 + 最大模板半宽 35 + 同类去重 10。地标还须覆盖补识别牛头周围的遮挡范围。
            int half = scan == MarkerScan.Stop ? 102 : 155;
            region = new Rect(pixel.X - half, pixel.Y - half, 2 * half + 1, 2 * half + 1);
        }
        using var window = region.Width == 0 ? null : new Mat(image, region);

        if (bigMap)
        {
            // 选中外圈和普通图标在深浅地图上的背景反差不同，分别匹配实拍模板。
            Search("MapBullSelected", Bull, .90, 40, 44);
            Search("MapBullSelectedDark", Bull, .90, 40, 44);
            Search("MapBull", Bull, .90, 34, 36);
            Search("MapBullDark", Bull, .90, 34, 36);
            if (projected is Point point)
                AddLightBull(image, Template("MapBull"), point, scale, hits);
            if (scan != MarkerScan.Stop)
            {
                Search("MapStatueSelected", Statue, .84, 44, 62);
                // 仅匹配主体上部，避开右下角的层级徽标，锚点仍取完整图标中心。
                Search("MapStatue", Statue, .86, 36, 54, 10);
                Search("MapStatueLockedLayer", Statue, .88, 36, 54, -3, -4);
                Search("MapStatueLayer", Statue, .88, 36, 54, -3, -4);
                Search("MapStatueLayerBlue", Statue, .88, 36, 54, -3, -4);
                // 牛头紧贴未解锁神像时，窄模板避开两侧的相邻图标。
                Search("MapStatueCore", Statue, .91, 36, 54, 10);
                Search("StatueOfTheSeven", Statue, .84, 36, 54, 5, 3);
                Search("MapWaypoint", Waypoint, .82, 28, 42, 9);
                // 放大后可用地标较少，补充浅色背景上的完整锚点。
                Search("MapWaypointCore", Waypoint, .91, 28, 42);
                Search("MapWaypointLayer", Waypoint, .88, 28, 42, -3, -5);
                Search("MapWaypointLockedLayer", Waypoint, .85, 28, 42, -3, -5);
                Search("MapWaypointLayerBlue", Waypoint, .86, 28, 42, -3, -5);
                Search("MapWaypointLockedLayerBlue", Waypoint, .86, 28, 42, -3, -5);
            }
        }
        else
        {
            var bull = Template("MiniBull");
            var mask = Template("MiniBullMask");
            using var scores = new Mat();
            Cv2.MatchTemplate(image, bull, scores, TemplateMatchModes.CCoeffNormed, mask);
            Collect(scores, bull, "MiniBull", Bull, .88, 20, 22);
            // 派蒙、相邻地标和雪地会覆盖双角边缘，中心菱形与两侧白底仍可独立定位。
            Search("MiniBullCore", Bull, .93, 20, 22);
            Search("MiniStatue", Statue, .80, 22, 32);
            // 角标向右突出 4 像素，方向和波纹仍以神像主体为中心。
            Search("MiniStatueLayer", Statue, .86, 22, 32, offsetX: -2);
            Search("MiniStatueLayerLight", Statue, .86, 22, 32, offsetX: -2);
            var shape = Template("MiniBullShape");
            var hint = AddMiniLightBulls(image, shape, hits, area, scale);
            // 原有强匹配及白色连通域优先。远处雪地弱峰须通过白色主体和菱形反差检查。
            Collect(scores, bull, "MiniBull", Bull, .70, 20, 22, weak: true);
            MarkActive(image, hits, area, scale, time, requireExpansion);
            if (requireExpansion && aligning != null)
                ContinueExpansion(image, hits, area, scale, aligning);
            RecoverStoppedBull(image, hits, area, scale, time, stoppedBull);
            RecoverOccluded(image, hits, area, scale, time, stoppedBull, hint);
            ReacquireNear(image, hits, area, scale, time, nearBull);
            // 已锁定后仅保留通过主体校验的远处牛头，交给导航器按实际位移消歧，不赋予波纹身份。
            hits.RemoveAll(t => t.Supplemental && !t.Tracking &&
                (!_bullLocked || t.Kind != Bull || t.Distance is not > 25));
        }

        return hits;

        void Search(string name, string kind, double threshold, int width, int height, int offsetY = 0, int offsetX = 0)
        {
            var template = Template(name);
            using var scores = new Mat();
            // 普通和跨层牛头共用主体。掩膜由实拍角标轮廓与牛头交集提取，原图尺寸和中心不变。
            var mask = name == "MapBull" ? Template(name + "Mask") : null;
            // 新建前全图保留旧牛头位置用于排除，创建与复用只对投影圆内的中心计数。
            var search = image;
            if (window != null && (kind != Bull || scan != MarkerScan.Placement))
            {
                search = window;
                offsetX += region.X;
                offsetY += region.Y;
            }
            Cv2.MatchTemplate(search, template, scores, TemplateMatchModes.CCoeffNormed, mask);
            Collect(scores, template, name, kind, threshold, width, height, offsetY, offsetX);
        }

        void Collect(Mat scores, Mat template, string name, string kind, double threshold, int width, int height,
            int offsetY = 0, int offsetX = 0, bool weak = false)
        {
            // 每个阈值连通域只取最高点，保留同类的多个目标。
            using var peaks = new Mat();
            Cv2.InRange(scores, new Scalar(threshold), new Scalar(1.001), peaks);
            Cv2.FindContours(peaks, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var contour in contours)
            {
                var bounds = Cv2.BoundingRect(contour);
                using var local = new Mat(scores, bounds);
                Cv2.MinMaxLoc(local, out _, out var score, out _, out var peak);
                int x = bounds.X + peak.X + template.Width / 2 + offsetX;
                int y = bounds.Y + peak.Y + template.Height / 2 + offsetY;
                int dx = x - 106, dy = y - 106;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (!bigMap && distance > 94) continue;
                // 首锁仍避开近身单帧强环范围，锁定后允许在进入箭头遮挡区前续跟。
                if (weak && (score >= .88 || distance <= (_bullLocked ? 25 : 32) ||
                    !HasSnowBullBody(image, x, y, Template("MiniBullShape"), Template("MiniBullMask")))) continue;
                if (bigMap && kind == Bull)
                {
                    // 编辑面板的牛头图标按钮及批量筛选图标不能作为路线点。
                    if (Math.Abs(x - (image.Width - 429)) < 8 && Math.Abs(y - 136) < 8 && image.At<byte>(83, image.Width - 429) > 160)
                        continue;
                    if (x >= 360 && Math.Abs(Math.IEEERemainder(x - 382, 166)) < 8 &&
                        Math.Abs(y - (image.Height - 163)) < 8 && image.At<byte>(image.Height - 15, 355) < 105)
                        continue;
                    // 选中态有白色圆心，普通牛头和带角标牛头则必须保留暗色菱形。
                    if (name is not ("MapBullSelected" or "MapBullSelectedDark") && !HasBullCore(image, x, y)) continue;
                }
                if (!bigMap && kind == Bull && image.At<byte>(y - 1, x) >= 210) continue;
                int px = area.X + (int)Math.Round(x * scale);
                int py = area.Y + (int)Math.Round(y * scale);
                if (hits.Any(t => t.Kind == kind && Math.Abs(t.X - px) < 10 * scale && Math.Abs(t.Y - py) < 10 * scale))
                    continue;
                hits.Add(new MapTarget(kind, px, py, (int)Math.Round(width * scale), (int)Math.Round(height * scale), Math.Round(score, 3))
                {
                    Supplemental = weak,
                    Selected = name is "MapBullSelected" or "MapBullSelectedDark",
                    Distance = bigMap ? null : Math.Round(distance, 1),
                    Angle = bigMap || distance == 0 ? null : Math.Round((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, 1)
                });
            }
        }
    }

    // 仅在实拍角标掩膜内比较白色主体交并比及中心菱形反差，避开雪地背景。
    private static bool HasSnowBullBody(Mat image, int x, int y, Mat shape, Mat mask)
    {
        using var patch = new Mat(image, new Rect(x - mask.Width / 2, y - mask.Height / 2, mask.Width, mask.Height));
        using var expected = new Mat();
        using var actual = new Mat();
        using var overlap = new Mat();
        Cv2.BitwiseAnd(shape, mask, expected);
        Cv2.Threshold(patch, actual, 230, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(actual, mask, actual);
        Cv2.BitwiseAnd(expected, actual, overlap);
        int common = Cv2.CountNonZero(overlap);
        if (common < .60 * (Cv2.CountNonZero(expected) + Cv2.CountNonZero(actual) - common)) return false;
        using var center = new Mat(image, new Rect(x - 1, y - 2, 3, 3));
        return Cv2.Mean(patch, expected).Val0 - Cv2.Mean(center).Val0 >= 60;
    }

    // 以菱形两侧白底作局部参照，避免浅色地形或实心白图标被当作牛头。
    private static bool HasBullCore(Mat image, int x, int y)
    {
        int center = image.At<byte>(y, x);
        return center <= 205 && image.At<byte>(y, x - 6) - center >= 24 &&
               image.At<byte>(y, x + 6) - center >= 24;
    }

    // 浅色背景可能淹没牛头轮廓。按中心距离取候选，完整模板外扩，避免漏掉圆周上的邻标。
    internal static void AddLightBull(Mat image, Mat template, Point projected, double scale, List<MapTarget> hits)
    {
        const int radius = MarkerPlacement.SearchRadius;
        int x = (int)Math.Round(projected.X / scale), y = (int)Math.Round(projected.Y / scale);
        int left = x - radius - template.Width / 2, top = y - radius - template.Height / 2;
        int width = template.Width + 2 * radius, height = template.Height + 2 * radius;
        if (left < 0 || top < 0 || left > image.Width - width || top > image.Height - height) return;

        using var crop = new Mat(image, new Rect(left, top, width, height));
        using var white = new Mat();
        using var shape = new Mat();
        using var scores = new Mat();
        Cv2.Threshold(crop, white, 225, 255, ThresholdTypes.Binary);
        Cv2.Threshold(template, shape, 225, 255, ThresholdTypes.Binary);
        Cv2.MatchTemplate(white, shape, scores, TemplateMatchModes.CCoeffNormed);
        while (true)
        {
            Cv2.MinMaxLoc(scores, out _, out var match, out _, out var peak);
            if (!(match >= .90)) return;
            Cv2.Circle(scores, peak, 9, Scalar.All(0), -1);
            int cx = x + peak.X - radius, cy = y + peak.Y - radius;
            var point = new Point((int)Math.Round(cx * scale), (int)Math.Round(cy * scale));
            if (point.DistanceTo(projected) > radius * scale ||
                hits.Any(t => t.Kind == Bull && point.DistanceTo(new Point(t.X, t.Y)) < 10 * scale)) continue;

            // 轮廓和灰度必须命中同一位置。仅轮廓吻合时保留疑点，禁止新建或清理。
            using var patch = new Mat(crop, new Rect(peak.X, peak.Y, template.Width, template.Height));
            using var similarity = new Mat();
            Cv2.MatchTemplate(patch, template, similarity, TemplateMatchModes.CCoeffNormed);
            double score = HasBullCore(image, cx, cy) ? similarity.At<float>(0, 0) : 0;
            hits.Add(new MapTarget(Bull, point.X, point.Y,
                (int)Math.Round(34 * scale), (int)Math.Round(36 * scale), score) { Supplemental = true });
        }
    }

    // 停止追踪时，雪地上漏检的邻近的牛头也可能触发同名列表。高亮轮廓只用于拦截，不作为点击依据。
    internal bool HasBrightStopNeighbor(Mat image, Point pixel, int radius) =>
        HasBrightStopNeighbor(image, Template("MapBull"), pixel, radius);

    internal static bool HasBrightStopNeighbor(Mat image, Mat template, Point pixel, int radius)
    {
        if (image.Width < 1920) return false;
        var window = new Rect(pixel.X - template.Width / 2 - radius, pixel.Y - template.Height / 2 - radius,
            template.Width + 2 * radius, template.Height + 2 * radius);
        if (window.X < 0 || window.Y < 0 || window.Right > image.Width || window.Bottom > image.Height) return true;
        using var crop = new Mat(image, window);
        using var white = new Mat();
        using var shape = new Mat();
        using var scores = new Mat();
        Cv2.Threshold(crop, white, 245, 255, ThresholdTypes.Binary);
        Cv2.Threshold(template, shape, 225, 255, ThresholdTypes.Binary);
        Cv2.MatchTemplate(white, shape, scores, TemplateMatchModes.CCoeffNormed);
        using var ring = new Mat(scores.Size(), MatType.CV_8UC1, Scalar.All(0));
        var center = new Point(radius, radius);
        Cv2.Circle(ring, center, radius, Scalar.All(255), -1);
        Cv2.Circle(ring, center, 6, Scalar.All(0), -1);
        Cv2.MinMaxLoc(scores, out _, out var peak, out _, out _, ring);
        return peak >= .90;
    }

    // 极浅背景会淹没普通白色轮廓。仅凭高亮不能确认牛头，仍需核验主体。
    internal MapTarget? FindExistingBull(Mat image, Point projected, MarkerMovement movement, MarkerProjection grid) =>
        FindExistingBull(image, Template("MapBull"), projected, movement, grid);

    internal static MapTarget? FindExistingBull(Mat image, Mat template, Point projected,
        MarkerMovement movement, MarkerProjection grid)
    {
        // 仅核对原尺寸素材，避免插值改变高光边界。
        const int radius = 6, inset = 6;
        var window = new Rect(projected.X - template.Width / 2 - radius, projected.Y - template.Height / 2 - radius,
            template.Width + 2 * radius, template.Height + 2 * radius);
        if (image.Width < 1920 || window.X < 0 || window.Y < 0 ||
            window.Right > image.Width || window.Bottom > image.Height) return null;

        using var crop = new Mat(image, window);
        using var white = new Mat();
        using var shape = new Mat();
        using var scores = new Mat();
        Cv2.Threshold(crop, white, 245, 255, ThresholdTypes.Binary);
        Cv2.Threshold(template, shape, 225, 255, ThresholdTypes.Binary);
        Cv2.MatchTemplate(white, shape, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out var match, out _, out var peak);
        if (!(match >= .90)) return null;

        // 轮廓可疑即保留位置。只有投影附近唯一的强峰，才在原峰位去除背景边缘核验灰度主体。
        var center = new Point(projected.X + peak.X - radius, projected.Y + peak.Y - radius);
        double score = 0;
        // 雪地旧牛头的同一轮廓可能有相邻像素同时过线。只排除峰外竞争。
        const double threshold = .93;
        Cv2.Threshold(scores, scores, threshold, 1, ThresholdTypes.Binary);
        Cv2.Rectangle(scores, new Rect(peak.X - 1, peak.Y - 1, 3, 3), Scalar.All(0), -1);
        // 普通路径最多按 2 个世界单位换算，另计两轴各半像素的投影取整误差。复用仍需通过原到达精度判定。
        double limit = 2;
        if (!movement.Precise && !movement.FacingOnly)
        {
            var worldRadius = Math.Min(2, movement.ArrivalDistance / movement.ImageScale);
            var scale = Math.Min(grid.PixelsPerUnit, grid.PixelsPerUnitY);
            limit = Math.Clamp(worldRadius * scale + Math.Sqrt(.5), 2, radius);
        }
        if (match > threshold && Cv2.CountNonZero(scores) == 0 && center.DistanceTo(projected) <= limit &&
            HasBullCore(image, center.X, center.Y))
        {
            using var core = new Mat(template, new Rect(inset, inset, template.Width - 2 * inset, template.Height - 2 * inset));
            using var patch = new Mat(crop, new Rect(peak.X + inset, peak.Y + inset, core.Width, core.Height));
            Cv2.MatchTemplate(patch, core, scores, TemplateMatchModes.CCoeffNormed);
            var similarity = scores.At<float>(0, 0);
            if (similarity >= .85f) score = similarity;
        }
        return new MapTarget(Bull, center.X, center.Y, 34, 36, score) { Supplemental = true };
    }

    // 雪地牛头标记旁的圆形图标会污染整块灰度模板。只比较同一白色连通域，普通牛头和角标牛头优先。
    private Point? AddMiniLightBulls(Mat image, Mat shape, List<MapTarget> hits, Rect area, double scale)
    {
        Point? hint = null;
        int hints = 0;
        using var white = new Mat();
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        // 模板取实拍牛头的白色连通域，画面阈值略高以断开与邻近圆标的浅色连接。
        Cv2.Threshold(image, white, 230, 255, ThresholdTypes.Binary);
        int count = Cv2.ConnectedComponentsWithStats(white, labels, stats, centroids);
        using var scores = new Mat();
        using var kernel = new Mat();
        for (int i = 1; i < count; i++)
        {
            int Stat(ConnectedComponentsTypes field) => stats.At<int>(i, (int)field);
            int w = Stat(ConnectedComponentsTypes.Width), h = Stat(ConnectedComponentsTypes.Height);
            // 归一化后牛头约为 20×22，角和下缘可能被箭头遮住。
            if (w is < 16 or > 22 || h is < 15 or > 23 || Stat(ConnectedComponentsTypes.Area) is < 145 or > 225)
                continue;
            int left = Stat(ConnectedComponentsTypes.Left), top = Stat(ConnectedComponentsTypes.Top);
            int x = left + w / 2, y = top + h / 2;
            // 蓝箭头会遮掉朝向小地图中心的牛角，包围盒中心随之偏移。仅已锁定的近处牛头允许校正缺口。
            bool near = _bullLocked && _lastTracked?.Wave is { Distance: <= 25 } &&
                Math.Abs(x - 106) <= 24 && Math.Abs(y - 106) <= 24;
            if (!near && h < 17) continue;
            int margin = near && (h < 21 || w < 19) ? 3 : 1;
            var window = new Rect(x - shape.Width / 2 - margin, y - shape.Height / 2 - margin,
                shape.Width + 2 * margin, shape.Height + 2 * margin);
            if (window.X < 0 || window.Y < 0 || window.Right > image.Width || window.Bottom > image.Height) continue;

            // 轮廓和原模板必须在同一位置匹配。
            using var local = new Mat(labels, window);
            using var component = new Mat();
            Cv2.InRange(local, Scalar.All(i), Scalar.All(i), component);
            Cv2.MatchTemplate(component, shape, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out var score, out _, out var peak);
            if (!(score >= .86)) continue;
            bool shifted = h < 17 || Math.Abs(peak.X - margin) > 1 || Math.Abs(peak.Y - margin) > 1;
            x += peak.X - margin;
            y += peak.Y - margin;
            int dx = x - 106, dy = y - 106;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            int px = area.X + (int)Math.Round(x * scale), py = area.Y + (int)Math.Round(y * scale);
            if (distance > 94 || hits.Any(t => t.Kind == Bull && Math.Abs(t.X - px) < 10 * scale &&
                                             Math.Abs(t.Y - py) < 10 * scale)) continue;
            if (left <= x - shape.Width / 2 || top <= y - shape.Height / 2 ||
                left + w >= x + shape.Width / 2 || top + h >= y + shape.Height / 2) continue;
            using var body = new Mat(component, new Rect(peak.X, peak.Y, shape.Width, shape.Height));
            // 小地图牛头中心是暗色菱形。用本帧的白色主体作参照，避免实心亮斑通过。
            using var center = new Mat(image, new Rect(x - 1, y - 2, 3, 3));
            using var patch = new Mat(image, new Rect(window.X + peak.X, window.Y + peak.Y, shape.Width, shape.Height));
            double whiteMean = Cv2.Mean(patch, body).Val0;
            if (whiteMean - Cv2.Mean(center).Val0 < 40) continue;

            // 双向检查形状。只允许搜环提示在箭头半径内缺少不到一成的白色主体。
            using var expanded = new Mat();
            using var diff = new Mat();
            Cv2.Dilate(body, expanded, kernel);
            Cv2.Subtract(shape, expanded, diff);
            int missing = Cv2.CountNonZero(diff);
            if (missing == 0 && score < .88) continue;
            if (missing != 0)
            {
                if (!near || missing > 16) continue;
                Cv2.Circle(diff, 106 - x + shape.Width / 2, 106 - y + shape.Height / 2, 11, Scalar.All(0), -1);
                if (Cv2.CountNonZero(diff) != 0) continue;
            }
            Cv2.Subtract(expanded, body, diff);
            if (whiteMean - Cv2.Mean(patch, diff).Val0 < 40) continue;
            Cv2.Dilate(shape, expanded, kernel);
            Cv2.Subtract(body, expanded, diff);
            if (Cv2.CountNonZero(diff) != 0) continue;

            // 残缺的牛头只提示搜环位置，不能作为候选图标、初锁或加速依据。
            if (missing != 0)
            {
                hint = new Point(x, y);
                hints++;
                continue;
            }
            if (shifted) continue;

            hits.Add(new MapTarget(Bull, px, py,
                (int)Math.Round(20 * scale), (int)Math.Round(22 * scale), Math.Round(score, 3))
            {
                Supplemental = true,
                Distance = Math.Round(distance, 1),
                Angle = distance == 0 ? null : Math.Round((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, 1)
            });
        }
        return hints == 1 ? hint : null;
    }

    // 全图粗搜可能遗漏已锁近环。只复核原圆心的扩张，不接受单帧强环，也不写全图历史。
    internal static void ContinueExpansion(Mat image, List<MapTarget> hits, Rect area, double scale, Ripple previous)
    {
        // 包括多个补识别牛头都有波纹、无法选出唯一目标的情况。
        if (hits.Any(t => t.Wave != null)) return;
        int x = (int)Math.Round((previous.X - area.X) / scale);
        int y = (int)Math.Round((previous.Y - area.Y) / scale);
        if (FindRipple(image, x, y, 0, area, scale) is not { Spread: >= .45 } wave ||
            wave.X != previous.X || wave.Y != previous.Y ||
            (wave.Radius - previous.Radius) / scale is not (>= 1 and <= 12)) return;
        hits.Add(new MapTarget(StandaloneRipple, previous.X, previous.Y, 0, 0, wave.Coverage)
        {
            Tracking = true, AlignmentOnly = true, Distance = previous.Distance, Angle = previous.Angle,
            Wave = previous with { Radius = wave.Radius, Coverage = wave.Coverage, Spread = wave.Spread }
        });
    }

    // 全图粗搜漏掉被箭头遮住的近处牛头时，停车后只在原牛头附近验证两帧同心外扩，不写全图历史。
    internal void RecoverStoppedBull(Mat image, List<MapTarget> hits, Rect area, double scale, long time, MapTarget? bull)
    {
        var previous = _stoppedRing;
        _stoppedRing = null;
        // 包括尚未剔除的弱牛头。全图有其他图标或有效波纹时，不能借局部结果消除歧义。
        if (bull == null || hits.Any(t => t.Kind != StandaloneRipple || t.Wave != null)) return;
        int x = (int)Math.Round((bull.X - area.X) / scale);
        int y = (int)Math.Round((bull.Y - area.Y) / scale);
        if (FindRipple(image, x, y, 4, area, scale) is not { Coverage: >= .75, Spread: >= .68, Distance: > 8 } wave ||
            wave.Distance >= bull.Distance) return;
        int dx = wave.X - bull.X, dy = wave.Y - bull.Y;
        if (dx * dx + dy * dy > 16 * scale * scale) return;

        _stoppedRing = (bull, wave, time);
        if (previous is not { } last || !ReferenceEquals(last.Bull, bull) || time - last.Time is not (>= 80 and <= 320) ||
            wave.X != last.Wave.X || wave.Y != last.Wave.Y ||
            (wave.Radius - last.Wave.Radius) / scale is not (>= 4 and <= 12)) return;
        hits.Add(new MapTarget(StandaloneRipple, wave.X, wave.Y, 0, 0, wave.Coverage)
        {
            Tracking = true, RecoveryOnly = true, Distance = wave.Distance, Angle = wave.Angle, Wave = wave
        });
    }

    // 箭头遮住近处牛头时，画面其他位置的固定亮弧可能挤掉全图粗搜中的真环。
    // 只在已锁牛头的最后实测圆心附近另找一峰，必须有两帧同心扩张，不借用全图历史。
    private void RecoverOccluded(Mat image, List<MapTarget> hits, Rect area, double scale, long time,
        MapTarget? stopped, Point? hint)
    {
        var previous = _localRing;
        _localRing = null;
        // 已进入微调后只由导航器授权 ContinueExpansion，不能凭旧圆心重启对齐。
        if (!_bullLocked || _lastTracked?.Wave is not { Distance: > 8 and <= 25 } anchor ||
            hits.Any(t => t.Wave != null))
            return;
        if (stopped != null ? !ReferenceEquals(stopped.Wave, anchor) : time - _lastSeen > 2500)
            return;
        int x = (int)Math.Round((anchor.X - area.X) / scale);
        int y = (int)Math.Round((anchor.Y - area.Y) / scale);
        const int range = 10;
        if (stopped == null)
        {
            if (hint is not Point center) return;
            (x, y) = (center.X, center.Y);
        }
        if (FindRipple(image, x, y, stopped == null ? 1 : range, area, scale, local: true) is not { Distance: <= 25 } wave ||
            wave.Distance >= anchor.Distance || wave.Coverage < .75 || wave.Spread < .80 ||
            (wave.Distance <= 8 && (stopped == null || wave.Coverage < .80)) ||
            new Point(wave.X, wave.Y).DistanceTo(new Point(anchor.X, anchor.Y)) > range * scale ||
            hits.Any(t => t.Kind != StandaloneRipple && Math.Abs(t.X - wave.X) <= 12 * scale &&
                          Math.Abs(t.Y - wave.Y) <= 12 * scale)) return;

        // 跨入微调范围时两帧都须达到近身强环标准，不能借较远一帧的历史判定到达。
        _localRing = (anchor, wave, time);
        if (previous is not { } last || !ReferenceEquals(anchor, last.Anchor) || time - last.Time is not (>= 80 and <= 320) ||
            (wave.Distance <= 8) != (last.Wave.Distance <= 8) ||
            Math.Abs(wave.X - last.Wave.X) + Math.Abs(wave.Y - last.Wave.Y) > scale ||
            (wave.Radius - last.Wave.Radius) / scale is not (>= 4 and <= 12)) return;
        var pulse = new MapTarget(StandaloneRipple, wave.X, wave.Y, 0, 0, wave.Coverage)
        {
            Tracking = true, RecoveryOnly = stopped != null && wave.Distance > 8,
            Distance = wave.Distance, Angle = wave.Angle, Wave = wave
        };
        hits.Add(pulse);
        if (!pulse.RecoveryOnly)
        {
            _lastTracked = pulse;
            _lastSeen = time;
        }
    }

    // 仅接纳刚刚发出停车指令的同一实测环。沿用近环复核的授权、时限和清空逻辑。
    internal void ParkedAtBoundary(MapTarget bull)
    {
        if (bull.Wave is { } wave && _lastTracked is { Kind: StandaloneRipple } &&
            ReferenceEquals(_lastTracked.Wave, wave) &&
            _lastSeen - _lastCompetition is not (>= 0 and <= 320))
            _nearRing = (bull, wave, _lastSeen);
    }

    // 从小地图中心独立搜环，不能用旧位置代替本帧的圆心或半径。
    private void ReacquireNear(Mat image, List<MapTarget> hits, Rect area, double scale, long time, MapTarget? bull)
    {
        var previous = _nearRing;
        _nearRing = null;
        if (bull == null || time - _lastCompetition is >= 0 and <= 320) return;
        // 全图也命中同一独立环时，仍须经过局部唯一性和双帧扩张校验。
        var global = hits.FirstOrDefault(t => t.Wave != null);
        if (global != null && (previous == null || !ReferenceEquals(previous.Value.Bull, bull) ||
                !ReferenceEquals(previous.Value.Wave, bull.Wave) ||
                global is not { Kind: StandaloneRipple, Tracking: true,
                    RecoveryOnly: false, AlignmentOnly: false, Wave.Distance: > 8 and <= 8.5 } ||
                hits.Count(t => t.Wave != null) > 1)) return;
        if (FindRipple(image, image.Width / 2, image.Height / 2, 8, area, scale, fresh: true)
                is not { Distance: <= 8.5, Spread: >= .80 } wave ||
            (global != null && (wave.X != global.X || wave.Y != global.Y || wave.Radius != global.Wave!.Radius)) ||
            hits.Any(t => t.Kind != StandaloneRipple && Math.Abs(t.X - wave.X) <= 12 * scale &&
                          Math.Abs(t.Y - wave.Y) <= 12 * scale)) return;

        // 首帧可被箭头遮住一部分，末帧及两帧平均覆盖率仍须达到 75%。
        _nearRing = (bull, wave, time);
        if (previous is not { } last || !ReferenceEquals(last.Bull, bull) || time - last.Time is not (>= 80 and <= 320) ||
            wave.Coverage < .75 || wave.Coverage + last.Wave.Coverage < 1.5 ||
            Math.Abs(wave.X - last.Wave.X) + Math.Abs(wave.Y - last.Wave.Y) > scale ||
            (wave.Radius - last.Wave.Radius) / scale is not (>= 4 and <= 12)) return;
        if (global != null) hits.Remove(global);
        hits.Add(new MapTarget(StandaloneRipple, wave.X, wave.Y, 0, 0, wave.Coverage)
        {
            Tracking = true, PreviousRingDistance = last.Wave.Distance,
            Distance = wave.Distance, Angle = wave.Angle, Wave = wave
        });
    }

    // 在牛头标记周围和小地图内部搜索追踪波纹。
    private void MarkActive(Mat image, List<MapTarget> hits, Rect area, double scale, long time, bool requireExpansion)
    {
        // 与波纹关联窗口一致，邻近的牛头短暂掉检时仍须验证扩张。
        if (hits.Any(t => t.Kind == Bull && hits.Any(u => u.Kind == Bull && !ReferenceEquals(u, t) &&
            new Point(t.X, t.Y).DistanceTo(new Point(u.X, u.Y)) <= 24 * scale)))
            _lastCompetition = time;
        bool competing = time - _lastCompetition is >= 0 and <= 320;
        foreach (var target in hits)
        {
            int x = (int)Math.Round((target.X - area.X) / scale);
            int y = (int)Math.Round((target.Y - area.Y) / scale);
            if (FindRipple(image, x, y, 1, area, scale) is not { } wave) continue;
            // 近身新放行的低分候选不能凭单帧亮环取得追踪权。
            if (_waveGuard.Confirm(target.Kind, wave, time, scale,
                    target.Kind == Bull && (competing || target.Supplemental && target.Score < .88)))
                target.Wave = wave;
        }

        // 未通过校验的旧牛头附近圆弧不应阻止全图搜索。箭头挡住牛头时只剩独立波纹。
        if (!hits.Any(t => !t.Supplemental && t.Wave != null) && FindMiniRipple(image, area, scale) is { } ring)
        {
            var pulse = new MapTarget(StandaloneRipple, ring.X, ring.Y, 0, 0, ring.Coverage)
            {
                Distance = ring.Distance, Angle = ring.Angle
            };
            hits.Add(pulse);
            bool conflicts = _lastTracked is { Kind: Bull, Distance: > 30 } last && time - _lastSeen <= 2300 &&
                (Math.Abs(last.X - ring.X) > 20 * scale || Math.Abs(last.Y - ring.Y) > 20 * scale);
            if (!conflicts && _waveGuard.Confirm(StandaloneRipple, ring, time, scale, requireExpansion || competing))
                pulse.Wave = ring;
        }

        // 两个相邻的牛头同时有环时不能靠覆盖率猜测，也不能从当前锁定跳到另一个。
        if (competing && hits.Count(t => t.Kind == Bull && t.Wave != null) > 1 &&
            !hits.Any(t => t.Kind == Statue && t.Wave != null)) return;
        var active = SelectMiniTarget(hits, scale);
        if (active == null) return;
        bool continuous = _lastTracked != null &&
            new Point(active.X, active.Y).DistanceTo(new Point(_lastTracked.X, _lastTracked.Y)) <= 10 * scale;
        if (competing && _bullLocked && !continuous && active.Kind != Statue) return;
        active.Tracking = true;
        _bullLocked = active.Kind == Bull || _bullLocked && active.Kind == StandaloneRipple &&
            continuous && time - _lastSeen <= 5000;
        _lastTracked = active;
        _lastSeen = time;
    }

    // 只比较本帧已通过验证的波纹。原图标优先，补识别牛头不能抢占异心的独立波纹。
    internal static MapTarget? SelectMiniTarget(IReadOnlyList<MapTarget> hits, double scale)
    {
        var original = hits.Where(t => !t.Supplemental && t.Kind != StandaloneRipple && t.Wave != null)
            .MaxBy(t => t.Wave!.Coverage);
        if (original != null) return original;

        var pulse = hits.FirstOrDefault(t => t.Kind == StandaloneRipple && t.Wave != null);
        // 补识别必须有自己的同心波纹。多个候选都满足时保留独立环，不能靠覆盖率猜测目标。
        var candidates = hits.Where(t => t.Supplemental && t.Kind == Bull && t.Wave != null &&
                                         SameCenter(t, t.Wave) && (pulse == null || SameCenter(t, pulse.Wave!)))
            .Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : pulse;

        bool SameCenter(MapTarget icon, Ripple wave)
        {
            double dx = icon.X - wave.X, dy = icon.Y - wave.Y;
            return dx * dx + dy * dy <= 4 * scale * scale;
        }
    }

    private const int RayCount = 96; // 每圈采样方向数
    private static readonly Point[,] Rays = BuildRays(); // 预计算各半径的采样偏移
    private static readonly (double Sin, double Cos)[] Directions =
        Enumerable.Range(0, RayCount).Select(i => Math.SinCos(i * Math.Tau / RayCount)).ToArray();

    // 按方向和半径预计算整数采样坐标。
    private static Point[,] BuildRays()
    {
        var rays = new Point[64, RayCount];
        for (int i = 0; i < RayCount; i++)
        {
            var (sin, cos) = Math.SinCos(i * Math.Tau / RayCount);
            for (int r = 0; r < rays.GetLength(0); r++)
                rays[r, i] = new Point((int)Math.Floor(r * cos), (int)Math.Floor(r * sin));
        }
        return rays;
    }

    // 先在整个圆形小地图按 2 像素步长、每圈 16 个方向选点，再用原来的 96 个方向精定位。
    internal static Ripple? FindMiniRipple(Mat image, Rect area, double scale) =>
        FindRipple(image, image.Width / 2, image.Height / 2, image.Width / 2, area, scale, scanMiniMap: true);

    // 从径向亮度差和整圈分布估计圆心。
    private static Ripple? FindRipple(Mat image, int x, int y, int range, Rect area, double scale,
        bool scanMiniMap = false, bool local = false, bool fresh = false)
    {
        const int outer = 34;
        const int inner = 17;
        int margin = outer + range + 4;
        var rect = new Rect(x - margin, y - margin, margin * 2, margin * 2)
            .Intersect(new Rect(0, 0, image.Width, image.Height));
        using var patch = new Mat(image, rect);
        patch.GetArray(out byte[] pixels);
        var candidates = scanMiniMap ? new PriorityQueue<Point, double>() : null;
        double best = 0;
        Point? firstPeak = null;
        int firstRadius = 0;
        bool ambiguous = false;
        int bestX = 0, bestY = 0, radius = 0;
        double coverage = 0, spread = 1;
        if (candidates != null)
        {
            for (int cy = 0; cy < image.Height; cy += 2)
            for (int cx = 0; cx < image.Width; cx += 2)
            {
                if ((cx - x) * (cx - x) + (cy - y) * (cy - y) > range * range) continue;
                double score = SearchCenter(cx, cy, 6);
                if (score <= 0) continue;
                candidates.Enqueue(new Point(cx, cy), score);
                if (candidates.Count > 8) candidates.Dequeue();
            }
            foreach (var candidate in candidates.UnorderedItems)
                Refine(candidate.Element.X, candidate.Element.Y, 1);
        }
        else
        {
            Refine(x, y, range);
        }

        if (best == 0 || ambiguous) return null;
        int dx = bestX - image.Width / 2, dy = bestY - image.Height / 2;
        return new Ripple(area.X + (int)Math.Round(bestX * scale), area.Y + (int)Math.Round(bestY * scale),
            (int)Math.Round(radius * scale), Math.Round(coverage, 3),
            Math.Round(Math.Sqrt(dx * dx + dy * dy), 1),
            (dx == 0 && dy == 0) ? null : Math.Round((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, 1),
            Math.Round(spread, 3));

        void Refine(int centerX, int centerY, int span)
        {
            for (int cy = Math.Max(0, centerY - span); cy <= Math.Min(image.Height - 1, centerY + span); cy++)
            for (int cx = Math.Max(0, centerX - span); cx <= Math.Min(image.Width - 1, centerX + span); cx++)
                SearchCenter(cx, cy, 1);
        }

        double SearchCenter(int cx, int cy, int step)
        {
            int p = (cy - rect.Y) * rect.Width + cx - rect.X;
            double peak = 0;
            for (int r = inner; r <= outer; r++)
            {
                int visible = 0, bright = 0, sum = 0;
                double cos = 0, sin = 0, cos2 = 0, sin2 = 0;
                for (int i = 0; i < RayCount; i += step)
                {
                    var outside = Rays[r + 3, i];
                    if (!rect.Contains(cx + outside.X, cy + outside.Y)) continue;
                    var mid = Rays[r, i];
                    var inside = Rays[r - 3, i];
                    int contrast = 2 * pixels[p + mid.Y * rect.Width + mid.X]
                                 - pixels[p + inside.Y * rect.Width + inside.X]
                                 - pixels[p + outside.Y * rect.Width + outside.X];
                    visible++;
                    if (contrast > 14)
                    {
                        bright++;
                        if (step == 1)
                        {
                            var direction = Directions[i];
                            var second = Directions[i * 2 % RayCount];
                            cos += direction.Cos;
                            sin += direction.Sin;
                            cos2 += second.Cos;
                            sin2 += second.Sin;
                        }
                    }
                    sum += Math.Clamp(contrast, -20, 80);
                }
                if (visible < RayCount / step / 2) continue;
                if (step > 1)
                {
                    if (bright >= visible * .5)
                        peak = Math.Max(peak, (double)sum * bright / (visible * visible));
                    continue;
                }
                if (bright < visible * .60 || sum <= visible * 14) continue;
                var distribution = MiniRippleGuard.Spread(bright, cos, sin, cos2, sin2);
                if (local || fresh)
                {
                    if (bright < visible * .70 || distribution < (fresh ? .80 : .75)) continue;
                    var center = new Point(cx, cy);
                    if (fresh || bright >= visible * .80 && distribution >= .80)
                    {
                        // 独立重搜时排除同一画面内的异心峰和多重同心环。
                        if (firstPeak == null) firstRadius = r;
                        firstPeak ??= center;
                        if (center.DistanceTo(firstPeak.Value) > 4 || fresh && Math.Abs(r - firstRadius) >= 4)
                            ambiguous = true;
                    }
                }
                double score = (double)sum / visible * (.35 + .65 * distribution);
                if (score <= best) continue;
                best = score;
                bestX = cx;
                bestY = cy;
                radius = r;
                coverage = (double)bright / visible;
                spread = distribution;
            }
            return peak;
        }
    }
}
