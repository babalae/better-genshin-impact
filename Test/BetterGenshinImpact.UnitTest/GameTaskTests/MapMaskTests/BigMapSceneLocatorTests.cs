using System.Diagnostics;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>大地图识别回归：用真实截图检查所属地图和视口。</summary>
public sealed class BigMapSceneLocatorTests(ITestOutputHelper output)
{
    /// <summary>全部用例共用，避免反复建立索引。同一个类的用例依次执行，不会并发使用。</summary>
    private static readonly BigMapSceneLocator Locator = new();

    /// <summary>
    /// 期望值是视口中心的游戏坐标和视口宽度（游戏单位），由独立脚本在 960 像素宽下用相似变换配准得到，不来自生产代码。
    /// 每张截图分别从提瓦特、渊下宫开始匹配，结果不能受起始地图影响
    /// </summary>
    [Theory]
    [InlineData("enkanomiya-close", MapTypes.Enkanomiya, 414.7, 400.2, 821.3)]
    [InlineData("enkanomiya-east", MapTypes.Enkanomiya, -286.6, 383.8, 1439.4)]
    [InlineData("enkanomiya-west", MapTypes.Enkanomiya, 538.5, 444.4, 1484.5)]
    [InlineData("moon-eye", MapTypes.MoonCanon, -2440.7, -1501.1, 1441.7)]
    [InlineData("moon-highland", MapTypes.MoonCanon, -1688.1, -641.3, 1662.9)]
    [InlineData("moon-highland-4k", MapTypes.MoonCanon, -1688.1, -641.3, 1662.9)]
    [InlineData("moon-highland-close", MapTypes.MoonCanon, -1605.7, -581.8, 1233.0)]
    [InlineData("inazuma-surface", MapTypes.Teyvat, -3224.5, -4015.9, 2879.5)]
    [InlineData("inazuma-zoom", MapTypes.Teyvat, -3224.3, -4015.6, 1748.0)]
    [InlineData("inazuma-zoom-near", MapTypes.Teyvat, -3223.8, -4015.1, 820.6)]
    [InlineData("inazuma-zoom-far", MapTypes.Teyvat, -3225.1, -4016.5, 4926.9)]
    [InlineData("city-surface", MapTypes.Teyvat, 4162.0, 9831.1, 1929.2)]
    [InlineData("city-surface-zoom", MapTypes.Teyvat, 4104.1, 9847.2, 2126.8)]
    [InlineData("station-surface", MapTypes.Teyvat, 2718.5, 9474.3, 2736.7)]
    public void Locate_RealScreenshot_ReturnsMapAndViewport(string name, MapTypes mapType, double gameX, double gameY, double gameWidth)
    {
        using var grey = LoadGrey(name);
        foreach (var preferred in new[] { MapTypes.Teyvat, MapTypes.Enkanomiya })
        {
            var watch = Stopwatch.StartNew();
            var viewport = Locator.Locate(grey, preferred);
            Assert.NotNull(viewport);
            var (x, y, width) = ToGame(viewport.Value);
            output.WriteLine($"{name} 从 {preferred} 开始：{watch.ElapsedMilliseconds} ms，{viewport.Value.MapType} ({x:F1}, {y:F1}) 宽 {width:F1}");

            Assert.Equal(mapType, viewport.Value.MapType);
            // 允许偏差约为视口宽度的 1%，在 1920 像素宽的屏幕上不到 20 像素
            Assert.InRange(x, gameX - gameWidth * 0.01, gameX + gameWidth * 0.01);
            Assert.InRange(y, gameY - gameWidth * 0.01, gameY + gameWidth * 0.01);
            Assert.InRange(width, gameWidth * 0.98, gameWidth * 1.02);
            Assert.Equal((double)grey.Width / grey.Height, viewport.Value.Rect.Width / viewport.Value.Rect.Height, 2);
        }
    }

    /// <summary>
    /// 目前可能识别不到的画面，允许返回 null（隐藏点位），但不能认成别的地图：
    /// 霜月的纯海面纹理太少；八衢姬之地需要含隐藏岛的新底图包；提瓦特的地下分层不在大地图底图中
    /// </summary>
    [Theory]
    [InlineData("moon-sea", MapTypes.MoonCanon)]
    [InlineData("enkanomiya-yachimatahime", MapTypes.Enkanomiya)]
    [InlineData("enkanomiya-yachimatahime-4k", MapTypes.Enkanomiya)]
    [InlineData("city-b1", MapTypes.Teyvat)]
    [InlineData("city-b1-close-new", MapTypes.Teyvat)]
    [InlineData("city-b1-east", MapTypes.Teyvat)]
    [InlineData("city-b1-mid-new", MapTypes.Teyvat)]
    [InlineData("city-b1-pan", MapTypes.Teyvat)]
    [InlineData("city-b1-wide-new", MapTypes.Teyvat)]
    [InlineData("city-b1-zoom-new", MapTypes.Teyvat)]
    [InlineData("city-b2", MapTypes.Teyvat)]
    [InlineData("city-waypoint-popup", MapTypes.Teyvat)]
    [InlineData("city-waypoint-popup-4k", MapTypes.Teyvat)]
    [InlineData("mine-b1-failure", MapTypes.Teyvat)]
    [InlineData("mine-b1-failure-4k", MapTypes.Teyvat)]
    [InlineData("mine-marker-popup", MapTypes.Teyvat)]
    [InlineData("mine-runtime-overlay", MapTypes.Teyvat)]
    [InlineData("mine-runtime-overlay-4k", MapTypes.Teyvat)]
    [InlineData("station-b1", MapTypes.Teyvat)]
    [InlineData("station-b2", MapTypes.Teyvat)]
    [InlineData("station-b2-zoom", MapTypes.Teyvat)]
    public void Locate_HardScreenshot_NeverReturnsWrongMap(string name, MapTypes mapType)
    {
        using var grey = LoadGrey(name);
        var watch = Stopwatch.StartNew();
        var viewport = Locator.Locate(grey, MapTypes.Teyvat);
        output.WriteLine($"{name}：{watch.ElapsedMilliseconds} ms，{(viewport is { } located ? $"{located.MapType} {ToGame(located)}" : "未识别")}");
        Assert.True(viewport == null || viewport.Value.MapType == mapType);
    }

    /// <summary>没有任何特征的画面返回 null，不抛出异常。</summary>
    [Fact]
    public void Locate_BlankImage_ReturnsNull()
    {
        using var blank = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.Black);
        Assert.Null(Locator.Locate(blank, MapTypes.Teyvat));
    }

    /// <summary>读取截图，与生产流程一致地缩放到 1080P 并转为灰度。</summary>
    private static Mat LoadGrey(string name)
    {
        using var image = new GameCaptureRegion(MapMaskTestImages.Load(name), 0, 0).DeriveTo1080P();
        return image.CacheGreyMat.Clone();
    }

    /// <summary>把底图坐标的视口换算为中心的游戏坐标和游戏单位的宽度。</summary>
    private static (double X, double Y, double Width) ToGame(MaskMapViewport viewport)
    {
        var map = (SceneBaseMap)MapManager.GetMap(viewport.MapType, "SIFT");
        var rect = viewport.Rect;
        var center = map.ConvertImageCoordinatesToGenshinMapCoordinates(
            new Point2f((float)(rect.X + rect.Width / 2), (float)(rect.Y + rect.Height / 2)))!.Value;
        return (center.X, center.Y, rect.Width / map.MapImageScale);
    }
}
