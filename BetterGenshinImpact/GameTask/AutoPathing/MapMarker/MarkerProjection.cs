using OpenCvSharp;
using System;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 大地图世界坐标向左、向上递增。以视口的浮点中心建立投影，只在实际点击时取整。
internal readonly record struct MarkerProjection(double OffsetX, double OffsetY, double PixelsPerUnit, double PixelsPerUnitY)
{
    private const double MaxScale = 2.6;
    private const double AxisTolerance = .03;

    // 只提前拦截明显过近的点。按较大轴的比例上界估算，额外留出小地图定位、
    // 世界范围取整和屏幕投影误差。临界点仍由开图后的实际投影判定。
    internal static bool ClearlyTooClose(Point2f? observation, Point2d destination, int width, TimeSpan age)
    {
        if (width <= 0 || age.TotalMilliseconds is < 0 or > 300 ||
            observation is not Point2f position || position == default) return false;
        var distance = new Point2d(position.X, position.Y).DistanceTo(destination);
        var upperScale = MaxScale / (1 - AxisTolerance) * Math.Min(width / 1920d, 1);
        return (distance + 4) * upperScale + 3 < MarkerPlacement.CenterClearance(width);
    }

    // 范围已经由当前地图转换至世界坐标，独立地图不可再套用提瓦特图层倍率。
    internal static MarkerProjection? FromView(Rect world, int width, int height, double zoom)
    {
        if (width <= 0 || height <= 0 || world.Width <= 0 || world.Height <= 0 ||
            !double.IsFinite(zoom) || zoom is < .95 or > 6.05) return null;
        double sx = (double)width / world.Width, sy = (double)height / world.Height;
        // 排除畸变、异常比例。滑块行程因地图而异，不用拖图配置推算实际像素比例。
        var scale = sx / Math.Min(width / 1920d, 1);
        if (Math.Abs(sx / sy - 1) > AxisTolerance || scale is < .2 or > MaxScale ||
            zoom <= 1.05 && scale < 2.1) return null;
        return new MarkerProjection(width + world.X * sx, height + world.Y * sy, sx, sy);
    }

    // 当前中心用于缩放前后和连续帧的视口一致性校验。
    internal Point2d WorldCenter(int width, int height) =>
        new((OffsetX - width / 2d) / PixelsPerUnit, (OffsetY - height / 2d) / PixelsPerUnitY);

    // 每个标记按发现它的那一帧反算，避免视口平移后沿用旧像素。
    internal Point2d Unproject(Point pixel) =>
        new((OffsetX - pixel.X) / PixelsPerUnit, (OffsetY - pixel.Y) / PixelsPerUnitY);

    // 世界坐标到当前截图像素。
    internal Point Project(Point2d point) => new((int)Math.Round(OffsetX - point.X * PixelsPerUnit),
        (int)Math.Round(OffsetY - point.Y * PixelsPerUnitY));
}
