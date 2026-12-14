using System;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

public class ExperimentalTeleportDragTests
{
    [Theory]
    [InlineData(1920, 1080, 1800)]
    [InlineData(2560, 1080, 2400)]
    [InlineData(1280, 720, -1200)]
    public void Runway_PreservesRequestedDistanceWhenEndpointsCanAvoidPanel(int width, int height, int dx)
    {
        Assert.True(ExperimentalTeleportDrag.TryCreateRelaxedRunway(
            dx, 0, width, height, null, null, null, out var start, out var end));
        var panel = MapDragGeometry.GetLayerPanel(width, Math.Min(width / 1920d, height / 1080d));
        Assert.False(panel.Contains(start.X, start.Y));
        Assert.False(panel.Contains(end.X, end.Y));
        Assert.Equal((double)dx, end.X - start.X, 6);
    }

    [Fact]
    public void Runway_ShortensAtPanelWhenOnlyCenterStartIsAvailable()
    {
        // 模拟起点探测后只剩屏幕中心可用，无法用整体平移躲开分层栏。
        Rect2d[] forbiddenStarts = [
            new(0, 0, 959, 1080), new(961, 0, 959, 1080),
            new(0, 0, 1920, 539), new(0, 541, 1920, 539)
        ];
        Assert.True(ExperimentalTeleportDrag.TryCreateRelaxedRunway(
            900, 0, 1920, 1080, null, forbiddenStarts, null, out var start, out var end));
        Assert.Equal(new Point2d(960, 540), start);
        Assert.InRange(end.X, 1770d, 1779d);
        Assert.Equal(start.Y, end.Y);
    }
}
