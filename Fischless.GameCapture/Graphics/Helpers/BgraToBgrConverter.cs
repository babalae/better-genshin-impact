using System.Runtime.Intrinsics;
using OpenCvSharp;

namespace Fischless.GameCapture.Graphics.Helpers;

/// <summary>
/// BGRA 转 BGR，只在调用线程上执行。
/// 截图每秒转换几十次，OpenCV 的 CvtColor 每次都会唤醒全部核心，线程池空转的开销远大于转换本身：
/// 20 线程的处理器上实测占用 56%～149% 的单核时间，单线程为 13%～15%，帧率不变
/// </summary>
public static unsafe class BgraToBgrConverter
{
    /// <summary>一次处理的像素数，对应一个 128 位向量</summary>
    private const int PixelsPerStep = 4;

    /// <summary>
    /// 转换整张图
    /// </summary>
    /// <param name="bgra">源图，CV_8UC4，行间可以有空隙</param>
    /// <param name="bgr">目标图，CV_8UC3，尺寸与源图相同</param>
    public static void Convert(Mat bgra, Mat bgr)
    {
        if (bgra.Type() != MatType.CV_8UC4 || bgr.Type() != MatType.CV_8UC3 || bgra.Size() != bgr.Size())
        {
            throw new ArgumentException("源图应为 CV_8UC4，目标图应为尺寸相同的 CV_8UC3");
        }

        for (var y = 0; y < bgra.Rows; y++)
        {
            ConvertRow((byte*)bgra.Ptr(y), (byte*)bgr.Ptr(y), bgra.Cols);
        }
    }

    /// <summary>
    /// 转换一行
    /// </summary>
    private static void ConvertRow(byte* source, byte* target, int width)
    {
        // 去掉每个像素的第 4 个字节，12 个有效字节移到前面，最后 4 个字节填 0
        var dropAlpha = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 255, 255, 255, 255);
        var x = 0;

        // 每次写 16 字节、前进 12 字节，多写的 4 字节由下一次覆盖；末尾留出余量，避免写出这一行
        for (; x + PixelsPerStep * 2 <= width; x += PixelsPerStep)
        {
            Vector128.Shuffle(Vector128.Load(source + x * 4), dropAlpha).Store(target + x * 3);
        }

        for (; x < width; x++)
        {
            target[x * 3] = source[x * 4];
            target[x * 3 + 1] = source[x * 4 + 1];
            target[x * 3 + 2] = source[x * 4 + 2];
        }
    }
}
