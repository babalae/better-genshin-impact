using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Model.Area.Converter;
using BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests.OCRTests;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.CommonTests;

[Collection("Init Collection")]
public class ResinRecognitionTests
{
    private readonly PaddleFixture _paddle;

    public ResinRecognitionTests(PaddleFixture paddle)
    {
        _paddle = paddle;
    }

    /// <summary>
    /// 顶栏右侧深境螺旋、幻想真境剧诗进度文本长短不同时，都应正确识别原粹树脂数量
    /// </summary>
    [Theory]
    [InlineData(@"BigMap\ResinTopBar_TheaterNotStarted.png", 150, 1228)]
    [InlineData(@"BigMap\ResinTopBar_TheaterAct10.png", 125, 1104)]
    [InlineData(@"BigMap\ResinTopBar_TheaterNotStarted.png", 150, 1228, "V4")]
    [InlineData(@"BigMap\ResinTopBar_TheaterAct10.png", 125, 1104, "V4")]
    public void RecognizeInBigMapTopBar_VariousTopBarLayouts_ShouldBeRight(
        string screenshot1080p, int expectedCurrent, int expectedIconLeft, string ocrVersion = "V5")
    {
        using var mat = new Mat(@$"..\..\..\Assets\{screenshot1080p}");
        using var capture = new ImageRegion(mat, 0, 0, converter: new ScaleConverter(1d));
        var systemInfo = new FakeSystemInfo(new Vanara.PInvoke.RECT(0, 0, mat.Width, mat.Height), 1);

        var result = ResinRecognition.RecognizeInBigMapTopBar(
            capture, systemInfo, _paddle.Get(version: ocrVersion), new FakeLogger<ResinRecognitionTests>());

        Assert.NotNull(result);
        Assert.Equal(expectedCurrent, result.Value.Current);
        Assert.Equal(200, result.Value.Max);
        Assert.Equal(0, result.Value.Condensed);
        Assert.InRange(result.Value.OriginalIconRect.X, expectedIconLeft - 2, expectedIconLeft + 2);
    }
}
