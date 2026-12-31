using System.Diagnostics;
using System.Runtime.InteropServices;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>小地图识别所属地图的回归。独立地图还没有真实小地图截图，用底图裁剪的视野代替。</summary>
public sealed class MiniMapSceneLocatorTests(ITestOutputHelper output)
{
    /// <summary>分类模型尚未随 NuGet 包发布，缺失时跳过。包更新后会随主程序复制到输出目录。</summary>
    private bool HasClassifier()
    {
        var exists = File.Exists(Global.Absolute(@"Assets\Model\Map\minimap_classify.onnx")) &&
                     File.Exists(Global.Absolute(@"Assets\Model\Map\minimap_routes.json"));
        if (!exists)
        {
            output.WriteLine("分类模型不存在，跳过");
        }

        return exists;
    }

    /// <summary>真实的提瓦特小地图，两种匹配方式都应识别为提瓦特，位置与 MiniMapSiftLocatorTests 的真值一致。</summary>
    [Theory]
    [InlineData("SIFT")]
    [InlineData("TemplateMatch")]
    public void Locate_TeyvatScreenshot_ReturnsTeyvat(string mapMatchingMethod)
    {
        if (!HasClassifier())
        {
            return;
        }

        using var image = new GameCaptureRegion(MapMaskTestImages.Load("minimap-city"), 0, 0).DeriveTo1080P();
        var located = new MiniMapSceneLocator().Locate(image, mapMatchingMethod);
        output.WriteLine($"{located}");
        Assert.NotNull(located);
        Assert.Equal(MapTypes.Teyvat, located.Value.MapType);
        Assert.InRange(located.Value.Match.ImagePosition.X, 24351, 24361);
        Assert.InRange(located.Value.Match.ImagePosition.Y, 4725, 4735);
    }

    /// <summary>角色在地图之间传送：每次都切换到新地图，识别失败的帧返回 null，之后能恢复。</summary>
    [Fact]
    public void Locate_TeleportBetweenMaps_SwitchesMap()
    {
        if (!HasClassifier())
        {
            return;
        }

        var locator = new MiniMapSceneLocator();
        (MapTypes MapType, int X, int Y)[] views =
        [
            (MapTypes.Enkanomiya, 1800, 1760),
            (MapTypes.TheChasm, 1024, 1024),
            (MapTypes.SeaOfBygoneEras, 1600, 1472),
            (MapTypes.AncientSacredMountain, 1728, 1984),
            (MapTypes.TempleOfSpace, 2496, 1728),
            (MapTypes.Enkanomiya, 1800, 1760)
        ];
        foreach (var view in views)
        {
            using var frame = CreateFrame(view.MapType, view.X, view.Y);
            // 第 1 帧切换地图，第 2 帧沿用已识别的地图
            for (var i = 0; i < 2; i++)
            {
                var watch = Stopwatch.StartNew();
                var located = locator.Locate(frame, "SIFT");
                output.WriteLine($"{view} 第 {i + 1} 帧：{watch.ElapsedMilliseconds} ms，{located}");
                Assert.NotNull(located);
                Assert.Equal(view.MapType, located.Value.MapType);
                Assert.InRange(located.Value.Match.ImagePosition.X, view.X - 5, view.X + 5);
                Assert.InRange(located.Value.Match.ImagePosition.Y, view.Y - 5, view.Y + 5);
            }
        }

        using var noise = new ImageRegion(new Mat(1080, 1920, MatType.CV_8UC3), 0, 0);
        var pixels = new byte[1080 * 1920 * 3];
        new Random(20261222).NextBytes(pixels);
        Marshal.Copy(pixels, 0, noise.SrcMat.Data, pixels.Length);
        Assert.Null(locator.Locate(noise, "SIFT"));

        using var recovered = CreateFrame(MapTypes.Enkanomiya, 1800, 1760);
        Assert.Equal(MapTypes.Enkanomiya, locator.Locate(recovered, "SIFT")?.MapType);
    }

    /// <summary>从底图裁剪 1 倍视野，放到 1080P 截图的小地图位置。</summary>
    private static ImageRegion CreateFrame(MapTypes mapType, int centerX, int centerY)
    {
        // 小地图 1 像素对应 260 / 156 个 1024 级底图像素，212 像素对应 353
        const int size = 353;
        using var baseMap = new Mat(Global.Absolute($@"Assets\Map\{mapType}\{mapType}_0_1024.png"), ImreadModes.Color);
        using var view = new Mat(baseMap, new Rect(centerX - size / 2, centerY - size / 2, size, size));
        var area = MapAssets.MimiMapRect1080P;
        using var miniMap = view.Resize(area.Size, interpolation: InterpolationFlags.Area);
        var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
        using var target = new Mat(frame, area);
        miniMap.CopyTo(target);
        return new ImageRegion(frame, 0, 0);
    }
}
