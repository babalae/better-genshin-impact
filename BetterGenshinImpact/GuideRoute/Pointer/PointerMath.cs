using System;
using System.Windows;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 屏幕指引的角度和位置计算。角度都以向右为 0、顺时针为正，与小地图识别出的镜头朝向一致
/// </summary>
public static class PointerMath
{
    /// <summary>椭圆的横向半径占画面宽度的比例，避开小地图和队伍列表</summary>
    private const double RadiusXRatio = 0.33;

    /// <summary>椭圆的纵向半径占画面高度的比例，避开血条和技能图标</summary>
    private const double RadiusYRatio = 0.36;

    /// <summary>
    /// 位移的方向（度）
    /// </summary>
    /// <param name="offset">位移，y 轴向下</param>
    public static double GetBearing(Vector offset) => Math.Atan2(offset.Y, offset.X) * 180 / Math.PI;

    /// <summary>
    /// 换算到 -180（不含）到 180（含）之间
    /// </summary>
    public static double Normalize(double degrees)
    {
        var angle = degrees % 360;
        return angle switch
        {
            > 180 => angle - 360,
            <= -180 => angle + 360,
            _ => angle,
        };
    }

    /// <summary>
    /// 目标相对镜头的转角：0 为正前方，正数在右边，±180 为身后
    /// </summary>
    /// <param name="bearing">目标方向（度）</param>
    /// <param name="camera">镜头朝向（度）</param>
    public static double GetTurn(double bearing, double camera) => Normalize(bearing - camera);

    /// <summary>
    /// 标识在画面中的位置：从画面中心沿转角方向射出，与椭圆的交点。正前方在正上方
    /// </summary>
    /// <param name="size">画面大小</param>
    /// <param name="turn">转角（度）</param>
    public static Point GetPosition(Size size, double turn)
    {
        var radians = turn * Math.PI / 180;
        var direction = new Vector(Math.Sin(radians), -Math.Cos(radians));
        var (x, y) = (direction.X / (size.Width * RadiusXRatio), direction.Y / (size.Height * RadiusYRatio));
        return new Point(size.Width / 2, size.Height / 2) + direction / Math.Sqrt(x * x + y * y);
    }
}
