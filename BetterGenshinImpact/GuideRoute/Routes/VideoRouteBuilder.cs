using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GuideRoute.Routes;

/// <summary>
/// 把定位样本整理成路段：剔除误识别，在传送、剪辑和换地图处断开，合并停留点（见 Docs/design/guide-route.md 第 8 节）。
/// 纯函数，每次收到新样本后全部重算
/// </summary>
public static class VideoRouteBuilder
{
    /// <summary>连续识别时允许的最大移动速度（游戏单位/秒），给快进剪辑留出余量</summary>
    private const double MaxSpeed = 50;

    /// <summary>
    /// 中间有一段没识别到时允许的最大速度。传送要先打开大地图，也会出现空缺，因此按正常跑动的速度判断
    /// </summary>
    private const double MaxGapSpeed = 15;

    /// <summary>两个样本间隔超过多少秒算作空缺</summary>
    private const double GapSeconds = 2;

    /// <summary>空缺超过多少秒时断开</summary>
    private const double MaxGapSeconds = 30;

    /// <summary>距离判断的余量（游戏单位），容纳定位误差</summary>
    private const double DistanceTolerance = 5;

    /// <summary>移动不超过多少游戏单位算作停留</summary>
    private const double DwellDistance = 5;

    /// <summary>形成路段至少需要的样本数。少于它时无法确认，只标出位置</summary>
    private const int MinRunSamples = 3;

    /// <summary>
    /// 整理出路段，以及还不足以形成路线的位置
    /// </summary>
    /// <param name="samples">按视频时间排列的样本，包括定位失败的</param>
    public static (IReadOnlyList<RouteSegment> Segments, IReadOnlyList<RouteSpot> Spots) Build(IEnumerable<RouteSample> samples)
    {
        var located = samples.Where(sample => sample.Position != null).ToList();
        RemoveSpikes(located);

        // 在连不上的地方切开，去掉过短的，再把因此断开的两侧接回来
        var runs = Split(located);
        var segments = Merge(runs.Where(run => run.Count >= MinRunSamples)).Select(CreateSegment).ToList();

        // 过短的如果夹在一条路段中间，是误识别；其余的只标出位置
        var spots = runs
            .Where(run => run.Count < MinRunSamples
                          && !segments.Any(segment => segment.StartTime < run[0].Time && segment.EndTime > run[^1].Time))
            .SelectMany(run => CreateSpots(run, located))
            .ToList();
        return (segments, spots);
    }

    /// <summary>
    /// 把过短的一组样本变成单独的位置。时间紧挨着的只留最后一个，避免标记叠在一起
    /// </summary>
    private static IEnumerable<RouteSpot> CreateSpots(List<RouteSample> run, List<RouteSample> located)
    {
        for (var i = 0; i < run.Count; i++)
        {
            if (i + 1 < run.Count && run[i + 1].Time - run[i].Time <= GapSeconds)
            {
                continue;
            }

            var time = run[i].Time;
            var next = located.FirstOrDefault(sample => sample.Time > time)?.Time ?? double.PositiveInfinity;
            yield return new RouteSpot(time, Math.Min(next, time + MaxGapSeconds), run[i].Position!.Value);
        }
    }

    /// <summary>
    /// 去掉单个跳点：与前后都连不上，而前后彼此能连上
    /// </summary>
    private static void RemoveSpikes(List<RouteSample> samples)
    {
        for (var i = samples.Count - 2; i > 0; i--)
        {
            if (!CanConnect(samples[i - 1], samples[i]) && !CanConnect(samples[i], samples[i + 1])
                                                       && CanConnect(samples[i - 1], samples[i + 1]))
            {
                samples.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 在连不上的样本之间切开
    /// </summary>
    private static List<List<RouteSample>> Split(List<RouteSample> samples)
    {
        var runs = new List<List<RouteSample>>();
        foreach (var sample in samples)
        {
            if (runs.Count == 0 || !CanConnect(runs[^1][^1], sample))
            {
                runs.Add([]);
            }

            runs[^1].Add(sample);
        }

        return runs;
    }

    /// <summary>
    /// 合并首尾能连上的相邻路段
    /// </summary>
    private static List<List<RouteSample>> Merge(IEnumerable<List<RouteSample>> runs)
    {
        var merged = new List<List<RouteSample>>();
        foreach (var run in runs)
        {
            if (merged.Count > 0 && CanConnect(merged[^1][^1], run[0]))
            {
                merged[^1].AddRange(run);
            }
            else
            {
                merged.Add(run);
            }
        }

        return merged;
    }

    /// <summary>
    /// 两个相邻样本能否属于同一路段
    /// </summary>
    private static bool CanConnect(RouteSample a, RouteSample b)
    {
        var from = a.Position!.Value;
        var to = b.Position!.Value;
        var seconds = b.Time - a.Time;
        if (from.MapType != to.MapType || seconds > MaxGapSeconds)
        {
            return false;
        }

        var speed = seconds > GapSeconds ? MaxGapSpeed : MaxSpeed;
        return RouteMath.Distance(from.MapType, from.Point, to.Point) <= speed * seconds + DistanceTolerance;
    }

    /// <summary>
    /// 合并停留的样本，生成路段
    /// </summary>
    private static RouteSegment CreateSegment(List<RouteSample> run)
    {
        var mapType = run[0].Position!.Value.MapType;
        var points = new List<RoutePoint>();
        var previousTime = run[0].Time;
        foreach (var sample in run)
        {
            var position = sample.Position!.Value.Point;
            if (points.Count > 0 && RouteMath.Distance(mapType, points[^1].Position, position) <= DwellDistance)
            {
                points[^1] = points[^1] with { EndTime = sample.Time };
            }
            else
            {
                points.Add(new RoutePoint(sample.Time, sample.Time, position, sample.Time - previousTime > GapSeconds));
            }

            previousTime = sample.Time;
        }

        return new RouteSegment(mapType, points);
    }
}
