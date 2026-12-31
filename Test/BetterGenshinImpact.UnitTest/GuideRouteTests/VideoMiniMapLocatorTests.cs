using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GuideRoute.Locating;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;
using OpenCvSharp;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>视频画面中小地图的检测与定位。</summary>
public sealed class VideoMiniMapLocatorTests(ITestOutputHelper output)
{
    /// <summary>按时间返回固定的框，并记录检测次数。</summary>
    private sealed class FakeDetector(Func<Rect?> detect) : IVideoMiniMapDetector
    {
        /// <summary>检测次数。</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        public bool IsAvailable => true;

        /// <inheritdoc />
        public Rect? Detect(Mat frame)
        {
            Calls++;
            return detect();
        }
    }

    /// <summary>模型尚未随资源包发布，缺失时跳过。</summary>
    private bool HasFile(string path)
    {
        var exists = File.Exists(Global.Absolute(path));
        if (!exists)
        {
            output.WriteLine($"{path} 不存在，跳过");
        }

        return exists;
    }

    [Theory]
    // 没有贴边：以中心为准
    [InlineData(100, 50, 500, 490, 100, 45, 500)]
    // 圆的上方被裁掉：从下边往回量
    [InlineData(4, 0, 500, 472, 4, -28, 500)]
    // 左上都贴边
    [InlineData(0, 0, 650, 630, 0, -20, 650)]
    // 贴着右边
    [InlineData(1700, 100, 220, 260, 1700, 100, 260)]
    public void RestoreSquare_RecoversClippedCircle(int x, int y, int width, int height, int left, int top, int size)
    {
        Assert.Equal(new Rect(left, top, size, size), YoloMiniMapDetector.RestoreSquare(new Rect(x, y, width, height), new Size(1920, 1080)));
    }

    /// <summary>作者把小地图放大到左上角，并且上方被裁掉一部分，位置仍与原图一致。</summary>
    [Fact]
    public void Locate_EnlargedAndClippedMiniMap_ReturnsSamePosition()
    {
        if (!HasFile(@"Assets\Model\Map\minimap_classify.onnx"))
        {
            return;
        }

        using var screenshot = MapMaskTestImages.Load("minimap-city");
        using var source = new Mat(screenshot, MapAssets.MimiMapRect1080P);
        using var enlarged = source.Resize(new Size(560, 560), interpolation: InterpolationFlags.Cubic);
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Gray);
        const int hidden = 12;
        using (var visible = new Mat(enlarged, new Rect(0, hidden, 560, 560 - hidden)))
        using (var target = new Mat(frame, new Rect(0, 0, 560, 560 - hidden)))
        {
            visible.CopyTo(target);
        }

        var detector = new FakeDetector(() => new Rect(0, -hidden, 560, 560));
        var locator = new VideoMiniMapLocator(detector, new VideoMiniMapStore());
        for (var i = 0; i < 4; i++)
        {
            var sample = locator.Locate(frame, 100 + i * 0.5);
            Assert.NotNull(sample.Position);
            Assert.Equal(MapTypes.Teyvat, sample.Position.Value.MapType);
            Assert.InRange(sample.Position.Value.Point.X, 24350, 24362);
            Assert.InRange(sample.Position.Value.Point.Y, 4724, 4736);
        }

        // 相邻画面沿用同一个位置，不重复检测
        Assert.Equal(1, detector.Calls);
        locator.Locate(frame, 106);
        Assert.Equal(2, detector.Calls);
    }

    /// <summary>视频开头是传送界面，之后出现作者放大并裁掉边缘的城区小地图，仍能定位。城区本身是 3 倍，裁边后超过 3.3 倍。</summary>
    [Theory]
    [InlineData(1.07)]
    [InlineData(1.14)]
    public void Locate_CroppedCityMiniMapAfterTeleportScreen_ReturnsPosition(double zoom)
    {
        if (!HasFile(@"Assets\Model\Map\minimap_classify.onnx"))
        {
            return;
        }

        // 只保留中间一部分再放大，与视频作者的做法相同
        using var screenshot = MapMaskTestImages.Load("minimap-city");
        var rect = MapAssets.MimiMapRect1080P;
        var margin = (int)Math.Round((rect.Width - rect.Width / zoom) / 2);
        using var center = new Mat(screenshot, new Rect(rect.X + margin, rect.Y + margin, rect.Width - margin * 2, rect.Height - margin * 2));
        using var enlarged = center.Resize(new Size(568, 568), interpolation: InterpolationFlags.Cubic);
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Gray);
        using (var target = new Mat(frame, new Rect(0, 0, 568, 568)))
        {
            enlarged.CopyTo(target);
        }

        // 前几帧在传送界面，没有小地图
        var calls = 0;
        var locator = new VideoMiniMapLocator(new FakeDetector(() => ++calls <= 6 ? null : new Rect(0, 0, 568, 568)), new VideoMiniMapStore());
        for (var i = 0; i < 6; i++)
        {
            Assert.False(locator.Locate(frame, i * 0.5).HasMiniMap);
        }

        for (var i = 6; i < 9; i++)
        {
            var sample = locator.Locate(frame, i * 0.5);
            Assert.NotNull(sample.Position);
            Assert.InRange(sample.Position.Value.Point.X, 24350, 24362);
            Assert.InRange(sample.Position.Value.Point.Y, 4724, 4736);
        }
    }

    [Fact]
    public void Locate_NoMiniMap_SkipsMatchingAndDetectsEveryFrame()
    {
        using var frame = new Mat(108, 192, MatType.CV_8UC3, Scalar.Black);
        var detector = new FakeDetector(() => null);
        var locator = new VideoMiniMapLocator(detector, new VideoMiniMapStore());
        for (var i = 0; i < 3; i++)
        {
            var sample = locator.Locate(frame, i * 0.5);
            Assert.Null(sample.Position);
            Assert.False(sample.HasMiniMap);
        }

        Assert.Equal(3, detector.Calls);
    }

    /// <summary>真实模型：没有放大的小地图使用准确位置。</summary>
    [Fact]
    public void YoloDetector_GameScreenshot_FindsMiniMap()
    {
        if (!HasFile(BgiOnnxModel.MiniMapDetect.ModelRelativePath))
        {
            return;
        }

        using var detector = new YoloMiniMapDetector(() =>
            new BgiOnnxSessionFactory(new FakeLogger<BgiOnnxFactory>(), ResolvedInferenceRuntime.Cpu()).CreateYoloPredictor(BgiOnnxModel.MiniMapDetect));
        using var screenshot = MapMaskTestImages.Load("minimap-city");
        var box = detector.Detect(screenshot);
        output.WriteLine($"{box}");
        Assert.Equal(MapAssets.MimiMapRect1080P, box);

        using var blank = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.DarkGreen);
        Assert.Null(detector.Detect(blank));
    }
}
