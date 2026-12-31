using System.Diagnostics;
using System.Runtime.InteropServices;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>SIFT 模式的小地图定位回归：区域分类、分层匹配和失败处理。</summary>
public sealed class MiniMapSiftLocatorTests(ITestOutputHelper output)
{
    /// <summary>分层特征和分类模型尚未随 NuGet 包发布，缺失时跳过。包更新后这些文件会随主程序复制到输出目录。</summary>
    private bool HasResources()
    {
        string[] files =
        [
            @"Assets\Map\Teyvat\layers_sift\layers_sift.json",
            @"Assets\Model\Map\minimap_classify.onnx",
            @"Assets\Model\Map\minimap_routes.json"
        ];
        var missing = files.Where(file => !File.Exists(Global.Absolute(file))).ToList();
        missing.ForEach(file => output.WriteLine($"资源不存在，跳过：{file}"));
        return missing.Count == 0;
    }

    /// <summary>新基捷城只能由分层匹配定位。真值与模板匹配的测试相同：中心约 (24356.2, 4730.1)，3 倍视野。</summary>
    [Theory]
    [InlineData("minimap-city")]
    [InlineData("minimap-city-4k")]
    public void Locate_CityScreenshot_MatchesLayerWithoutFullSearch(string name)
    {
        if (!HasResources())
        {
            return;
        }

        using var color = MapMaskTestImages.Load(name);
        using var image = new GameCaptureRegion(color.Clone(), 0, 0).DeriveTo1080P();
        var navigation = new NavigationInstance();
        var map = MapManager.GetMap(MapTypes.Teyvat, "SIFT");
        // 第 1 帧走区域分类，后续帧走上次楼层。关闭全图匹配，证明结果来自分类的分区
        for (var frame = 0; frame < 3; frame++)
        {
            var watch = Stopwatch.StartNew();
            var center = navigation.GetPositionStable(image, "Teyvat", "SIFT", out var result, allowFullSearch: false);
            output.WriteLine($"{name} frame={frame}: {watch.ElapsedMilliseconds} ms, {result}");
            Assert.NotNull(result);
            Assert.InRange(center.X, 24351, 24361);
            Assert.InRange(center.Y, 4725, 4735);
            Assert.True(result.IsGroupLayer);
            Assert.Equal("29", result.LayerGroupId);
            Assert.Equal(MapTypes.Teyvat, result.MapType);
            Assert.InRange(MapMaskTrigger.CreateMiniMapViewport(result, map).Width, 232, 239);
        }
    }

    /// <summary>只提供坐标、楼层未知时，地表邻近块匹配不到，应改用覆盖该点的分层。</summary>
    [Fact]
    public void Locate_KnownPositionWithoutLayer_FindsCoveringLayer()
    {
        if (!HasResources())
        {
            return;
        }

        using var color = MapMaskTestImages.Load("minimap-city");
        using var image = new GameCaptureRegion(color.Clone(), 0, 0).DeriveTo1080P();
        var navigation = new NavigationInstance();
        navigation.SetPrevPosition(24320, 4760);
        var position = navigation.GetPosition(image, "Teyvat", "SIFT");
        Assert.InRange(position.X, 24351, 24361);
        Assert.InRange(position.Y, 4725, 4735);
    }

    /// <summary>上一个点位属于其他地图时不能沿用，应重新定位，否则会在错误位置附近匹配。</summary>
    [Fact]
    public void Locate_AfterMapChanged_DiscardsPreviousPosition()
    {
        if (!HasResources())
        {
            return;
        }

        using var color = MapMaskTestImages.Load("minimap-city");
        using var image = new GameCaptureRegion(color.Clone(), 0, 0).DeriveTo1080P();
        var navigation = new NavigationInstance();
        Assert.NotEqual(default, navigation.GetPositionStable(image, "Teyvat", "SIFT"));
        // 缓存时间内也不能把提瓦特的坐标当作远古圣山的坐标返回，且新基捷城在远古圣山匹配不到
        Assert.Equal(default, navigation.GetPositionStableByCache(image, "AncientSacredMountain", "SIFT", 60000));
    }

    /// <summary>噪声图不能产生坐标，成功后的失败帧也不能沿用上一次的结果。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Locate_NoiseFrame_ReturnsNull(bool allowFullSearch)
    {
        if (!HasResources())
        {
            return;
        }

        using var color = MapMaskTestImages.Load("minimap-city");
        using var image = new GameCaptureRegion(color.Clone(), 0, 0).DeriveTo1080P();
        var navigation = new NavigationInstance();
        navigation.GetPositionStable(image, "Teyvat", "SIFT", out var successResult, allowFullSearch: false);
        Assert.NotNull(successResult);

        using var noise = new ImageRegion(new Mat(1080, 1920, MatType.CV_8UC3), 0, 0);
        var pixels = new byte[1080 * 1920 * 3];
        new Random(20261216).NextBytes(pixels);
        Marshal.Copy(pixels, 0, noise.SrcMat.Data, pixels.Length);
        var watch = Stopwatch.StartNew();
        var position = navigation.GetPositionStable(noise, "Teyvat", "SIFT", out var result, allowFullSearch);
        output.WriteLine($"allowFullSearch={allowFullSearch}: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(default, position);
        Assert.Null(result);
    }

    /// <summary>从底图裁剪的地表视野能定位，且不带分层标识。覆盖提瓦特之外、没有切块的地图。</summary>
    [Fact]
    public void Locate_IndependentMapView_MatchesBaseMap()
    {
        if (!HasResources())
        {
            return;
        }

        // 1 倍视野：小地图 1 像素对应 260 / 156 个 1024 级底图像素
        const int size = 353;
        using var baseMap = new Mat(Global.Absolute(@"Assets\Map\AncientSacredMountain\AncientSacredMountain_0_1024.png"), ImreadModes.Color);
        using var view = new Mat(baseMap, new Rect(2048 - size / 2, 2048 - size / 2, size, size));
        using var miniMap = view.Resize(new Size(212, 212), interpolation: InterpolationFlags.Area);
        var map = (SceneBaseMap)MapManager.GetMap(MapTypes.AncientSacredMountain, "SIFT");
        var result = map.LocateMiniMap(miniMap, null);
        output.WriteLine($"{result}");
        Assert.NotNull(result);
        Assert.InRange(result.ImagePosition.X, 2043, 2053);
        Assert.InRange(result.ImagePosition.Y, 2043, 2053);
        Assert.InRange(result.LayerScale!.Value, 0.95f, 1.05f);
        Assert.False(result.IsGroupLayer);
        Assert.Equal("AncientSacredMountain_0", result.LayerId);
    }

    /// <summary>分类模型与映射配套，且映射用到的每个楼层都有可加载的特征。</summary>
    [Fact]
    public void Resources_ModelRoutesAndLayers_AreConsistent()
    {
        if (!HasResources())
        {
            return;
        }

        // 类别名不一致时 Shared 为 null
        var classifier = MiniMapRegionClassifier.Shared;
        Assert.NotNull(classifier);
        using var blank = new Mat(212, 212, MatType.CV_8UC3, Scalar.Black);
        var layerCount = 0;
        foreach (var mapType in Enum.GetValues<MapTypes>())
        {
            var map = (SceneBaseMap)MapManager.GetMap(mapType, "SIFT");
            foreach (var key in classifier.Classify(blank, mapType, int.MaxValue).SelectMany(region => region.GroupLayers))
            {
                var layer = Assert.Single(map.GroupLayers, layer => layer.LayerGroupId == key.LayerGroupId && layer.Floor == key.Floor);
                Assert.True(layer.EnsureFeatureLoaded());
                layerCount++;
            }
        }

        output.WriteLine($"分层楼层数：{layerCount}");
        Assert.Equal(334, layerCount);
    }
}
