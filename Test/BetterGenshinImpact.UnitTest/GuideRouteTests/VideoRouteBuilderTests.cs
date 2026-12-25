using System.Windows;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GuideRoute.Routes;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>把定位样本整理成路段。坐标使用提瓦特底图像素，2 像素为 1 个游戏单位。</summary>
public sealed class VideoRouteBuilderTests
{
    /// <summary>从 startTime 开始，每 0.5 秒向右走 4 个游戏单位。</summary>
    internal static IEnumerable<RouteSample> Run(double startTime, int count, double x, double y, MapTypes map = MapTypes.Teyvat)
    {
        var step = 4 * RouteMath.PixelsPerUnit(map);
        return Enumerable.Range(0, count).Select(i => new RouteSample(startTime + i * 0.5, new RoutePosition(map, new Point(x + i * step, y))));
    }

    /// <summary>定位失败的样本。</summary>
    private static IEnumerable<RouteSample> Fail(double startTime, int count) =>
        Enumerable.Range(0, count).Select(i => new RouteSample(startTime + i * 0.5, null));

    /// <summary>按时间排序后整理。</summary>
    private static IReadOnlyList<RouteSegment> Build(params IEnumerable<RouteSample>[] parts) =>
        Create(parts).Segments;

    /// <summary>生成路线。</summary>
    private static VideoRoute Create(params IEnumerable<RouteSample>[] parts) =>
        VideoRoute.Create("v", parts.SelectMany(part => part));

    [Fact]
    public void ContinuousRun_IsOneSegment()
    {
        var segment = Assert.Single(Build(Run(0, 20, 1000, 1000)));
        Assert.Equal(0, segment.StartTime);
        Assert.Equal(9.5, segment.EndTime);
        Assert.All(segment.Points, point => Assert.False(point.IsGap));
    }

    [Fact]
    public void SingleWrongMatch_IsRemoved()
    {
        var samples = Run(0, 20, 1000, 1000).ToList();
        samples[10] = new RouteSample(5, new RoutePosition(MapTypes.Teyvat, new Point(30000, 9000)));
        samples[15] = new RouteSample(7.5, new RoutePosition(MapTypes.Enkanomiya, new Point(1100, 1000)));
        var segment = Assert.Single(Build(samples));
        Assert.All(segment.Points, point => Assert.InRange(point.Position.X, 1000, 1200));
    }

    [Fact]
    public void TwoConsecutiveWrongMatches_AreRemoved()
    {
        var samples = Run(0, 20, 1000, 1000).ToList();
        samples[10] = new RouteSample(5, new RoutePosition(MapTypes.Teyvat, new Point(30000, 9000)));
        samples[11] = new RouteSample(5.5, new RoutePosition(MapTypes.Teyvat, new Point(30004, 9000)));
        Assert.Single(Build(samples));
        Assert.Empty(Create(samples).Spots);
    }

    /// <summary>样本太少、还不能形成路线时，标出最后的位置；形成路线后不再单独标出。</summary>
    [Fact]
    public void FewSamples_AreSpotsUntilRouteForms()
    {
        var spot = Assert.Single(Create(Run(0, 20, 1000, 1000), Fail(10, 10), Run(15, 2, 8000, 8000)).Spots);
        Assert.Equal(new RoutePosition(MapTypes.Teyvat, new Point(8008, 8000)), spot.Position);
        Assert.Empty(Create(Run(0, 20, 1000, 1000), Fail(10, 10), Run(15, 3, 8000, 8000)).Spots);
        Assert.Single(Create(Run(0, 1, 1000, 1000)).Spots);
    }

    /// <summary>单独的位置保留到有下一个结果，最多 30 秒。</summary>
    [Fact]
    public void Spot_LastsUntilNextResult()
    {
        var route = Create(Run(0, 1, 1000, 1000), Fail(0.5, 19), Run(10, 1, 9000, 9000), Run(60, 5, 3000, 3000));
        Assert.Equal([(0d, 10d), (10d, 40d)], route.Spots.Select(spot => (spot.Time, spot.EndTime)));
        Assert.Equal(new Point(1000, 1000), route.PositionAt(8)!.Value.Point);
        Assert.Equal(new Point(9000, 9000), route.PositionAt(10)!.Value.Point);
        Assert.Equal(new Point(3000, 3000), route.PositionAt(50)!.Value.Point);
    }

    /// <summary>相隔较久的两个位置分别标出。</summary>
    [Fact]
    public void SparseSamples_AreSeparateSpots()
    {
        Assert.Equal(2, Create(Run(0, 1, 1000, 1000), Fail(0.5, 19), Run(10, 1, 1100, 1000)).Spots.Count);
    }

    [Fact]
    public void Teleport_StartsNewSegmentAfterConfirmed()
    {
        // 新位置只有 2 个样本时还不能确认
        Assert.Single(Build(Run(0, 20, 1000, 1000), Fail(10, 10), Run(15, 2, 8000, 8000)));
        var segments = Build(Run(0, 20, 1000, 1000), Fail(10, 10), Run(15, 3, 8000, 8000));
        Assert.Equal(2, segments.Count);
        Assert.Equal(15, segments[1].StartTime);
    }

    [Fact]
    public void MapChange_StartsNewSegment()
    {
        var segments = Build(Run(0, 10, 1000, 1000), Run(5, 10, 1040, 1000, MapTypes.Enkanomiya));
        Assert.Equal([MapTypes.Teyvat, MapTypes.Enkanomiya], segments.Select(segment => segment.MapType));
    }

    [Fact]
    public void ShortGapNearby_IsConnectedWithDashes()
    {
        // 打开菜单 10 秒，位置没有变化
        var segment = Assert.Single(Build(Run(0, 10, 1000, 1000), Fail(5, 20), Run(15, 10, 1080, 1000)));
        Assert.Equal(15, Assert.Single(segment.Points, point => point.IsGap).Time);
    }

    [Fact]
    public void LongGap_BreaksSegment()
    {
        Assert.Equal(2, Build(Run(0, 10, 1000, 1000), Run(40, 10, 1080, 1000)).Count);
    }

    [Fact]
    public void Standing_IsMergedIntoOnePoint()
    {
        // 停留 10 秒，定位有 1 像素左右的抖动
        var stand = Enumerable.Range(0, 20).Select(i =>
            new RouteSample(5 + i * 0.5, new RoutePosition(MapTypes.Teyvat, new Point(1080 + i % 2, 1000))));
        var segment = Assert.Single(Build(Run(0, 10, 1000, 1000), stand, Run(15, 10, 1088, 1000)));
        var dwell = segment.Points.MaxBy(point => point.EndTime - point.Time)!;
        Assert.InRange(dwell.EndTime - dwell.Time, 9, 11);
        Assert.InRange(dwell.Position.X, 1070, 1090);
    }

    [Fact]
    public void OutOfOrderArrival_GivesSameResult()
    {
        var samples = Run(0, 40, 1000, 1000).ToList();
        var shuffled = samples.OrderBy(sample => sample.Time * 7919 % 13).ToList();
        Assert.Equal(Build(samples)[0].Points, Build(shuffled)[0].Points);
    }

    [Fact]
    public void SamplesFrom_StopsAtUnprocessedPart()
    {
        var route = VideoRoute.Create("v", Run(0, 10, 0, 0).Concat(Run(60, 10, 0, 0)));
        Assert.Equal(4.5, route.SamplesFrom(2)[^1].Time);
        Assert.Empty(route.SamplesFrom(30));
    }

    [Fact]
    public void PositionAt_InterpolatesByTime()
    {
        var segments = Build(Run(0, 20, 1000, 1000), Fail(10, 10), Run(15, 10, 8000, 8000));
        // 5 个游戏单位（10 像素）以内的移动会合并，位置允许有同样的偏差
        Assert.InRange(RouteMath.PositionAt(segments, 2.5)!.Value.Point.X, 1030, 1050);
        Assert.Equal(new Point(8000, 8000), RouteMath.PositionAt(segments, 12)!.Value.Point);
        Assert.Null(RouteMath.PositionAt(segments, 100));
    }

    /// <summary>距离换算使用的比例必须与地图定义一致。</summary>
    [Fact]
    public void PixelsPerUnit_MatchesTeyvatMap()
    {
        Assert.Equal(BetterGenshinImpact.GameTask.Common.Map.Maps.TeyvatMap.TeyvatMapImageBlockWidth / 1024d,
            RouteMath.PixelsPerUnit(MapTypes.Teyvat));
    }

    /// <summary>屏幕指引只使用确实识别到的位置，传送途中不能提前指向下一段。</summary>
    [Fact]
    public void KnownPosition_BetweenSegments_IsNull()
    {
        var route = Create(Run(0, 20, 1000, 1000), Run(30, 20, 9000, 9000));
        Assert.Equal(2, route.Segments.Count);
        Assert.Equal(route.PositionAt(5), route.KnownPositionAt(5));
        Assert.NotNull(route.PositionAt(20));
        Assert.Null(route.KnownPositionAt(20));
        // 快到下一段时可以指向它的起点
        Assert.Equal(new Point(9000, 9000), route.KnownPositionAt(28)!.Value.Point);
        Assert.Null(route.KnownPositionAt(60));
    }

    [Fact]
    public void KnownPosition_Spot_IsKnownOnlyNearItsTime()
    {
        var route = Create(Run(10, 1, 1000, 1000));
        Assert.Single(route.Spots);
        Assert.NotNull(route.KnownPositionAt(12));
        Assert.NotNull(route.PositionAt(20));
        Assert.Null(route.KnownPositionAt(20));
    }
}
