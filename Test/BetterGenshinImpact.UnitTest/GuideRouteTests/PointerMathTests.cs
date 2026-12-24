using System.Windows;
using BetterGenshinImpact.GuideRoute.Pointer;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>屏幕指引的角度与位置计算。</summary>
public sealed class PointerMathTests
{
    [Theory]
    // 向右、向下、向左、向上，y 轴向下
    [InlineData(10, 0, 0)]
    [InlineData(0, 10, 90)]
    [InlineData(-10, 0, 180)]
    [InlineData(0, -10, -90)]
    public void GetBearing_ClockwiseFromRight(double x, double y, double expected)
    {
        Assert.Equal(expected, PointerMath.GetBearing(new Vector(x, y)), 6);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(20, 300, 80)]
    // 跨越 ±180°
    [InlineData(-170, 170, 20)]
    [InlineData(170, 190, -20)]
    [InlineData(180, 0, 180)]
    [InlineData(-180, 0, 180)]
    [InlineData(-90, 359.5, -89.5)]
    public void GetTurn_TakesShorterSide(double bearing, double camera, double expected)
    {
        Assert.Equal(expected, PointerMath.GetTurn(bearing, camera), 6);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1080)]
    [InlineData(1280, 960)]
    public void GetPosition_FourDirections(double width, double height)
    {
        var size = new Size(width, height);
        var (x, y) = (width / 2, height / 2);
        AssertPoint(new Point(x, y - height * 0.36), PointerMath.GetPosition(size, 0));
        AssertPoint(new Point(x + width * 0.33, y), PointerMath.GetPosition(size, 90));
        AssertPoint(new Point(x, y + height * 0.36), PointerMath.GetPosition(size, 180));
        AssertPoint(new Point(x - width * 0.33, y), PointerMath.GetPosition(size, -90));
    }

    /// <summary>从画面中心看过去的方向就是转角，与宽高比无关。</summary>
    [Fact]
    public void GetPosition_LiesInTurnDirection()
    {
        var size = new Size(2560, 1080);
        for (var turn = -175; turn <= 180; turn += 5)
        {
            var offset = PointerMath.GetPosition(size, turn) - new Point(1280, 540);
            // 屏幕正上方对应转角 0
            Assert.Equal(0, PointerMath.Normalize(PointerMath.GetBearing(offset) + 90 - turn), 6);
        }
    }

    /// <summary>比较两个点。</summary>
    private static void AssertPoint(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }
}
