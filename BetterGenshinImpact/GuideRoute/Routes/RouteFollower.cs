using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace BetterGenshinImpact.GuideRoute.Routes;

/// <summary>
/// 跟随状态
/// </summary>
public enum RouteFollowStatus
{
    /// <summary>还没走到路线上：刚开启或拖动进度条后</summary>
    NotJoined,

    /// <summary>正在沿路线走</summary>
    Following,

    /// <summary>离开了路线</summary>
    Off,

    /// <summary>走完了一段，下一段在别处，需要传送</summary>
    NextSegment,
}

/// <summary>
/// 跟随结果
/// </summary>
/// <param name="Status">跟随状态</param>
/// <param name="Progress">走到了路线的哪里，用视频时间表示</param>
/// <param name="Target">需要前往的位置，正在跟随时为 null</param>
public readonly record struct RouteFollowResult(RouteFollowStatus Status, double Progress, RoutePosition? Target);

/// <summary>
/// 根据玩家位置、路线和播放位置计算进度（见 Docs/design/guide-route.md 第 9 节）。
/// 不依赖界面和线程。进度只前进不后退，拖动进度条后由调用方 <see cref="Reset"/>
/// </summary>
public sealed class RouteFollower
{
    /// <summary>离路线多少游戏单位以内算在路线上</summary>
    private const double JoinDistance = 30;

    /// <summary>跟随时只在前方这段路程内找最近点，避免路线交叉或折返时跳到后面</summary>
    private const double LookAheadDistance = 80;

    /// <summary>还没就位时，从播放位置之前多少秒开始找</summary>
    private const double JoinLookBehindSeconds = 120;

    /// <summary>离开路线后，从进度之前多少秒开始找</summary>
    private const double RejoinLookBehindSeconds = 10;

    /// <summary>离开路线持续多少毫秒才算偏离</summary>
    private const long OffDelayMs = 3000;

    /// <summary>停留多少秒以上算作停留点（打怪、解谜、采集）</summary>
    private const double DwellSeconds = 2;

    /// <summary>离停留点或路段终点多少游戏单位以内算到达</summary>
    private const double ArriveDistance = 15;

    /// <summary>当前状态</summary>
    private RouteFollowStatus _status = RouteFollowStatus.NotJoined;

    /// <summary>当前进度，就位后有效</summary>
    private double _progress;

    /// <summary>开始离开路线的时刻（毫秒），在路线上时为 null</summary>
    private long? _offSince;

    /// <summary>
    /// 路线上离玩家最近的位置
    /// </summary>
    /// <param name="Time">视频时间</param>
    /// <param name="Distance">与玩家的距离（游戏单位）</param>
    private readonly record struct Hit(double Time, double Distance);

    /// <summary>
    /// 重新就位：拖动进度条、换视频后调用
    /// </summary>
    public void Reset()
    {
        _status = RouteFollowStatus.NotJoined;
        _offSince = null;
    }

    /// <summary>
    /// 更新进度
    /// </summary>
    /// <param name="segments">全部路段</param>
    /// <param name="playhead">播放位置（视频秒数）</param>
    /// <param name="player">玩家位置，识别不到时为 null，此时保持原状态</param>
    /// <param name="now">当前时刻（毫秒）</param>
    public RouteFollowResult Update(IReadOnlyList<RouteSegment> segments, double playhead, RoutePosition? player, long now)
    {
        if (player is { } position)
        {
            if (_status == RouteFollowStatus.Following)
            {
                Follow(segments, playhead, position, now);
            }
            else
            {
                Join(segments, playhead, position);
            }
        }

        var progress = _status == RouteFollowStatus.NotJoined ? playhead : _progress;
        return new RouteFollowResult(_status, progress,
            _status == RouteFollowStatus.Following ? null : RouteMath.PositionAt(segments, progress));
    }

    /// <summary>
    /// 不在路线上时，找玩家附近的路线。有多处时取时间上离播放位置（或离开时的进度）最近的
    /// </summary>
    private void Join(IReadOnlyList<RouteSegment> segments, double playhead, RoutePosition player)
    {
        var (anchor, from) = _status switch
        {
            RouteFollowStatus.NotJoined => (playhead, playhead - JoinLookBehindSeconds),
            RouteFollowStatus.Off => (_progress, _progress - RejoinLookBehindSeconds),
            _ => (_progress, _progress),
        };
        var hits = segments
            .Where(segment => segment.MapType == player.MapType && segment.EndTime >= from)
            .SelectMany(segment => FindPasses(segment, player.Point, from, double.PositiveInfinity))
            .ToList();
        if (hits.Count == 0)
        {
            return;
        }

        _progress = hits.MinBy(hit => Math.Abs(hit.Time - anchor)).Time;
        _status = RouteFollowStatus.Following;
        _offSince = null;
    }

    /// <summary>
    /// 沿路线前进：只在当前路段的前方一小段内找玩家的位置
    /// </summary>
    private void Follow(IReadOnlyList<RouteSegment> segments, double playhead, RoutePosition player, long now)
    {
        var index = 0;
        while (index < segments.Count && segments[index].EndTime < _progress)
        {
            index++;
        }

        if (index == segments.Count)
        {
            return;
        }

        var segment = segments[index];
        var hits = segment.MapType == player.MapType
            ? FindPasses(segment, player.Point, _progress, LookAheadDistance)
            : [];
        if (hits.Count == 0)
        {
            _offSince ??= now;
            if (now - _offSince >= OffDelayMs)
            {
                _status = RouteFollowStatus.Off;
            }

            return;
        }

        _offSince = null;
        var progress = hits[0].Time;

        // 停在作者停留的地方时，进度跟着视频走，不把作者打怪、解谜的时间算成落后
        var dwell = segment.Points.FirstOrDefault(point => point.EndTime - point.Time >= DwellSeconds
                                                           && point.EndTime >= _progress && point.Time <= progress + DwellSeconds
                                                           && IsNear(segment, point, player));
        if (dwell != null)
        {
            progress = Math.Clamp(playhead, dwell.Time, dwell.EndTime);
        }

        _progress = Math.Max(_progress, progress);

        // 走到终点且作者已经离开：指向下一段的起点
        var last = segment.Points[^1];
        var isFinished = IsNear(segment, last, player) && (last.EndTime - last.Time < DwellSeconds || playhead >= last.EndTime);
        if (isFinished && _progress >= last.Time - DwellSeconds && index + 1 < segments.Count)
        {
            _progress = segments[index + 1].StartTime;
            _status = RouteFollowStatus.NextSegment;
        }
    }

    /// <summary>
    /// 玩家是否到达某个点
    /// </summary>
    private static bool IsNear(RouteSegment segment, RoutePoint point, RoutePosition player) =>
        segment.MapType == player.MapType && RouteMath.Distance(segment.MapType, point.Position, player.Point) <= ArriveDistance;

    /// <summary>
    /// 找出路段经过玩家附近的每一次，返回每次离玩家最近的位置，按时间排列
    /// </summary>
    /// <param name="segment">路段</param>
    /// <param name="player">玩家位置</param>
    /// <param name="fromTime">从哪个时间开始找</param>
    /// <param name="maxLength">最多往后找多长的路程（游戏单位）</param>
    private static List<Hit> FindPasses(RouteSegment segment, Point player, double fromTime, double maxLength)
    {
        var hits = new List<Hit>();
        Hit? best = null;
        var length = 0d;
        for (var i = 0; i < segment.Points.Count && length <= maxLength; i++)
        {
            var point = segment.Points[i];
            if (point.EndTime < fromTime)
            {
                continue;
            }

            if (i > 0 && point.Time > fromTime)
            {
                // 上一个点到这个点的连线
                var previous = segment.Points[i - 1];
                length += RouteMath.Distance(segment.MapType, previous.Position, point.Position);
                Add(ProjectToEdge(segment, previous, point, player));
            }

            Add(new Hit(point.Time, RouteMath.Distance(segment.MapType, point.Position, player)));
        }

        if (best is { } remaining)
        {
            hits.Add(remaining);
        }

        return hits;

        // 连续在范围内的部分算作一次经过，离开范围后结束
        void Add(Hit hit)
        {
            if (hit.Distance > JoinDistance)
            {
                if (best is { } finished)
                {
                    hits.Add(finished);
                }

                best = null;
            }
            else if (best == null || hit.Distance < best.Value.Distance)
            {
                best = hit with { Time = Math.Max(hit.Time, fromTime) };
            }
        }
    }

    /// <summary>
    /// 玩家在两点连线上的最近位置
    /// </summary>
    private static Hit ProjectToEdge(RouteSegment segment, RoutePoint from, RoutePoint to, Point player)
    {
        var edge = to.Position - from.Position;
        var ratio = edge.LengthSquared > 0 ? Math.Clamp((player - from.Position) * edge / edge.LengthSquared, 0, 1) : 0;
        return new Hit(from.EndTime + (to.Time - from.EndTime) * ratio,
            RouteMath.Distance(segment.MapType, from.Position + edge * ratio, player));
    }
}
