using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using OpenCvSharp;

namespace Fischless.GameCapture.Graphics.Helpers;

/// <summary>
/// 视频画面的像素格式。网页版云原神页面用编号传递格式，修改时要同步 ys-video-stream.js
/// </summary>
public enum VideoFrameFormat
{
    /// <summary>亮度平面 + 交错的色度平面，硬件解码的输出</summary>
    Nv12 = 0,

    /// <summary>亮度平面 + 两个色度平面，软件解码的输出</summary>
    I420 = 1,

    /// <summary>每像素 4 字节，由浏览器转换得到</summary>
    Bgra = 2,
}

/// <summary>
/// 把视频画面转成识图使用的 BGR。YUV 按 BT.709 有限范围转换；
/// OpenCV 的 YUV 转换使用 BT.601，颜色会偏，而且会占用全部核心，所以不使用
/// </summary>
public static unsafe class VideoFrameConverter
{
    /// <summary>YUV 转 RGB 的系数，放大 8192 倍：亮度、蓝色的 U、红色的 V、绿色的 U、绿色的 V</summary>
    private const short LumaScale = 9539, BlueU = 17305, RedV = 14686, GreenU = 1747, GreenV = 4366;

    /// <summary>中间结果保留 4 位小数，加上这个值实现四舍五入</summary>
    private const short Rounding = 8;

    /// <summary>向量每次处理 16 个像素；写入时会多写 4 字节，因此剩余像素要多留 2 个</summary>
    private const int PixelsPerStep = 16, PixelsRequired = 18;

    /// <summary>
    /// 一帧画面占用的字节数。行间没有空隙，奇数尺寸的色度向上取整
    /// </summary>
    public static long GetByteSize(VideoFrameFormat format, int width, int height)
        => format == VideoFrameFormat.Bgra
            ? (long)width * height * 4
            : (long)width * height + (long)((width + 1) / 2) * ((height + 1) / 2) * 2;

    /// <summary>
    /// 转换一帧画面，在调用线程上执行
    /// </summary>
    /// <param name="format">像素格式</param>
    /// <param name="data">画面数据，长度应为 <see cref="GetByteSize"/></param>
    /// <param name="bgr">目标图，CV_8UC3，尺寸与画面相同</param>
    public static void ToBgr(VideoFrameFormat format, byte* data, Mat bgr)
    {
        int width = bgr.Cols, height = bgr.Rows;
        if (format == VideoFrameFormat.Bgra)
        {
            using var bgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, (nint)data);
            BgraToBgrConverter.Convert(bgra, bgr);
            return;
        }

        var chromaWidth = (width + 1) / 2;
        var chroma = data + (long)width * height;
        var vPlane = chroma + (long)chromaWidth * ((height + 1) / 2);
        Span<byte> interleaved = format == VideoFrameFormat.I420 ? new byte[chromaWidth * 2] : [];
        fixed (byte* buffer = interleaved)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y / 2;
                var uv = chroma + (long)row * chromaWidth * 2;
                if (format == VideoFrameFormat.I420)
                {
                    // 两行亮度共用一行色度，只在偶数行合并
                    if (y % 2 == 0)
                    {
                        Interleave(chroma + (long)row * chromaWidth, vPlane + (long)row * chromaWidth, buffer, chromaWidth);
                    }

                    uv = buffer;
                }

                ConvertRow(data + (long)y * width, uv, (byte*)bgr.Ptr(y), width);
            }
        }
    }

    /// <summary>
    /// 把 U、V 两行合并成 NV12 的交错排列
    /// </summary>
    private static void Interleave(byte* u, byte* v, byte* target, int count)
    {
        for (var i = 0; i < count; i++)
        {
            target[i * 2] = u[i];
            target[i * 2 + 1] = v[i];
        }
    }

    /// <summary>
    /// 转换一行 NV12，色度直接取所在的采样点，不做插值
    /// </summary>
    private static void ConvertRow(byte* luma, byte* chroma, byte* target, int width)
    {
        var x = 0;
        if (Ssse3.IsSupported)
        {
            for (; x + PixelsRequired <= width; x += PixelsPerStep)
            {
                ConvertStep(luma + x, chroma + x, target + x * 3);
            }
        }

        for (; x < width; x++)
        {
            int u = chroma[x & ~1] - 128, v = chroma[(x & ~1) + 1] - 128;
            var y = Scale(Math.Max(luma[x] - 16, 0), LumaScale) + Rounding;
            target[x * 3] = ToByte(y + Scale(u, BlueU));
            target[x * 3 + 1] = ToByte(y - Scale(u, GreenU) - Scale(v, GreenV));
            target[x * 3 + 2] = ToByte(y + Scale(v, RedV));
        }
    }

    /// <summary>乘以系数，保留 4 位小数，与向量版本的结果相同</summary>
    private static int Scale(int value, short scale) => (value << 7) * scale >> 16;

    /// <summary>去掉小数并限制在 0～255</summary>
    private static byte ToByte(int value) => (byte)Math.Clamp(value >> 4, 0, 255);

    /// <summary>
    /// 转换 16 个像素
    /// </summary>
    private static void ConvertStep(byte* luma, byte* chroma, byte* target)
    {
        const byte none = 128;
        var zero = Vector128<byte>.Zero;
        var center = Vector128.Create((short)128);

        // 扩展成 16 位并左移 7 位，乘法取高 16 位后正好留下 4 位小数
        var y = Sse2.SubtractSaturate(Vector128.Load(luma), Vector128.Create((byte)16));
        var yLow = ScaleLuma(Sse2.UnpackLow(y, zero));
        var yHigh = ScaleLuma(Sse2.UnpackHigh(y, zero));

        // 每个色度采样供左右两个像素使用
        var uv = Vector128.Load(chroma);
        var uLow = Chroma(Vector128.Create(0, none, 0, none, 2, none, 2, none, 4, none, 4, none, 6, none, 6, none));
        var uHigh = Chroma(Vector128.Create(8, none, 8, none, 10, none, 10, none, 12, none, 12, none, 14, none, 14, none));
        var vLow = Chroma(Vector128.Create(1, none, 1, none, 3, none, 3, none, 5, none, 5, none, 7, none, 7, none));
        var vHigh = Chroma(Vector128.Create(9, none, 9, none, 11, none, 11, none, 13, none, 13, none, 15, none, 15, none));

        var blue = Pack(yLow + Multiply(uLow, BlueU), yHigh + Multiply(uHigh, BlueU));
        var green = Pack(yLow - Multiply(uLow, GreenU) - Multiply(vLow, GreenV),
            yHigh - Multiply(uHigh, GreenU) - Multiply(vHigh, GreenV));
        var red = Pack(yLow + Multiply(vLow, RedV), yHigh + Multiply(vHigh, RedV));

        // 先排成 BGR0，再去掉每个像素的第 4 个字节。每次写 16 字节、前进 12 字节，多写的部分由下一次覆盖
        var bgLow = Sse2.UnpackLow(blue, green).AsUInt16();
        var bgHigh = Sse2.UnpackHigh(blue, green).AsUInt16();
        var rLow = Sse2.UnpackLow(red, zero).AsUInt16();
        var rHigh = Sse2.UnpackHigh(red, zero).AsUInt16();
        Store(Sse2.UnpackLow(bgLow, rLow), 0);
        Store(Sse2.UnpackHigh(bgLow, rLow), 12);
        Store(Sse2.UnpackLow(bgHigh, rHigh), 24);
        Store(Sse2.UnpackHigh(bgHigh, rHigh), 36);
        return;

        static Vector128<short> Multiply(Vector128<short> value, short scale) => Sse2.MultiplyHigh(value, Vector128.Create(scale));

        static Vector128<short> ScaleLuma(Vector128<byte> value)
            => Multiply(Sse2.ShiftLeftLogical(value.AsInt16(), 7), LumaScale) + Vector128.Create(Rounding);

        Vector128<short> Chroma(Vector128<byte> order)
            => Sse2.ShiftLeftLogical(Ssse3.Shuffle(uv, order).AsInt16() - center, 7);

        static Vector128<byte> Pack(Vector128<short> low, Vector128<short> high)
            => Sse2.PackUnsignedSaturate(Sse2.ShiftRightArithmetic(low, 4), Sse2.ShiftRightArithmetic(high, 4));

        void Store(Vector128<ushort> bgrx, int offset)
            => Ssse3.Shuffle(bgrx.AsByte(), Vector128.Create(0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, none, none, none, none))
                .Store(target + offset);
    }
}
