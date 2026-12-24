using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 坐标、框和波纹半径使用截图像素。小地图距离按 1080P 记录，便于对照不同分辨率。
internal sealed record MapTarget(string Kind, int X, int Y, int Width, int Height, double Score)
{
    public bool Supplemental { get; init; } // 浅色背景补识别，大地图仅允许安全复用或回读，小地图必须关联波纹
    public bool AlignmentOnly { get; init; } // 原圆心的局部扩张仅续接对齐，不能重新判定到达
    public bool RecoveryOnly { get; init; } // 停车复核只允许恢复转向和普通前进
    public double? PreviousRingDistance { get; init; } // 近身双帧复核的前一帧实测距离，只允许微调
    public bool Selected { get; init; } // 已选中的星不能作为批量清理依据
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

// 大地图识别星标和遮挡物，小地图依据波纹确认当前目标。
internal sealed class MapTargetDetector : IDisposable
{
    public const string Star = "六角星"; // 唯一可选的导航目标
    public const string Statue = "神像"; // 遮挡物或错误追踪目标
    public const string Waypoint = "锚点"; // 可能遮挡标点的传送锚点
    public const string StandaloneRipple = "独立波纹"; // 图标被箭头遮挡时的独立波纹

    private readonly Dictionary<string, Mat> _templates = new(); // 当前节点持有的灰度模板
    private readonly MiniRippleGuard _waveGuard = new(); // 跨帧验证波纹扩张
    private MapTarget? _lastTracked; // 最近一次由波纹锁定的目标
    private (MapTarget Star, Ripple Wave, long Time)? _stoppedRing;
    private (Ripple Anchor, Ripple Wave, long Time)? _localRing;
    private (MapTarget Star, Ripple Wave, long Time)? _nearRing;
    private bool _starLocked;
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
        _starLocked = false;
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
        Ripple? aligning = null, bool requireExpansion = false, MapTarget? stoppedStar = null, MapTarget? nearStar = null) =>
        DetectCore(gray, bigMap, miniRect, time, null, aligning, requireExpansion, stoppedStar, nearStar);

    internal List<MapTarget> DetectForPlacement(Mat gray, Point projected) =>
        DetectCore(gray, true, default, 0, projected);

    private List<MapTarget> DetectCore(Mat gray, bool bigMap, Rect miniRect, long time, Point? projected,
        Ripple? aligning = null, bool requireExpansion = false, MapTarget? stoppedStar = null, MapTarget? nearStar = null)
    {
        var hits = new List<MapTarget>();
        var area = bigMap ? new Rect(0, 0, gray.Width, gray.Height) : miniRect;
        double scale = bigMap ? Math.Min(gray.Width / 1920d, 1) : area.Width / 212d;
        using var crop = new Mat(gray, area);
        using var resized = new Mat();
        if (scale != 1)
            Cv2.Resize(crop, resized, new Size((int)Math.Round(area.Width / scale), (int)Math.Round(area.Height / scale)));
        var image = scale == 1 ? crop : resized;

        if (bigMap)
        {
            Search("MapStarSelected", Star, .86, 40, 44);
            Search("MapStar", Star, .89, 32, 36);
            // 带层级角标的实拍模板向右下扩展，坐标仍取图标主体中心。
            Search("MapStarLayer", Star, .89, 32, 36, -3, -4);
            if (projected is Point point)
                AddLightStar(image, Template("MapStar"), point, scale, hits);
            Search("MapStatueSelected", Statue, .84, 44, 62);
            // 仅匹配主体上部，避开右下角的层级徽标，锚点仍取完整图标中心。
            Search("MapStatue", Statue, .86, 36, 54, 10);
            Search("MapStatueLockedLayer", Statue, .88, 36, 54, -3, -4);
            Search("MapStatueLayer", Statue, .88, 36, 54, -3, -4);
            Search("MapStatueLayerBlue", Statue, .88, 36, 54, -3, -4);
            // 六角星紧贴未解锁神像时，窄模板避开两侧的相邻图标。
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
        else
        {
            Search("MiniStar", Star, .85, 20, 22);
            Search("MiniStarLayer", Star, .86, 20, 22, -2, -3);
            Search("MiniStatue", Statue, .80, 22, 32);
            // 角标向右突出 4 像素，方向和波纹仍以神像主体为中心。
            Search("MiniStatueLayer", Statue, .86, 22, 32, offsetX: -2);
            Search("MiniStatueLayerLight", Statue, .86, 22, 32, offsetX: -2);
            var hint = AddMiniLightStars(image, Template("MiniStar"), hits, area, scale);
            MarkActive(image, hits, area, scale, time, requireExpansion);
            if (requireExpansion && aligning != null)
                ContinueExpansion(image, hits, area, scale, aligning);
            RecoverStoppedStar(image, hits, area, scale, time, stoppedStar);
            RecoverOccluded(image, hits, area, scale, time, stoppedStar, hint);
            ReacquireNear(image, hits, area, scale, time, nearStar);
            // 未关联追踪波纹的弱候选不能参与两圈之间的延续移动。
            hits.RemoveAll(t => t.Supplemental && !t.Tracking);
        }

        return hits;

        void Search(string name, string kind, double threshold, int width, int height, int offsetY = 0, int offsetX = 0)
        {
            var template = Template(name);
            using var scores = new Mat();
            Cv2.MatchTemplate(image, template, scores, TemplateMatchModes.CCoeffNormed);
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
                if (bigMap && kind == Star)
                {
                    // 编辑面板的星形按钮及批量筛选图标不能作为路线点。
                    if (Math.Abs(x - (image.Width - 246)) < 8 && Math.Abs(y - 136) < 8 && image.At<byte>(83, image.Width - 250) > 160)
                        continue;
                    if (Math.Abs(x - 551) < 8 && Math.Abs(y - (image.Height - 163)) < 8 && image.At<byte>(image.Height - 15, 355) < 105)
                        continue;
                    if (image.At<byte>(y, x) < 130) continue;
                }
                int px = area.X + (int)Math.Round(x * scale);
                int py = area.Y + (int)Math.Round(y * scale);
                if (hits.Any(t => t.Kind == kind && Math.Abs(t.X - px) < 10 * scale && Math.Abs(t.Y - py) < 10 * scale))
                    continue;
                hits.Add(new MapTarget(kind, px, py, (int)Math.Round(width * scale), (int)Math.Round(height * scale), Math.Round(score, 3))
                {
                    Selected = name == "MapStarSelected",
                    Distance = bigMap ? null : Math.Round(distance, 1),
                    Angle = bigMap || distance == 0 ? null : Math.Round((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, 1)
                });
            }
        }
    }

    // 雪地会降低灰度相关性。只在投影附近核对白色轮廓，搜索半径包含投影漂移和回读取整误差。
    internal static void AddLightStar(Mat image, Mat template, Point projected, double scale, List<MapTarget> hits)
    {
        const int radius = 6;
        if (hits.Any(t => t.Kind == Star && Math.Abs(t.X - projected.X) <= radius * scale &&
                          Math.Abs(t.Y - projected.Y) <= radius * scale)) return;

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
        Cv2.MinMaxLoc(scores, out _, out var match, out _, out var peak);
        if (!(match >= .90)) return;

        x += peak.X - radius;
        y += peak.Y - radius;
        // 灰度必须在同一峰位验证。只有轮廓吻合时仍记录疑点，交由决策层阻止危险操作。
        Cv2.MatchTemplate(crop, template, scores, TemplateMatchModes.CCoeffNormed);
        double score = image.At<byte>(y, x) > 225 ? scores.At<float>(peak.Y, peak.X) : 0;
        hits.Add(new MapTarget(Star, (int)Math.Round(x * scale), (int)Math.Round(y * scale),
            (int)Math.Round(32 * scale), (int)Math.Round(36 * scale), score) { Supplemental = true });
    }

    // 停止追踪时，雪地上漏检的邻星也可能触发同名列表。高亮轮廓只用于拦截，不作为点击依据。
    internal bool HasBrightStopNeighbor(Mat image, Point pixel, int radius) =>
        HasBrightStopNeighbor(image, Template("MapStar"), pixel, radius);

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

    // 极浅背景会淹没普通白色轮廓。仅凭高亮不能加入通用检测或确认保存成功。
    internal MapTarget? FindExistingStar(Mat image, Point projected, MarkerMovement movement, MarkerProjection grid) =>
        FindExistingStar(image, Template("MapStar"), projected, movement, grid, forReuse: true);

    internal static MapTarget? FindExistingStar(Mat image, Mat template, Point projected,
        MarkerMovement movement, MarkerProjection grid, bool forReuse = false)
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
        // 雪地旧星的同一轮廓可能有相邻像素同时过线。复用只排除峰外竞争，保存后仍要求唯一强峰。
        double threshold = forReuse ? .93 : .95;
        Cv2.Threshold(scores, scores, threshold, 1, ThresholdTypes.Binary);
        if (forReuse)
            Cv2.Rectangle(scores, new Rect(peak.X - 1, peak.Y - 1, 3, 3), Scalar.All(0), -1);
        // 普通路径最多按 2 个世界单位换算，另计两轴各半像素的投影取整误差。复用仍需通过原到达精度判定。
        double limit = 2;
        if (!movement.Precise && !movement.FacingOnly)
        {
            var worldRadius = Math.Min(2, movement.ArrivalDistance / movement.ImageScale);
            var scale = Math.Min(grid.PixelsPerUnit, grid.PixelsPerUnitY);
            limit = Math.Clamp(worldRadius * scale + Math.Sqrt(.5), 2, radius);
        }
        if (match > threshold && Cv2.CountNonZero(scores) == (forReuse ? 0 : 1) && center.DistanceTo(projected) <= limit &&
            image.At<byte>(center.Y, center.X) > 245)
        {
            using var core = new Mat(template, new Rect(inset, inset, template.Width - 2 * inset, template.Height - 2 * inset));
            using var patch = new Mat(crop, new Rect(peak.X + inset, peak.Y + inset, core.Width, core.Height));
            Cv2.MatchTemplate(patch, core, scores, TemplateMatchModes.CCoeffNormed);
            var similarity = scores.At<float>(0, 0);
            if (similarity >= (forReuse ? .85f : .88f)) score = similarity;
        }
        return new MapTarget(Star, center.X, center.Y, 32, 36, score) { Supplemental = true };
    }

    // 仅保存原始 1080p 的局部灰度。直接新建已排除普通、浅色及高亮轮廓，再排除被遮挡的旧星主体。
    internal bool CaptureBefore(Mat image, Point projected, Mat snapshot) =>
        CaptureBefore(image, Template("MapStar"), projected, snapshot);

    private static Rect StarWindow(Point center) => new(center.X - 48, center.Y - 48, 96, 96);

    internal static bool CaptureBefore(Mat image, Mat template, Point projected, Mat snapshot)
    {
        var window = StarWindow(projected);
        if (image.Width != 1920 || image.Height != 1080 || template.Width != 36 || template.Height != 40 ||
            window.X < 0 || window.Y < 0 || window.Right > image.Width || window.Bottom > image.Height) return false;

        using var crop = new Mat(image, window);
        using var area = new Mat(crop, new Rect(30, 28, 36, 40));
        using var core = new Mat(template, new Rect(6, 6, 24, 28));
        using var scores = new Mat();
        Cv2.MatchTemplate(area, core, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out var peak, out _, out _);
        if (!(peak < .82)) return false;
        crop.CopyTo(snapshot);
        return true;
    }

    // 仅供保存后缺星时验证变化。单独的高亮峰不能证明新星出现。
    internal MapTarget? ReadNewStar(Mat image, Point projected, Point click, MarkerMovement movement,
        MarkerProjection grid, Mat first, Mat second) =>
        ReadNewStar(image, Template("MapStar"), projected, click, movement, grid, first, second);

    internal static MapTarget? ReadNewStar(Mat image, Mat template, Point projected, Point click,
        MarkerMovement movement, MarkerProjection grid, Mat first, Mat second)
    {
        var window = StarWindow(projected);
        if (image.Width != 1920 || image.Height != 1080 || template.Width != 36 || template.Height != 40 ||
            window.X < 0 || window.Y < 0 || window.Right > image.Width || window.Bottom > image.Height ||
            first.Width != 96 || first.Height != 96 || second.Width != 96 || second.Height != 96) return null;
        var star = FindExistingStar(image, template, projected, movement, grid);
        if (star is not { Score: >= .88f }) return null;
        var center = new Point(star.X, star.Y);
        if (center.DistanceTo(projected) > Math.Sqrt(2) || center.DistanceTo(click) > 1) return null;

        using var crop = new Mat(image, window);
        var search = new Rect(24, 22, 48, 52);
        using var inside = new Mat(crop, search);
        using var shape = new Mat();
        using var expanded = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5));
        Cv2.Threshold(template, shape, 225, 255, ThresholdTypes.Binary);
        Cv2.Dilate(shape, expanded, kernel);
        int ring = Cv2.CountNonZero(expanded) - Cv2.CountNonZero(shape);
        return ring > 0 && Changed(first) && Changed(second) ? star : null;

        bool Changed(Mat before)
        {
            using var prior = new Mat(before, search);
            var outside = Cv2.Norm(before, crop, NormTypes.L1) - Cv2.Norm(prior, inside, NormTypes.L1);
            if (outside > 3 * (96 * 96 - 48 * 52)) return false;

            // 白色星体逐点增亮，同时至少一半外沿变暗，排除整体提亮和局部闪光。
            int dark = 0;
            for (int y = 0; y < shape.Height; y++)
            for (int x = 0; x < shape.Width; x++)
            {
                if (expanded.At<byte>(y, x) == 0) continue;
                int row = star.Y - window.Y - 20 + y, col = star.X - window.X - 18 + x;
                int value = crop.At<byte>(row, col), delta = value - before.At<byte>(row, col);
                if (shape.At<byte>(y, x) != 0)
                {
                    if (value <= 225 || delta < 16) return false;
                }
                else if (delta <= -16) dark++;
            }
            return dark * 2 >= ring;
        }
    }

    // 雪地星标旁的圆形图标会污染整块灰度模板。只比较同一白色连通域，普通星和角标星优先。
    private Point? AddMiniLightStars(Mat image, Mat template, List<MapTarget> hits, Rect area, double scale)
    {
        Point? hint = null;
        int hints = 0;
        using var white = new Mat();
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        // 画面阈值略高于模板，断开雪地上星形与邻近圆标之间的浅色连接。
        Cv2.Threshold(image, white, 230, 255, ThresholdTypes.Binary);
        int count = Cv2.ConnectedComponentsWithStats(white, labels, stats, centroids);
        using var shape = new Mat();
        using var scores = new Mat();
        using var kernel = new Mat();
        for (int i = 1; i < count; i++)
        {
            int Stat(ConnectedComponentsTypes field) => stats.At<int>(i, (int)field);
            int w = Stat(ConnectedComponentsTypes.Width), h = Stat(ConnectedComponentsTypes.Height);
            // 归一化后星形主体约为 18×20，原模板含 169 个白色像素。
            if (w is < 15 or > 21 || h is < 15 or > 22 || Stat(ConnectedComponentsTypes.Area) is < 135 or > 209)
                continue;
            int left = Stat(ConnectedComponentsTypes.Left), top = Stat(ConnectedComponentsTypes.Top);
            int x = left + w / 2, y = top + h / 2;
            // 蓝箭头会遮掉朝向小地图中心的星尖，包围盒中心随之偏移。仅已锁近星允许校正缺口。
            bool near = _starLocked && _lastTracked?.Wave is { Distance: <= 25 } &&
                Math.Abs(x - 106) <= 24 && Math.Abs(y - 106) <= 24;
            if (!near && h < 17) continue;
            int margin = near && (h < 19 || w < 16) ? 3 : 1;
            var window = new Rect(x - template.Width / 2 - margin, y - template.Height / 2 - margin,
                template.Width + 2 * margin, template.Height + 2 * margin);
            if (window.X < 0 || window.Y < 0 || window.Right > image.Width || window.Bottom > image.Height) continue;

            // 轮廓和原模板必须在同一位置匹配。
            using var local = new Mat(labels, window);
            using var component = new Mat();
            Cv2.InRange(local, Scalar.All(i), Scalar.All(i), component);
            if (shape.Empty()) Cv2.Threshold(template, shape, 225, 255, ThresholdTypes.Binary);
            Cv2.MatchTemplate(component, shape, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out var score, out _, out var peak);
            if (!(score >= .86)) continue;
            bool shifted = h < 17 || Math.Abs(peak.X - margin) > 1 || Math.Abs(peak.Y - margin) > 1;
            x += peak.X - margin;
            y += peak.Y - margin;
            int dx = x - 106, dy = y - 106;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            int px = area.X + (int)Math.Round(x * scale), py = area.Y + (int)Math.Round(y * scale);
            if (distance > 94 || hits.Any(t => t.Kind == Star && Math.Abs(t.X - px) < 10 * scale &&
                                             Math.Abs(t.Y - py) < 10 * scale)) continue;
            if (left <= x - template.Width / 2 || top <= y - template.Height / 2 ||
                left + w >= x + template.Width / 2 || top + h >= y + template.Height / 2) continue;
            using var body = new Mat(component, new Rect(peak.X, peak.Y, template.Width, template.Height));
            Cv2.MatchTemplate(body, template, scores, TemplateMatchModes.CCoeffNormed);
            float grayScore = scores.At<float>(0, 0);
            using var center = new Mat(image, new Rect(x - 1, y - 1, 3, 3));
            Cv2.MinMaxLoc(center, out var min, out _, out _, out _);
            if (min < 245) continue;

            // 双向检查形状。只允许搜环提示在箭头半径内缺少不到一成的白色主体。
            using var expanded = new Mat();
            using var diff = new Mat();
            Cv2.Dilate(body, expanded, kernel);
            Cv2.Subtract(shape, expanded, diff);
            int missing = Cv2.CountNonZero(diff);
            if (!(grayScore >= (missing == 0 ? .88f : .86f))) continue;
            if (missing != 0)
            {
                if (!near || missing > 16) continue;
                Cv2.Circle(diff, 106 - x + template.Width / 2, 106 - y + template.Height / 2, 11, Scalar.All(0), -1);
                if (Cv2.CountNonZero(diff) != 0) continue;
            }
            Cv2.Subtract(expanded, body, diff);
            using var patch = new Mat(image, new Rect(window.X + peak.X, window.Y + peak.Y, template.Width, template.Height));
            if (Cv2.Mean(patch, body).Val0 - Cv2.Mean(patch, diff).Val0 < 40) continue;
            Cv2.Dilate(shape, expanded, kernel);
            Cv2.Subtract(body, expanded, diff);
            if (Cv2.CountNonZero(diff) != 0) continue;

            // 残星只提示搜环位置，不能作为候选图标、初锁或加速依据。
            if (missing != 0)
            {
                hint = new Point(x, y);
                hints++;
                continue;
            }
            if (shifted) continue;

            hits.Add(new MapTarget(Star, px, py,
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
        // 包括多颗补识别星都有波纹、无法选出唯一目标的情况。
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

    // 全图粗搜漏掉被箭头遮住的近星时，停车后只在原星附近验证两帧同心外扩，不写全图历史。
    internal void RecoverStoppedStar(Mat image, List<MapTarget> hits, Rect area, double scale, long time, MapTarget? star)
    {
        var previous = _stoppedRing;
        _stoppedRing = null;
        // 包括尚未剔除的弱星。全图有其他图标或有效波纹时，不能借局部结果消除歧义。
        if (star == null || hits.Any(t => t.Kind != StandaloneRipple || t.Wave != null)) return;
        int x = (int)Math.Round((star.X - area.X) / scale);
        int y = (int)Math.Round((star.Y - area.Y) / scale);
        if (FindRipple(image, x, y, 4, area, scale) is not { Coverage: >= .75, Spread: >= .68, Distance: > 8 } wave ||
            wave.Distance >= star.Distance) return;
        int dx = wave.X - star.X, dy = wave.Y - star.Y;
        if (dx * dx + dy * dy > 16 * scale * scale) return;

        _stoppedRing = (star, wave, time);
        if (previous is not { } last || !ReferenceEquals(last.Star, star) || time - last.Time is not (>= 80 and <= 320) ||
            wave.X != last.Wave.X || wave.Y != last.Wave.Y ||
            (wave.Radius - last.Wave.Radius) / scale is not (>= 4 and <= 12)) return;
        hits.Add(new MapTarget(StandaloneRipple, wave.X, wave.Y, 0, 0, wave.Coverage)
        {
            Tracking = true, RecoveryOnly = true, Distance = wave.Distance, Angle = wave.Angle, Wave = wave
        });
    }

    // 箭头遮住近星时，画面其他位置的固定亮弧可能挤掉全图粗搜中的真环。
    // 只在已锁星的最后实测圆心附近另找一峰，必须有两帧同心扩张，不借用全图历史。
    private void RecoverOccluded(Mat image, List<MapTarget> hits, Rect area, double scale, long time,
        MapTarget? stopped, Point? hint)
    {
        var previous = _localRing;
        _localRing = null;
        // 已进入微调后只由导航器授权 ContinueExpansion，不能凭旧圆心重启对齐。
        if (!_starLocked || _lastTracked?.Wave is not { Distance: > 8 and <= 25 } anchor ||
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
    internal void ParkedAtBoundary(MapTarget star)
    {
        if (star.Wave is { } wave && _lastTracked is { Kind: StandaloneRipple } &&
            ReferenceEquals(_lastTracked.Wave, wave) &&
            _lastSeen - _lastCompetition is not (>= 0 and <= 320))
            _nearRing = (star, wave, _lastSeen);
    }

    // 从小地图中心独立搜环，不能用旧位置代替本帧的圆心或半径。
    private void ReacquireNear(Mat image, List<MapTarget> hits, Rect area, double scale, long time, MapTarget? star)
    {
        var previous = _nearRing;
        _nearRing = null;
        if (star == null || time - _lastCompetition is >= 0 and <= 320) return;
        // 全图也命中同一独立环时，仍须经过局部唯一性和双帧扩张校验。
        var global = hits.FirstOrDefault(t => t.Wave != null);
        if (global != null && (previous == null || !ReferenceEquals(previous.Value.Star, star) ||
                !ReferenceEquals(previous.Value.Wave, star.Wave) ||
                global is not { Kind: StandaloneRipple, Tracking: true,
                    RecoveryOnly: false, AlignmentOnly: false, Wave.Distance: > 8 and <= 8.5 } ||
                hits.Count(t => t.Wave != null) > 1)) return;
        if (FindRipple(image, image.Width / 2, image.Height / 2, 8, area, scale, fresh: true)
                is not { Distance: <= 8.5, Spread: >= .80 } wave ||
            (global != null && (wave.X != global.X || wave.Y != global.Y || wave.Radius != global.Wave!.Radius)) ||
            hits.Any(t => t.Kind != StandaloneRipple && Math.Abs(t.X - wave.X) <= 12 * scale &&
                          Math.Abs(t.Y - wave.Y) <= 12 * scale)) return;

        // 首帧可被箭头遮住一部分，末帧及两帧平均覆盖率仍须达到 75%。
        _nearRing = (star, wave, time);
        if (previous is not { } last || !ReferenceEquals(last.Star, star) || time - last.Time is not (>= 80 and <= 320) ||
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

    // 在星标周围和小地图内部搜索追踪波纹。
    private void MarkActive(Mat image, List<MapTarget> hits, Rect area, double scale, long time, bool requireExpansion)
    {
        // 与波纹关联窗口一致，邻星短暂掉检时仍须验证扩张。
        if (hits.Any(t => t.Kind == Star && hits.Any(u => u.Kind == Star && !ReferenceEquals(u, t) &&
            new Point(t.X, t.Y).DistanceTo(new Point(u.X, u.Y)) <= 24 * scale)))
            _lastCompetition = time;
        bool competing = time - _lastCompetition is >= 0 and <= 320;
        foreach (var target in hits)
        {
            int x = (int)Math.Round((target.X - area.X) / scale);
            int y = (int)Math.Round((target.Y - area.Y) / scale);
            if (FindRipple(image, x, y, 1, area, scale) is not { } wave) continue;
            if (_waveGuard.Confirm(target.Kind, wave, time, scale, competing && target.Kind == Star))
                target.Wave = wave;
        }

        // 未通过校验的旧星附近圆弧不应阻止全图搜索。箭头挡住六角星时只剩独立波纹。
        if (!hits.Any(t => !t.Supplemental && t.Wave != null) && FindMiniRipple(image, area, scale) is { } ring)
        {
            var pulse = new MapTarget(StandaloneRipple, ring.X, ring.Y, 0, 0, ring.Coverage)
            {
                Distance = ring.Distance, Angle = ring.Angle
            };
            hits.Add(pulse);
            bool conflicts = _lastTracked is { Kind: Star, Distance: > 30 } last && time - _lastSeen <= 2300 &&
                (Math.Abs(last.X - ring.X) > 20 * scale || Math.Abs(last.Y - ring.Y) > 20 * scale);
            if (!conflicts && _waveGuard.Confirm(StandaloneRipple, ring, time, scale, requireExpansion || competing))
                pulse.Wave = ring;
        }

        // 两颗相邻星同时有环时不能靠覆盖率猜测，也不能从当前锁定跳到另一颗。
        if (competing && hits.Count(t => t.Kind == Star && t.Wave != null) > 1 &&
            !hits.Any(t => t.Kind == Statue && t.Wave != null)) return;
        var active = SelectMiniTarget(hits, scale);
        if (active == null) return;
        bool continuous = _lastTracked != null &&
            new Point(active.X, active.Y).DistanceTo(new Point(_lastTracked.X, _lastTracked.Y)) <= 10 * scale;
        if (competing && _starLocked && !continuous && active.Kind != Statue) return;
        active.Tracking = true;
        _starLocked = active.Kind == Star || _starLocked && active.Kind == StandaloneRipple &&
            continuous && time - _lastSeen <= 5000;
        _lastTracked = active;
        _lastSeen = time;
    }

    // 只比较本帧已通过验证的波纹。原图标优先，补识别星不能抢占异心的独立波纹。
    internal static MapTarget? SelectMiniTarget(IReadOnlyList<MapTarget> hits, double scale)
    {
        var original = hits.Where(t => !t.Supplemental && t.Kind != StandaloneRipple && t.Wave != null)
            .MaxBy(t => t.Wave!.Coverage);
        if (original != null) return original;

        var pulse = hits.FirstOrDefault(t => t.Kind == StandaloneRipple && t.Wave != null);
        // 补识别必须有自己的同心波纹。多颗候选都满足时保留独立环，不能靠覆盖率猜测目标。
        var candidates = hits.Where(t => t.Supplemental && t.Kind == Star && t.Wave != null &&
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
