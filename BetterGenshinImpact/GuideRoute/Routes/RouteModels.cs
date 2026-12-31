using System;
using System.Collections.Generic;
using System.Windows;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.GuideRoute.Routes;

/// <summary>
/// 地图上的一个位置
/// </summary>
/// <param name="MapType">所属地图</param>
/// <param name="Point">该地图的底图坐标，与遮罩视口一致（提瓦特为 2048 级，其他地图为 1024 级）</param>
public readonly record struct RoutePosition(MapTypes MapType, Point Point);

/// <summary>
/// 一帧视频画面的定位结果
/// </summary>
/// <param name="Time">视频时间（秒）</param>
/// <param name="Position">人物位置，定位失败时为 null</param>
/// <param name="HasMiniMap">画面中是否检测到小地图，用于区分失败原因</param>
public sealed record RouteSample(double Time, RoutePosition? Position, bool HasMiniMap = true);

/// <summary>
/// 路线上的一个点。人物停在原地时，一个点对应一段时间
/// </summary>
/// <param name="Time">到达时间（视频秒数）</param>
/// <param name="EndTime">离开时间，没有停留时与到达时间接近</param>
/// <param name="Position">底图坐标</param>
/// <param name="IsGap">与上一个点之间有一段没有识别到，用虚线连接</param>
public sealed record RoutePoint(double Time, double EndTime, Point Position, bool IsGap);

/// <summary>
/// 连续走过的一段路线。传送、剪辑或换地图后是新的一段
/// </summary>
/// <param name="MapType">所属地图</param>
/// <param name="Points">按时间排列的点，至少一个</param>
public sealed record RouteSegment(MapTypes MapType, IReadOnlyList<RoutePoint> Points)
{
    /// <summary>开始时间</summary>
    public double StartTime => Points[0].Time;

    /// <summary>结束时间</summary>
    public double EndTime => Points[^1].EndTime;

    /// <summary>人物一直停在原地，没有线可画</summary>
    public bool IsStanding => Points.Count == 1;
}

/// <summary>
/// 单独的一个位置：附近成功识别的画面太少，还不足以形成路线。只用于显示，不参与跟跑进度
/// </summary>
/// <param name="Time">识别到的时间（视频秒数）</param>
/// <param name="EndTime">有下一个结果的时间。之前没有更新的位置，人物视为仍在这里</param>
/// <param name="Position">位置</param>
public sealed record RouteSpot(double Time, double EndTime, RoutePosition Position);

/// <summary>
/// 路线上的距离和位置计算
/// </summary>
public static class RouteMath
{
    /// <summary>
    /// 每个游戏单位对应的底图像素数，与各地图的 MapImageScale 一致
    /// </summary>
    public static double PixelsPerUnit(MapTypes mapType) => mapType == MapTypes.Teyvat ? 2 : 1;

    /// <summary>
    /// 同一张地图上两点的距离，单位为游戏单位
    /// </summary>
    public static double Distance(MapTypes mapType, Point a, Point b) => (a - b).Length / PixelsPerUnit(mapType);

    /// <summary>
    /// 某个视频时间的位置。两段之间取后一段的起点，超出已识别范围时返回 null
    /// </summary>
    public static RoutePosition? PositionAt(IReadOnlyList<RouteSegment> segments, double time)
    {
        foreach (var segment in segments)
        {
            if (segment.EndTime < time)
            {
                continue;
            }

            return new RoutePosition(segment.MapType, PointAt(segment, time));
        }

        return null;
    }

    /// <summary>
    /// 路段内某个时间的位置，超出范围时取端点
    /// </summary>
    public static Point PointAt(RouteSegment segment, double time)
    {
        var points = segment.Points;
        for (var i = 0; i < points.Count; i++)
        {
            if (time <= points[i].EndTime)
            {
                if (i == 0 || time >= points[i].Time)
                {
                    return points[i].Position;
                }

                // 在两点之间：按时间插值
                var from = points[i - 1];
                var ratio = Math.Clamp((time - from.EndTime) / Math.Max(1e-6, points[i].Time - from.EndTime), 0, 1);
                return from.Position + (points[i].Position - from.Position) * ratio;
            }
        }

        return points[^1].Position;
    }
}
