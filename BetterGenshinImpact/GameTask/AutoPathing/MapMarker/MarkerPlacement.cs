using BetterGenshinImpact.GameTask.AutoTrackPath;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 区分可点击操作与需要重新定位的情况。
internal enum MarkerStep { Reuse, Create, CheckOverlap, TooClose, Obstructed, Outside, Unconfirmed, CoveredByPlayer }

// 在同一帧中判断是否复用，点击已有六角星时直接使用它的图标中心。
internal readonly record struct MarkerPlacement(MarkerStep Step, Point Pixel, double? Error = null, Point? Blocker = null)
{
    internal double FacingCorrection { get; init; }

    // 实测在 1080p 下离角色约 54 像素仍可能点中箭头下的锚点，先留出 60 像素。
    private const double ClearanceAt1080P = 60;
    // 把安全净距换算到当前帧。
    internal static double CenterClearance(int width) => ClearanceAt1080P * Math.Min(width / 1920d, 1);

    // 投影与屏幕中心的像素距离。
    internal static double CenterDistance(Point pixel, int width, int height) =>
        pixel.DistanceTo(new Point(width / 2, height / 2));

    // 拖图后按当前视口的两轴比例重投影角色，保留亚像素精度，避免临界净距向上取整。
    internal static double PlayerDistance(Point pixel, MarkerMovement movement, MarkerProjection grid, int width, int height)
    {
        if (movement.PlayerOrigin is not { } origin) return CenterDistance(pixel, width, height);
        var dx = grid.OffsetX - origin.X * grid.PixelsPerUnit - pixel.X;
        var dy = grid.OffsetY - origin.Y * grid.PixelsPerUnitY - pixel.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // 缩放读数越小地图越大。多留少量滚轮量化余量，实际能否点击仍按下一帧判断。
    internal static double ZoomForClearance(double zoom, double requestedZoom, double distance, int width, Point2d destination,
        bool moved = false)
    {
        if (requestedZoom <= 1)
            throw new InvalidOperationException($"标记导航拒绝路线，节点 {destination} 已尝试最大放大（实测缩放 {zoom:F2}），" +
                $"距离{(moved ? "角色" : "屏幕中心")}仅 {distance:F1} px，至少需要 {CenterClearance(width):F1} px。");
        var desiredDistance = (ClearanceAt1080P + 4) * Math.Min(width / 1920d, 1);
        return Math.Max(1, zoom * distance / desiredDistance);
    }

    // 判断能否复用、新建或需要放大，回读阶段禁止新建。
    public static MarkerPlacement Decide(Point2d destination, MarkerMovement movement, MarkerProjection grid,
        IReadOnlyList<MapTarget> targets, int width, int height, IReadOnlyCollection<Point>? starsBeforeCreation = null,
        bool sawLightStar = false)
    {
        bool verifying = starsBeforeCreation != null;
        double scale = Math.Min(width / 1920d, 1);
        var projected = grid.Project(destination);
        if (!CanClick(projected, width, height)) return new(MarkerStep.Outside, projected);
        if (!verifying && PlayerDistance(projected, movement, grid, width, height) < CenterClearance(width))
            return new(MarkerStep.TooClose, projected);

        // 补识别不能替换旧星，不能与遮挡物或另一颗近星混用。可区分的边角邻星仍走下方原有校验。
        var light = targets.FirstOrDefault(t => t.Supplemental);
        if (light != null && (!(light.Score >= .82) || light.Selected ||
            targets.Any(t => t != light && (t.Supplemental ||
                t.Kind != Star && Overlaps(t, new Point(light.X, light.Y), scale)))))
            return new(MarkerStep.Obstructed, projected);

        // 以地图追踪的图像坐标衡量误差，不用固定屏幕像素半径匹配旧星。
        double ErrorInMap(MapTarget star)
        {
            var dx = (grid.OffsetX - star.X) / grid.PixelsPerUnit - destination.X;
            var dy = (grid.OffsetY - star.Y) / grid.PixelsPerUnitY - destination.Y;
            return Math.Sqrt(dx * dx + dy * dy) * movement.ImageScale;
        }

        // 同视口下为模板中心漂移留出余量。旧星即使落在回读容差内也不能充当新星。
        bool WasPresent(MapTarget star) => starsBeforeCreation != null &&
            starsBeforeCreation.Any(p => p.DistanceTo(new Point(star.X, star.Y)) <= Math.Max(3 * scale, 1));

        var nearest = targets.Where(t => t.Kind == Star && !WasPresent(t)).MinBy(ErrorInMap);
        if (light != null && nearest != light)
            return new(MarkerStep.Unconfirmed, projected);
        if (nearest != null)
        {
            var distance = ErrorInMap(nearest);
            // 回读时只对新出现的星允许少量图标识别和投影取整误差。
            var tolerance = verifying
                ? Math.Max(movement.ArrivalDistance, 3 * scale / grid.PixelsPerUnit * movement.ImageScale)
                : movement.ArrivalDistance;
            // 方位点只需确认方向。普通旧星的测量偏差限于 2 世界单位和未取整投影的 3 px 内，
            // 仍须通过下方的角色净距和 2° 校验。补识别、保存后回读和移动节点沿用原精度。
            var icon = new Point(nearest.X, nearest.Y);
            bool facingReuse = !verifying && movement.FacingOnly && distance > tolerance &&
                !sawLightStar && !nearest.Supplemental && !nearest.Selected && nearest.Score >= .89 &&
                distance <= 2 * movement.ImageScale &&
                new Point2d(grid.OffsetX - destination.X * grid.PixelsPerUnit,
                    grid.OffsetY - destination.Y * grid.PixelsPerUnitY).DistanceTo(new Point2d(icon.X, icon.Y)) <= 3 * scale;
            if (distance <= tolerance || facingReuse)
            {
                if (!CanClick(icon, width, height)) return new(MarkerStep.Outside, icon);
                if (PlayerDistance(icon, movement, grid, width, height) < CenterClearance(width))
                    return new(MarkerStep.TooClose, icon);
                // 额外容差不能用于混选。沿用停止时的 48 px 邻星间距，其他地标也不能遮住投影或星心。
                if (facingReuse && targets.Any(t => t != nearest && (t.Kind == Star
                        ? icon.DistanceTo(new Point(t.X, t.Y)) <= 48 * scale
                        : Overlaps(t, icon, scale) || Overlaps(t, projected, scale))))
                    return new(MarkerStep.Obstructed, icon);
                // 原有近星丢失时不能仅靠位置变化认定新星，必须还能在另一处找到它。
                if (starsBeforeCreation != null && starsBeforeCreation.Any(old =>
                        Math.Abs(old.X - icon.X) < 18 * scale + nearest.Width / 2d &&
                        Math.Abs(old.Y - icon.Y) < 20 * scale + nearest.Height / 2d &&
                        !targets.Any(t => t.Kind == Star && t != nearest &&
                            old.DistanceTo(new Point(t.X, t.Y)) <= Math.Max(3 * scale, 1))))
                    return new(MarkerStep.Unconfirmed, icon);

                // 点击已有星只需保证中心可区分。两个图标仅边角重叠时，允许后续节点再次复用。
                foreach (var other in targets.Where(t => t.Kind == Star && t != nearest && Overlaps(t, icon, scale)))
                {
                    // 回读时邻星必须有创建前的证据，出现多个新候选则不能确认身份。
                    if (verifying && !WasPresent(other)) return new(MarkerStep.Obstructed, icon);
                    if (BlocksStarClick(other, icon, scale))
                        return new(MarkerStep.Obstructed, icon);
                }
                var reuse = new MarkerPlacement(MarkerStep.Reuse, icon, distance);
                if (!movement.FacingOnly) return reuse;

                // 按两轴实际比例还原世界坐标，用未取整的节点方向校正关图后的星标方向。
                var origin = movement.PlayerOrigin ?? grid.WorldCenter(width, height);
                var starWorld = new Point2d((grid.OffsetX - icon.X) / grid.PixelsPerUnit,
                    (grid.OffsetY - icon.Y) / grid.PixelsPerUnitY);
                double Bearing(Point2d p) => Math.Atan2(origin.Y - p.Y, origin.X - p.X);
                double correction = Math.IEEERemainder((Bearing(destination) - Bearing(starWorld)) * 180 / Math.PI, 360);
                if (origin == destination || origin == starWorld || !double.IsFinite(correction) ||
                    Math.Abs(correction) > MarkerMovement.FacingTolerance)
                {
                    // 回读可等下一帧，旧星方向不符则直接拒绝，不能转为新建或清理。
                    if (verifying) return new(MarkerStep.Unconfirmed, icon);
                    throw new InvalidOperationException("标记导航无法确认旧星与方位点的方向误差在 2° 内，停止追踪。");
                }
                return reuse with { FacingCorrection = correction };
            }
        }

        // 确认新建结果时只允许选中目标，不能因图标迟到再次点击空白处。
        if (verifying) return new(MarkerStep.Unconfirmed, projected, nearest == null ? null : ErrorInMap(nearest));

        // 未达到复用精度的补识别只能等待放大或停止，不能进入旧星清理流程。
        if (light != null || sawLightStar) return new(MarkerStep.Obstructed, projected);

        // 实测 1080p 下星标中心比点击位置左偏 2、下偏 1 像素，仅新建时反向补偿。
        var click = new Point(projected.X + (int)Math.Round(2 * scale, MidpointRounding.AwayFromZero),
            projected.Y - (int)Math.Round(scale, MidpointRounding.AwayFromZero));
        if (!CanClick(click, width, height)) return new(MarkerStep.Outside, click);
        if (PlayerDistance(click, movement, grid, width, height) < CenterClearance(width))
            return new(MarkerStep.TooClose, click);

        // 其他图标也挡住目标时，清星并不能解决问题。
        if (targets.Any(t => t.Kind is Statue or Waypoint && Overlaps(t, projected, scale)))
            return new(MarkerStep.Obstructed, projected);
        // 外接框重叠只要求放大。始终点补偿后的新建位置，不能点旧星中心来证明遮挡。
        var nearby = targets.Where(t => t.Kind == Star && Overlaps(t, projected, scale)).Take(2).ToArray();
        if (nearby.Length == 0) return new(MarkerStep.Create, click);
        if (nearby.Length != 1) return new(MarkerStep.Obstructed, click);

        var star = nearby[0];
        var iconCenter = new Point(star.X, star.Y);
        if (targets.Any(t => t != star && t.Kind == Star && Overlaps(t, iconCenter, scale)))
            return new(MarkerStep.Obstructed, click);
        return new(MarkerStep.CheckOverlap, click, ErrorInMap(star), iconCenter);
    }

    // 最大放大后，独立配对必须与原判断一致。无法确认时至多允许新建，禁止进入管理。
    internal static (MarkerPlacement Choice, MarkerProjection Grid) Recheck(Point2d destination,
        MarkerMovement movement, MarkerProjection original, MarkerPlacement initial, IReadOnlyList<MapTarget> targets,
        int width, int height, TpTask.MapProjectionTransform transform, double residual)
    {
        var (x, y) = transform.Apply(original.OffsetX, original.OffsetY);
        var grid = new MarkerProjection(x, y, original.PixelsPerUnit * transform.ScaleX,
            original.PixelsPerUnitY * transform.ScaleY);
        if (!double.IsFinite(x) || !double.IsFinite(y) || transform.ScaleX is not (>= .95 and <= 1.05) ||
            transform.ScaleY is not (>= .95 and <= 1.05))
            throw new InvalidOperationException("地标校准比例异常，停止标点。");

        var result = Decide(destination, movement, grid, targets, width, height);
        if (result.Step != MarkerStep.CheckOverlap) return (result, grid);

        // 只有原投影和修正投影都确定命中同一颗未选中的旧星，才允许进一步核实详情。
        if (initial.Step == MarkerStep.CheckOverlap && initial.Blocker is Point center &&
            center == result.Blocker && double.IsFinite(residual) && residual >= 0)
        {
            var star = targets.Single(t => t.Kind == Star && t.X == center.X && t.Y == center.Y);
            // 一像素覆盖点击取整及模板中心量化，另计最差地标配对误差。
            var margin = residual + 1;
            if (!star.Selected && Safe(initial, original) && Safe(result, grid)) return (result, grid);

            bool Safe(MarkerPlacement plan, MarkerProjection projection)
            {
                var projected = projection.Project(destination);
                var minScale = Math.Min(projection.PixelsPerUnit, projection.PixelsPerUnitY);
                return plan.Error > movement.ArrivalDistance + margin * movement.ImageScale / minScale &&
                       Inside(projected) && Inside(plan.Pixel) &&
                       PlayerDistance(plan.Pixel, movement, projection, width, height) >= CenterClearance(width) + margin &&
                       PlayerDistance(projected, movement, projection, width, height) >= CenterClearance(width) + margin;
            }

            bool Inside(Point pixel) =>
                Math.Abs(pixel.X - center.X) + margin < star.Width / 2d &&
                Math.Abs(pixel.Y - center.Y) + margin < star.Height / 2d;
        }

        return (new MarkerPlacement(MarkerStep.Create, result.Pixel), grid);
    }

    // 复用和停止追踪都要避开邻星的点击半径，另留 3 像素的定位余量。
    internal static bool BlocksStarClick(MapTarget other, Point pixel, double scale)
    {
        var radius = Math.Sqrt(other.Width * other.Width + other.Height * other.Height) / 2d;
        return pixel.DistanceTo(new Point(other.X, other.Y)) <= radius + 3 * scale;
    }

    // 计入待创建星标尺寸判断点击区域是否冲突。
    private static bool Overlaps(MapTarget target, Point pixel, double scale) =>
        Math.Abs(target.X - pixel.X) < 18 * scale + target.Width / 2d &&
        Math.Abs(target.Y - pixel.Y) < 20 * scale + target.Height / 2d;

    // 避开左上角面板、滑块及地图边缘。
    internal static bool CanClick(Point pixel, int width, int height)
    {
        double scale = Math.Min(width / 1920d, 1);
        return pixel.X > 105 * scale && pixel.X < width - 100 * scale &&
               pixel.Y > 110 * scale && pixel.Y < height - 140 * scale &&
               (pixel.X > 400 * scale || pixel.Y > 435 * scale);
    }
}
