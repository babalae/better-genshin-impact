using System.Windows;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GuideRoute.Routes;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>跟随进度的计算。使用渊下宫，底图 1 像素为 1 个游戏单位，路线速度为每秒 8 个单位。</summary>
public sealed class RouteFollowerTests
{
    private const MapTypes Map = MapTypes.Enkanomiya;

    private readonly RouteFollower _follower = new();

    /// <summary>按时间连接若干个点，中间每 0.5 秒插入一个。</summary>
    private static RouteSegment Path(params (double Time, double X, double Y)[] corners)
    {
        var points = new List<RoutePoint>();
        for (var i = 0; i < corners.Length; i++)
        {
            var (time, x, y) = corners[i];
            if (i > 0)
            {
                var (fromTime, fromX, fromY) = corners[i - 1];
                if (fromX == x && fromY == y)
                {
                    // 停留
                    points[^1] = points[^1] with { EndTime = time };
                    continue;
                }

                for (var t = fromTime + 0.5; t < time; t += 0.5)
                {
                    var ratio = (t - fromTime) / (time - fromTime);
                    points.Add(new RoutePoint(t, t, new Point(fromX + (x - fromX) * ratio, fromY + (y - fromY) * ratio), false));
                }
            }

            points.Add(new RoutePoint(time, time, new Point(x, y), false));
        }

        return new RouteSegment(Map, points);
    }

    private RouteFollowResult Update(RouteSegment[] segments, double playhead, double x, double y, long now = 0, MapTypes map = Map) =>
        _follower.Update(segments, playhead, new RoutePosition(map, new Point(x, y)), now);

    [Fact]
    public void NotNearRoute_PointsToPlayhead()
    {
        var result = Update([Path((0, 0, 0), (50, 400, 0))], 10, 0, 500);
        Assert.Equal(RouteFollowStatus.NotJoined, result.Status);
        Assert.Equal(10, result.Progress);
        Assert.Equal(80, result.Target!.Value.Point.X, 3);
    }

    /// <summary>从头播放，但玩家还在路线后段（上一次跟跑结束的地方）：不能把前面的路线当作走过。</summary>
    [Fact]
    public void Join_PlayerNearLaterRoute_DoesNotSkipAhead()
    {
        RouteSegment[] route = [Path((0, 0, 0), (75, 600, 0))];
        var result = Update(route, 0, 590, 5);
        Assert.Equal(RouteFollowStatus.NotJoined, result.Status);
        Assert.Equal(0, result.Walked);

        // 回到起点后正常跟随
        Assert.Equal(RouteFollowStatus.Following, Update(route, 10, 0, 3).Status);
        Assert.Equal(5, Update(route, 15, 40, 3).Progress, 1);
    }

    /// <summary>视频先播放、玩家很久以后才到起点：之前的路线仍是没走过的，到起点后从头跟随。</summary>
    [Fact]
    public void Join_PlayerArrivesLate_StartsFromBeginning()
    {
        RouteSegment[] route = [Path((0, 0, 0), (200, 1600, 0))];
        Update(route, 0, 0, 900);
        var waiting = Update(route, 130, 0, 900);
        Assert.Equal(0, waiting.Walked);
        Assert.Equal(130, waiting.Progress);
        Assert.Equal(1040, waiting.Target!.Value.Point.X, 1);

        var joined = Update(route, 130, 0, 3);
        Assert.Equal(RouteFollowStatus.Following, joined.Status);
        Assert.Equal(0, joined.Progress, 1);
        Assert.Equal(joined.Progress, joined.Walked);
    }

    /// <summary>进度跑到了后面，玩家回到前面重走时能够恢复。</summary>
    [Fact]
    public void Off_PlayerReturnsToEarlierRoute_GoesBack()
    {
        RouteSegment[] route = [Path((0, 0, 0), (75, 600, 0))];
        Assert.Equal(70, Update(route, 70, 560, 0).Progress, 1);
        Update(route, 70, 80, 0, 1000);
        Assert.Equal(RouteFollowStatus.Off, Update(route, 70, 80, 0, 4000).Status);
        var back = Update(route, 70, 80, 0, 4100);
        Assert.Equal(RouteFollowStatus.Following, back.Status);
        Assert.Equal(10, back.Progress, 1);
    }

    [Fact]
    public void Following_AdvancesWithPlayerNotVideo()
    {
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0))];
        Assert.Equal(5, Update(route, 0, 40, 5).Progress, 1);
        // 玩家走在视频前面
        Assert.Equal(10, Update(route, 1, 80, 5).Progress, 1);
        // 往回走时不后退
        var result = Update(route, 2, 60, 5);
        Assert.Equal(RouteFollowStatus.Following, result.Status);
        Assert.Equal(10, result.Progress, 1);
        Assert.Null(result.Target);
    }

    [Fact]
    public void Join_CrossingRoute_PicksPassNearestToPlayhead()
    {
        // 走出去再折返，两次经过 x=100
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0), (100, 0, 10))];
        Assert.InRange(Update(route, 15, 100, 5).Progress, 12, 13);
        _follower.Reset();
        Assert.InRange(Update(route, 85, 100, 5).Progress, 87, 88);
    }

    [Fact]
    public void Following_FoldedRoute_DoesNotJumpToReturnPath()
    {
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0), (100, 0, 10))];
        for (var x = 0; x <= 300; x += 10)
        {
            // 玩家更靠近折返的那条线，进度仍沿去程前进
            Assert.InRange(Update(route, 0, x, 8).Progress, x / 8d - 2, x / 8d + 2);
        }
    }

    [Fact]
    public void LeavingRoute_IsOffAfterDelayAndRejoinsAhead()
    {
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0))];
        Update(route, 0, 80, 0);
        Assert.Equal(RouteFollowStatus.Following, Update(route, 0, 80, 60, 1000).Status);
        Assert.Equal(RouteFollowStatus.Following, Update(route, 0, 80, 60, 3900).Status);
        var off = Update(route, 0, 80, 60, 4000);
        Assert.Equal(RouteFollowStatus.Off, off.Status);
        Assert.Equal(80, off.Target!.Value.Point.X, 1);

        // 抄近路在更远处回到路线
        var back = Update(route, 0, 320, 5, 5000);
        Assert.Equal(RouteFollowStatus.Following, back.Status);
        Assert.Equal(40, back.Progress, 1);
    }

    [Fact]
    public void PlayerUnknown_KeepsState()
    {
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0))];
        Update(route, 0, 80, 0);
        var result = _follower.Update(route, 30, null, 100000);
        Assert.Equal(RouteFollowStatus.Following, result.Status);
        Assert.Equal(10, result.Progress, 1);
    }

    [Fact]
    public void Dwell_ProgressFollowsVideoWhileStaying()
    {
        RouteSegment[] route = [Path((0, 0, 0), (10, 80, 0), (40, 80, 0), (60, 240, 0))];
        Update(route, 0, 70, 0);
        // 提前到达：等在停留的开始
        Assert.Equal(10, Update(route, 5, 82, 0).Progress, 1);
        Assert.Equal(25, Update(route, 25, 82, 0).Progress, 1);
        // 视频已经离开，玩家还在原地
        Assert.Equal(40, Update(route, 50, 82, 0).Progress, 1);
        // 玩家离开后按位置前进
        Assert.InRange(Update(route, 50, 160, 0).Progress, 49, 51);
    }

    [Fact]
    public void SegmentEnd_PointsToNextSegment()
    {
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0)), Path((60, 2000, 2000), (90, 2240, 2000))];
        Update(route, 45, 350, 0);
        var end = Update(route, 50, 395, 0);
        Assert.Equal(RouteFollowStatus.NextSegment, end.Status);
        Assert.Equal(new Point(2000, 2000), end.Target!.Value.Point);

        // 传送到下一段的起点附近后继续跟随
        var next = Update(route, 62, 2005, 2000);
        Assert.Equal(RouteFollowStatus.Following, next.Status);
        Assert.InRange(next.Progress, 60, 61);
    }

    /// <summary>走到一段的终点还没传送，更后面的路线又经过这里：仍然指向下一段，不能跳过它。</summary>
    [Fact]
    public void SegmentEnd_LaterSegmentPassesHere_StillPointsToNextSegment()
    {
        RouteSegment[] route =
        [
            Path((0, 0, 0), (30, 240, 0)), Path((35, 5000, 5000), (55, 5160, 5000)), Path((60, 240, 60), (75, 240, 10)),
        ];
        Update(route, 25, 200, 0);
        Assert.Equal(RouteFollowStatus.NextSegment, Update(route, 30, 238, 0).Status);
        var waiting = Update(route, 30, 238, 0);
        Assert.Equal(RouteFollowStatus.NextSegment, waiting.Status);
        Assert.Equal(35, waiting.Progress);

        Assert.InRange(Update(route, 40, 5010, 5000).Progress, 35, 37);
    }

    [Fact]
    public void LastKnownPoint_StaysFollowingUntilRouteGrows()
    {
        RouteSegment[] known = [Path((0, 0, 0), (10, 80, 0))];
        Update(known, 0, 75, 0);
        Assert.Equal(RouteFollowStatus.Following, Update(known, 0, 100, 0).Status);
        RouteSegment[] grown = [Path((0, 0, 0), (20, 160, 0))];
        Assert.InRange(Update(grown, 0, 100, 0).Progress, 12, 13);
    }

    [Fact]
    public void DifferentMap_BecomesOff()
    {
        RouteSegment[] route = [Path((0, 0, 0), (50, 400, 0))];
        Update(route, 0, 80, 0);
        Update(route, 0, 80, 0, 1000, MapTypes.Teyvat);
        Assert.Equal(RouteFollowStatus.Off, Update(route, 0, 80, 0, 4000, MapTypes.Teyvat).Status);
    }

    [Fact]
    public void AutoWait_PausesAndResumes()
    {
        var wait = new RouteAutoWait();
        Assert.Equal(RouteAutoWait.Action.None, wait.Update(RouteFollowStatus.Following, 7, false, 8));
        Assert.Equal(RouteAutoWait.Action.Pause, wait.Update(RouteFollowStatus.Following, 9, false, 8));
        // 页面还没报告已暂停，不能误认为用户继续了播放
        Assert.Equal(RouteAutoWait.Action.None, wait.Update(RouteFollowStatus.Following, 9, false, 8));
        Assert.Equal(RouteAutoWait.Action.None, wait.Update(RouteFollowStatus.Following, 5, true, 8));
        Assert.Equal(RouteAutoWait.Action.Resume, wait.Update(RouteFollowStatus.Following, 0.5, true, 8));
        Assert.False(wait.IsWaiting);
    }

    [Fact]
    public void AutoWait_DoesNotTouchUserPauseOrFightUser()
    {
        var wait = new RouteAutoWait();
        Assert.Equal(RouteAutoWait.Action.None, wait.Update(RouteFollowStatus.Following, 20, true, 8));
        Assert.Equal(RouteAutoWait.Action.None, wait.Update(RouteFollowStatus.NotJoined, 20, false, 8));
        wait.Update(RouteFollowStatus.Following, 9, false, 8);
        wait.Update(RouteFollowStatus.Following, 9, true, 8);
        // 用户手动继续播放后不再暂停，直到重新就位
        wait.Update(RouteFollowStatus.Following, 9, false, 8);
        Assert.Equal(RouteAutoWait.Action.None, wait.Update(RouteFollowStatus.Following, 30, false, 8));
        wait.Reset();
        Assert.Equal(RouteAutoWait.Action.Pause, wait.Update(RouteFollowStatus.Following, 30, false, 8));
    }
}
