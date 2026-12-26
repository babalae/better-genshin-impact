using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using System.Text.Json;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

public class MarkerPathExecutorTests
{
    // 标记和普通目标点共享一次到达停顿，路径点和仅转向点不进入接近或停顿。
    [Theory]
    [InlineData("target", true, "1000")]
    [InlineData("target", false, "接近,1000")]
    [InlineData("path", true, "")]
    [InlineData("orientation", true, "")]
    public async Task ArrivalWaitsOnceOnlyForTargets(string type, bool marked, string expected)
    {
        using var cancel = new CancellationTokenSource();
        List<string> calls = [];
        await PathExecutor.FinishArrivalAsync(RoutePoint(type, marked), _ =>
        {
            calls.Add("接近");
            return Task.CompletedTask;
        }, (ms, token) =>
        {
            Assert.Equal(cancel.Token, token);
            calls.Add(ms.ToString());
            return Task.CompletedTask;
        }, cancel.Token);
        Assert.Equal(expected, string.Join(",", calls));
    }

    [Fact]
    public void MixedRouteOnlyEnablesFlaggedMovementAndOrientation()
    {
        const string json = """
            [
              {"type":"teleport","point_ext_params":{"use_map_marker":true}},
              {"type":"path"},
              {"type":"path","move_mode":"dash","point_ext_params":{"use_map_marker":true}},
              {"type":"target","move_mode":"fly","action":"stop_flying","point_ext_params":{"use_map_marker":true}},
              {"type":"target","point_ext_params":{"use_map_marker":false}},
              {"type":"orientation","point_ext_params":{"use_map_marker":true},"move_mode":"fly","action":"fight","x":80,"y":15},
              {"type":"orientation"}
            ]
            """;
        var nodes = JsonSerializer.Deserialize<Waypoint[]>(json, PathRecorder.JsonOptions)!;
        var route = nodes.Select(p => new WaypointForTrack(p, "Teyvat", "TemplateMatch")).ToArray();
        Assert.Equal(new[] { false, false, true, true, false, true, false }, route.Select(p => p.UseMapMarker));
        Assert.True(route[5].MarkerFacingOnly);
        Assert.False(route[6].MarkerFacingOnly);
        Assert.Equal("fight", route[5].Action);
        Assert.Equal((80d, 15d), (route[5].GameX, route[5].GameY));
        Assert.Equal(0d, PathExecutor.GetMarkerWorldLength(route[5], route[4]));
        var facing = MarkerMovement.FromWaypoint(route[5], false, 80);
        Assert.True(facing.FacingOnly);
        Assert.Equal(0d, facing.WorldLength);
        Assert.Equal(2d, facing.ArrivalDistance);
        Assert.Equal("dash", route[2].MoveMode);
        Assert.Equal("fly", route[3].MoveMode);
        Assert.Equal("stop_flying", route[3].Action);
        Assert.DoesNotContain("use_map_marker", JsonSerializer.Serialize(nodes[1], PathRecorder.JsonOptions));
        Assert.Contains("\"use_map_marker\":true", JsonSerializer.Serialize(nodes[2], PathRecorder.JsonOptions));
    }

    [Theory]
    [InlineData("path")]
    [InlineData("target")]
    [InlineData("orientation")]
    public void LastMapMarkerSpansTeleportsAndPrecedesOrdinaryTail(string type)
    {
        // 三个标记点坐标相同，只有第二段的最后一个标记点需要停止追踪。
        var first = RoutePoint(type, true);
        var middle = RoutePoint(type, true);
        var last = RoutePoint(type, true);
        List<List<WaypointForTrack>> segments =
        [
            [first, RoutePoint("path")],
            [RoutePoint("teleport"), middle, last, RoutePoint("target")],
            [RoutePoint("teleport", true), RoutePoint("orientation")]
        ];
        Assert.Same(last, PathExecutor.FindLastMapMarker(segments));
    }

    [Fact]
    public void LastMapMarkerIgnoresFlaggedTeleportsAndUnmarkedNodes()
    {
        Assert.Null(PathExecutor.FindLastMapMarker([]));
        Assert.Null(PathExecutor.FindLastMapMarker(
            [[RoutePoint("teleport", true), RoutePoint("path"), RoutePoint("target"), RoutePoint("orientation")]]));
        var only = RoutePoint("target", true);
        Assert.Same(only, PathExecutor.FindLastMapMarker([[RoutePoint("teleport"), only]]));
    }

    private static WaypointForTrack RoutePoint(string type, bool marked = false)
    {
        var point = new Waypoint { Type = type };
        point.PointExtParams.UseMapMarker = marked;
        return new WaypointForTrack(point, "Teyvat", "TemplateMatch");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrientationCannotSupplyMarkerDistanceOrCauseEarlyArrival(bool marked)
    {
        const string json = """
            [
              {"type":"path","x":0,"y":0},
              {"type":"orientation","x":80,"y":0},
              {"type":"target","x":120,"y":0,"point_ext_params":{"use_map_marker":true}}
            ]
            """;
        var nodes = JsonSerializer.Deserialize<Waypoint[]>(json, PathRecorder.JsonOptions)!;
        nodes[1].PointExtParams.UseMapMarker = marked;
        var route = nodes.Select(p => new WaypointForTrack(p, "Teyvat", "TemplateMatch")).ToArray();
        Assert.True(route[2].UseMapMarker);
        Assert.Equal(120d, PathExecutor.GetMarkerWorldLength(route[2], route[0]));
        var length = PathExecutor.GetMarkerWorldLength(route[2], route[1]);
        Assert.Equal(0d, length);
        var node = new SingleNodeNavigator(0, MarkerMovement.FromWaypoint(route[2], true, length));
        node.Step(0, "主界面", [], 0, 1, 1);
        foreach (var distance in new[] { 72, 54, 36, 18, 1 })
        {
            var bull = new MapTarget(MapTargetDetector.Bull, 168 + distance, 125, 20, 22, .95)
            {
                Tracking = true, Distance = distance, Angle = 0,
                Wave = new Ripple(168 + distance, 125, 22, .95, distance, 0)
            };
            var command = node.Step(1000 - distance * 8, "主界面", [bull], 0, 1, 1);
            Assert.False(command.Finished);
            if (distance == 1) Assert.Equal('W', command.TapKey);
        }
        Assert.Equal(1, node.LayerScale);
        Assert.Equal(10d / 3, node.ToMapDistance(1), 6);
    }

    [Fact]
    public void RejectCoordinateDependentLeafActionOnlyForMarkerNavigation()
    {
        var node = new Waypoint { Type = "path", Action = "up_down_grab_leaf" };
        Assert.False(new WaypointForTrack(node, "Teyvat", "TemplateMatch").UseMapMarker);
        node.PointExtParams.UseMapMarker = true;
        var error = Assert.Throws<InvalidOperationException>(() => new WaypointForTrack(node, "Teyvat", "TemplateMatch"));
        Assert.Contains("四叶印", error.Message);
    }

    [Theory]
    [InlineData("walk", false)]
    [InlineData("jump", false)]
    [InlineData("fly", false)]
    [InlineData("swim", false)]
    [InlineData("run", true)]
    [InlineData("dash", true)]
    public void HurryOnChecksModeBeforeTreatingMarkerAsRouteEnd(string mode, bool canHurry)
    {
        var current = new WaypointForTrack(new Waypoint { Type = "path", MoveMode = mode }, "Teyvat", "TemplateMatch");
        var next = new Waypoint { Type = "path", MoveMode = "run" };
        var normal = new WaypointForTrack(next, "Teyvat", "TemplateMatch");
        next.PointExtParams.UseMapMarker = true;
        var marker = new WaypointForTrack(next, "Teyvat", "TemplateMatch");

        // 普通后继与标记后继使用同一入口限制。通过后只有普通后继可以延续赶路。
        Assert.Equal(canHurry, PathExecutor.TryResolveHurryOnNext(current, [current, normal], 0, out var ordinaryNext));
        Assert.Equal(canHurry, PathExecutor.TryResolveHurryOnNext(current, [current, marker], 0, out var markerNext));
        if (canHurry)
        {
            Assert.Same(normal, ordinaryNext);
            Assert.Null(markerNext);
        }

        // 真终点保留所有模式的接近下车逻辑。
        Assert.True(PathExecutor.TryResolveHurryOnNext(current, [current], 0, out var end));
        Assert.Null(end);
    }

    [Theory]
    [InlineData("walk")]
    [InlineData("run")]
    [InlineData("dash")]
    [InlineData("jump")]
    [InlineData("fly")]
    [InlineData("swim")]
    public void MovementComesFromDestinationAndDoesNotLeakToNextLeg(string mode)
    {
        var node = new Waypoint { MoveMode = mode };
        node.PointExtParams.UseMapMarker = true;
        var marked = new WaypointForTrack(node, "TheChasm", "TemplateMatch");
        node.PointExtParams.UseMapMarker = false;
        var normal = new WaypointForTrack(node, "TheChasm", "TemplateMatch");
        Assert.True(marked.UseMapMarker);
        Assert.False(normal.UseMapMarker);
        var leg = MarkerMovement.FromWaypoint(marked, false, 20);
        Assert.Equal(mode, leg.MoveMode);
        Assert.Equal(1d, leg.ImageScale);
        Assert.Equal(8d, leg.ArrivalDistance);
    }
}
