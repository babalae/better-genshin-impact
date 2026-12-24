using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GuideRoute.Routes;

/// <summary>
/// 一个视频的路线，不可变。按视频时间保存，来回拖动进度条不影响已有结果
/// </summary>
/// <param name="VideoId">视频标识，由页面脚本给出</param>
/// <param name="Samples">按视频时间排列的全部样本，包括定位失败的</param>
/// <param name="Segments">整理后的路段</param>
/// <param name="Spots">还不足以形成路线的位置，按时间排列</param>
public sealed record VideoRoute(
    string? VideoId,
    IReadOnlyList<RouteSample> Samples,
    IReadOnlyList<RouteSegment> Segments,
    IReadOnlyList<RouteSpot> Spots)
{
    /// <summary>样本间隔超过多少秒算作还没识别到那里</summary>
    private const double CoverageGapSeconds = 3;

    /// <summary>离识别到的时间多少秒以内，人物仍算在那个位置附近</summary>
    private const double KnownSeconds = 3;

    /// <summary>
    /// 没有路线
    /// </summary>
    public static VideoRoute Empty { get; } = new(null, [], [], []);

    /// <summary>
    /// 由样本生成路线
    /// </summary>
    public static VideoRoute Create(string videoId, IEnumerable<RouteSample> samples)
    {
        var ordered = samples.OrderBy(sample => sample.Time).ToList();
        var (segments, spots) = VideoRouteBuilder.Build(ordered);
        return new VideoRoute(videoId, ordered, segments, spots);
    }

    /// <summary>
    /// 视频中的人物在某个时间的位置，包括还不足以形成路线的位置。超出已识别范围时返回 null
    /// </summary>
    public RoutePosition? PositionAt(double time)
    {
        var spot = Spots.FirstOrDefault(spot => spot.EndTime > time);
        var segment = Segments.FirstOrDefault(segment => segment.EndTime >= time);
        return spot != null && (segment == null || spot.Time < segment.StartTime)
            ? spot.Position
            : RouteMath.PositionAt(Segments, time);
    }

    /// <summary>
    /// 视频中的人物在某个时间确实所在的位置。与 <see cref="PositionAt"/> 不同，
    /// 落在两段路线之间（传送、长时间识别失败）时返回 null，不会给出还没走到的下一段起点
    /// </summary>
    public RoutePosition? KnownPositionAt(double time)
    {
        var segment = Segments.FirstOrDefault(segment => segment.EndTime >= time);
        if (segment?.StartTime <= time)
        {
            return RouteMath.PositionAt(Segments, time);
        }

        return Spots.FirstOrDefault(spot => Math.Abs(spot.Time - time) <= KnownSeconds)?.Position
               ?? (segment?.StartTime - time <= KnownSeconds ? RouteMath.PositionAt(Segments, time) : null);
    }

    /// <summary>
    /// 从某个时间开始连续识别到的样本，中间没有未处理的部分
    /// </summary>
    public IReadOnlyList<RouteSample> SamplesFrom(double time)
    {
        var result = new List<RouteSample>();
        var last = time;
        foreach (var sample in Samples)
        {
            if (sample.Time < time)
            {
                continue;
            }

            if (sample.Time - last > CoverageGapSeconds)
            {
                break;
            }

            result.Add(sample);
            last = sample.Time;
        }

        return result;
    }
}
