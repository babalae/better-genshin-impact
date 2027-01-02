using BetterGenshinImpact.GameTask.AutoTrackPath;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 区分可点击操作与需要重新定位的情况。
internal enum MarkerStep { Reuse, Create, CheckOverlap, TooClose, Obstructed, Outside, Unconfirmed, CoveredByPlayer }

// 在同一帧中判断是否复用，点击已有牛头时直接使用它的图标中心。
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

    // 1080p 下搜索圆直径为三个牛头，边缘还要留出最大选中模板的半宽。
    internal const int SearchRadius = 57;
    private const int TemplatePadding = 35;

    // 拖图触发和结束共用同一安全范围，避免把贴边的追踪提示当成地图上的牛头。
    internal static bool CanSearch(Point point, int width, int height)
    {
        var scale = Math.Min(width / 1920d, 1);
        // 越界提示中心距左右边 144、上下边至多 121，暗底半径约 38，另留 4 px 取整余量。
        var pad = (SearchRadius + TemplatePadding) * scale;
        var horizontal = 186 * scale + pad;
        var vertical = 163 * scale + pad;
        return point.X > horizontal && point.X < width - horizontal &&
               point.Y > vertical && point.Y < height - vertical &&
               (point.X > 400 * scale + pad || point.Y > 435 * scale + pad);
    }

    // 判断能否复用、新建或需要放大，回读阶段禁止新建。
    public static MarkerPlacement Decide(Point2d destination, MarkerMovement movement, MarkerProjection grid,
        IReadOnlyList<MapTarget> targets, int width, int height, IReadOnlyCollection<Point>? bullsBeforeCreation = null,
        bool sawLightBull = false)
    {
        bool verifying = bullsBeforeCreation != null;
        double scale = Math.Min(width / 1920d, 1);
        var projected = grid.Project(destination);
        if (PlayerDistance(projected, movement, grid, width, height) < CenterClearance(width))
            return new(MarkerStep.TooClose, projected);
        if (!CanSearch(projected, width, height)) return new(MarkerStep.Outside, projected);

        var nearby = targets.Where(t => t.Kind == Bull &&
            projected.DistanceTo(new Point(t.X, t.Y)) <= SearchRadius * scale).ToArray();
        var light = nearby.FirstOrDefault(t => t.Supplemental);
        if (light != null && (nearby.Length != 1 || !(light.Score >= .82) || light.Selected ||
            targets.Any(t => t.Kind != Bull && Overlaps(t, new Point(light.X, light.Y), scale))))
            return new(MarkerStep.Obstructed, projected);

        // 以地图追踪的图像坐标衡量误差，不用固定屏幕像素半径匹配旧牛头。
        double ErrorInMap(MapTarget bull)
        {
            var dx = (grid.OffsetX - bull.X) / grid.PixelsPerUnit - destination.X;
            var dy = (grid.OffsetY - bull.Y) / grid.PixelsPerUnitY - destination.Y;
            return Math.Sqrt(dx * dx + dy * dy) * movement.ImageScale;
        }

        var nearest = nearby.Length == 1 ? nearby[0] : null;
        if (nearest != null)
        {
            var distance = ErrorInMap(nearest);
            if (bullsBeforeCreation != null && bullsBeforeCreation.Any(old =>
                    old.DistanceTo(new Point(nearest.X, nearest.Y)) <= 36 * scale)) return new(MarkerStep.Unconfirmed, projected);
            // 回读时只对新出现的牛头允许少量图标识别和投影取整误差。
            var tolerance = verifying
                ? Math.Max(movement.ArrivalDistance, 3 * scale / grid.PixelsPerUnit * movement.ImageScale)
                : movement.ArrivalDistance;
            // 方位点只需确认方向。普通旧牛头的测量偏差限于 2 世界单位和未取整投影的 3 px 内，
            // 仍须通过下方的角色净距和 2° 校验。补识别、保存后回读和移动节点沿用原精度。
            var icon = new Point(nearest.X, nearest.Y);
            bool facingReuse = !verifying && movement.FacingOnly && distance > tolerance &&
                !sawLightBull && !nearest.Supplemental && !nearest.Selected && nearest.Score >= .89 &&
                distance <= 2 * movement.ImageScale &&
                new Point2d(grid.OffsetX - destination.X * grid.PixelsPerUnit,
                    grid.OffsetY - destination.Y * grid.PixelsPerUnitY).DistanceTo(new Point2d(icon.X, icon.Y)) <= 3 * scale;
            if (distance <= tolerance || facingReuse)
            {
                if (!CanClick(icon, width, height)) return new(MarkerStep.Outside, icon);
                if (PlayerDistance(icon, movement, grid, width, height) < CenterClearance(width))
                    return new(MarkerStep.TooClose, icon);
                // 额外容差不能用于混选。沿用停止时的 48 px 安全间距，其他地标也不能遮住投影或图标中心。
                if (facingReuse && targets.Any(t => t != nearest && (t.Kind == Bull
                        ? icon.DistanceTo(new Point(t.X, t.Y)) <= 48 * scale
                        : Overlaps(t, icon, scale) || Overlaps(t, projected, scale))))
                    return new(MarkerStep.Obstructed, icon);
                var reuse = new MarkerPlacement(MarkerStep.Reuse, icon, distance);
                if (!movement.FacingOnly) return reuse;

                // 按两轴实际比例还原世界坐标，用未取整的节点方向校正关图后的牛头标记方向。
                var origin = movement.PlayerOrigin ?? grid.WorldCenter(width, height);
                var bullWorld = grid.Unproject(icon);
                double Bearing(Point2d p) => Math.Atan2(origin.Y - p.Y, origin.X - p.X);
                double correction = Math.IEEERemainder((Bearing(destination) - Bearing(bullWorld)) * 180 / Math.PI, 360);
                if (origin == destination || origin == bullWorld || !double.IsFinite(correction) ||
                    Math.Abs(correction) > MarkerMovement.FacingTolerance)
                {
                    // 回读可等下一帧，旧牛头方向不符则直接拒绝，不能转为新建或清理。
                    if (verifying) return new(MarkerStep.Unconfirmed, icon);
                    throw new InvalidOperationException("标记导航无法确认旧牛头与方位点的方向误差在 2° 内，停止追踪。");
                }
                return reuse with { FacingCorrection = correction };
            }
        }

        // 确认新建结果时只允许选中目标，不能因图标迟到再次点击空白处。
        if (verifying) return new(MarkerStep.Unconfirmed, projected, nearest == null ? null : ErrorInMap(nearest));

        // 未达到复用精度的补识别只能等待放大或停止，不能进入旧牛头清理流程。
        if (light != null || sawLightBull) return new(MarkerStep.Obstructed, projected);

        // 其他图标也挡住目标时，清理牛头也无法解除遮挡。
        if (targets.Any(t => t.Kind is Statue or Waypoint && Overlaps(t, projected, scale)))
            return new(MarkerStep.Obstructed, projected);
        if (nearby.Length == 0)
        {
            // 沿用 1080p 新建标记的点击补偿，保存后以实际识别到的中心为准。
            var click = new Point(projected.X + (int)Math.Round(2 * scale, MidpointRounding.AwayFromZero),
                projected.Y - (int)Math.Round(scale, MidpointRounding.AwayFromZero));
            return PlayerDistance(click, movement, grid, width, height) < CenterClearance(width)
                ? new(MarkerStep.TooClose, click) : new(MarkerStep.Create, click);
        }

        // 管理入口必须是实际牛头，优先选择远离角色、未选中的图标。
        var blocker = nearby.Where(t => !t.Selected)
            .MaxBy(t => PlayerDistance(new Point(t.X, t.Y), movement, grid, width, height));
        if (blocker == null) return new(MarkerStep.Obstructed, projected);
        var center = new Point(blocker.X, blocker.Y);
        if (PlayerDistance(center, movement, grid, width, height) < CenterClearance(width))
            return new(MarkerStep.TooClose, center);
        return new(MarkerStep.CheckOverlap, center, ErrorInMap(blocker), center);
    }

    // 独立配对必须与原判断一致，校准改变候选时禁止清理。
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
        if (result.Step == MarkerStep.Reuse) return (result, grid);
        if (initial.Step == MarkerStep.CheckOverlap && result.Step == MarkerStep.CheckOverlap &&
            initial.Pixel == result.Pixel && double.IsFinite(residual) && residual >= 0 &&
            PlayerDistance(result.Pixel, movement, grid, width, height) >= CenterClearance(width) + residual + 1 &&
            PlayerDistance(grid.Project(destination), movement, grid, width, height) >= CenterClearance(width) + residual + 1)
            return (result, grid);
        return (new MarkerPlacement(MarkerStep.Unconfirmed, result.Pixel), grid);
    }

    // 停止追踪要避开相邻牛头的点击范围，另留 3 像素的定位余量。
    internal static bool BlocksBullClick(MapTarget other, Point pixel, double scale)
    {
        var radius = Math.Sqrt(other.Width * other.Width + other.Height * other.Height) / 2d;
        return pixel.DistanceTo(new Point(other.X, other.Y)) <= radius + 3 * scale;
    }

    // 计入待创建牛头标记尺寸判断点击区域是否冲突。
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
