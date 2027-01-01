using Fischless.GameCapture.Graphics.Helpers;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.CaptureTests;

/// <summary>截图颜色转换：结果必须与 OpenCV 完全一致。</summary>
public class BgraToBgrConverterTests
{
    /// <summary>不同宽度（含不能被向量整除的）以及行间有空隙的源图。</summary>
    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1921, 7)]
    [InlineData(9, 5)]
    [InlineData(8, 3)]
    [InlineData(3, 2)]
    [InlineData(1, 1)]
    public void Convert_MatchesOpenCv(int width, int height)
    {
        // 从更大的图里截取，使源图和目标图的行间都有空隙
        using var source = new Mat(height + 4, width + 13, MatType.CV_8UC4);
        Cv2.Randu(source, Scalar.All(0), Scalar.All(256));
        using var bgra = source[new Rect(5, 2, width, height)];
        using var target = new Mat(height + 2, width + 6, MatType.CV_8UC3, Scalar.All(77));
        using var bgr = target[new Rect(3, 1, width, height)];
        using var expected = bgra.CvtColor(ColorConversionCodes.BGRA2BGR);

        BgraToBgrConverter.Convert(bgra, bgr);

        Assert.Equal(0, Cv2.Norm(expected, bgr, NormTypes.INF));
        // 没有写到目标区域之外
        bgr.SetTo(Scalar.All(77));
        using var untouched = new Mat(target.Size(), target.Type(), Scalar.All(77));
        Assert.Equal(0, Cv2.Norm(untouched, target, NormTypes.INF));
    }
}
