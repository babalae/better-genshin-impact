using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;
using OpenCvSharp;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>从真实游戏截图识别镜头朝向。</summary>
public sealed class CameraAngleReaderTests(ITestOutputHelper output)
{
    /// <summary>不同分辨率的同一画面，结果一致。</summary>
    [Fact]
    public void Read_DifferentResolutions_ReturnsSameAngle()
    {
        using var reader = new CameraAngleReader();
        using var screenshot = MapMaskTestImages.Load("minimap-city");
        using var expected = reader.Read(screenshot);
        Assert.NotNull(expected);
        output.WriteLine($"1080P: {expected.Angle} {expected.Confidence}");
        Assert.InRange(expected.Confidence, 0.5f, 1.1f);
        foreach (var size in new[] { new Size(3840, 2160), new Size(2560, 1440), new Size(1600, 900), new Size(1280, 720) })
        {
            using var frame = screenshot.Resize(size, interpolation: size.Width > 1920 ? InterpolationFlags.Cubic : InterpolationFlags.Area);
            using var view = reader.Read(frame);
            Assert.NotNull(view);
            output.WriteLine($"{size}: {view.Angle} {view.Confidence}");
            Assert.InRange(PointerMath.Normalize(view.Angle - expected.Angle), -3, 3);
            Assert.Equal(new Size(212, 212), view.MiniMap.Size());
        }
    }

    [Fact]
    public void Read_NativeUhd_FindsMainUi()
    {
        using var reader = new CameraAngleReader();
        using var screenshot = MapMaskTestImages.Load("minimap-city-4k");
        using var view = reader.Read(screenshot);
        Assert.NotNull(view);
        output.WriteLine($"{view.Angle} {view.Confidence}");
        Assert.InRange(view.Confidence, 0.5f, 1.1f);
    }

    [Fact]
    public void Read_NotInMainUi_ReturnsNull()
    {
        using var reader = new CameraAngleReader();
        using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.DarkGreen);
        Assert.Null(reader.Read(frame));
    }
}
