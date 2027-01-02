using Fischless.GameCapture.Graphics.Helpers;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.CaptureTests;

/// <summary>网页版云原神视频画面转 BGR。</summary>
public unsafe class VideoFrameConverterTests
{
    /// <summary>与 BT.709 公式逐像素比较，误差不超过 1；包含奇数尺寸和不能被向量整除的宽度。</summary>
    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(1280, 720)]
    [InlineData(854, 480)]
    [InlineData(35, 7)]
    [InlineData(18, 2)]
    [InlineData(1, 1)]
    public void ToBgr_Nv12MatchesBt709(int width, int height)
    {
        var data = RandomFrame(VideoFrameFormat.Nv12, width, height);
        using var bgr = Convert(VideoFrameFormat.Nv12, data, width, height);

        var chromaStride = (width + 1) / 2 * 2;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var chroma = width * height + y / 2 * chromaStride + x / 2 * 2;
                var luma = 1.164384 * Math.Max(data[y * width + x] - 16, 0);
                double u = data[chroma] - 128, v = data[chroma + 1] - 128;
                var actual = bgr.Get<Vec3b>(y, x);
                var error = Math.Max(Math.Abs(Clamp(luma + 2.112402 * u) - actual.Item0), Math.Max(
                    Math.Abs(Clamp(luma - 0.213249 * u - 0.532909 * v) - actual.Item1),
                    Math.Abs(Clamp(luma + 1.792741 * v) - actual.Item2)));
                Assert.True(error <= 1, $"({x}, {y}) 误差 {error}");
            }
        }

        static double Clamp(double value) => Math.Clamp(value, 0, 255);
    }

    /// <summary>软件解码的 I420 与内容相同的 NV12 结果一致。</summary>
    [Theory]
    [InlineData(1280, 720)]
    [InlineData(35, 7)]
    public void ToBgr_I420MatchesNv12(int width, int height)
    {
        var nv12 = RandomFrame(VideoFrameFormat.Nv12, width, height);
        var i420 = (byte[])nv12.Clone();
        int luma = width * height, chroma = (width + 1) / 2 * ((height + 1) / 2);
        for (var i = 0; i < chroma; i++)
        {
            i420[luma + i] = nv12[luma + i * 2];
            i420[luma + chroma + i] = nv12[luma + i * 2 + 1];
        }

        using var expected = Convert(VideoFrameFormat.Nv12, nv12, width, height);
        using var actual = Convert(VideoFrameFormat.I420, i420, width, height);
        Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.INF));
    }

    /// <summary>向量处理的像素与逐个处理的结果完全相同，画面右侧不会出现色差。</summary>
    [Fact]
    public void ToBgr_VectorMatchesScalar()
    {
        const int width = 66, block = 16;
        var data = RandomFrame(VideoFrameFormat.Nv12, width, 2);
        using var whole = Convert(VideoFrameFormat.Nv12, data, width, 2);
        for (var x = 0; x + block <= width; x += block)
        {
            // 16 像素宽不满足向量处理的条件，全部逐个处理
            var part = new[] { 0, 1, 2 }.SelectMany(row => data.Skip(row * width + x).Take(block)).ToArray();
            using var expected = Convert(VideoFrameFormat.Nv12, part, block, 2);
            using var actual = whole[new Rect(x, 0, block, 2)];
            Assert.Equal(0, Cv2.Norm(expected, actual, NormTypes.INF));
        }
    }

    /// <summary>生成一帧随机画面。</summary>
    private static byte[] RandomFrame(VideoFrameFormat format, int width, int height)
    {
        var data = new byte[VideoFrameConverter.GetByteSize(format, width, height)];
        new Random(width).NextBytes(data);
        return data;
    }

    /// <summary>转换画面，并检查没有写到目标图之外。</summary>
    private static Mat Convert(VideoFrameFormat format, byte[] data, int width, int height)
    {
        using var canvas = new Mat(height + 1, width, MatType.CV_8UC3, Scalar.All(77));
        using var target = canvas[new Rect(0, 0, width, height)];
        fixed (byte* pointer = data)
        {
            VideoFrameConverter.ToBgr(format, pointer, target);
        }

        using var guard = canvas[new Rect(0, height, width, 1)];
        using var expected = new Mat(guard.Size(), guard.Type(), Scalar.All(77));
        Assert.Equal(0, Cv2.Norm(expected, guard, NormTypes.INF));
        return target.Clone();
    }
}
