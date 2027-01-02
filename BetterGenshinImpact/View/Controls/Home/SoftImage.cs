using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace BetterGenshinImpact.View.Controls.Home;

/// <summary>
/// 得到一张图片的大致颜色：缩小后模糊，放大显示时是柔和的色块。
/// 只在换图时计算一次，不使用 BlurEffect，显示期间没有额外开销
/// </summary>
internal static class SoftImage
{
    /// <summary>
    /// 结果的宽度，单位为像素。只需要颜色，不需要细节
    /// </summary>
    private const int Width = 96;

    /// <summary>
    /// 模糊的程度，单位为结果的像素
    /// </summary>
    private const double Sigma = 8;

    /// <summary>
    /// 鲜艳程度，1 为不变。模糊会让颜色互相抵消而发灰，补回一些
    /// </summary>
    private const double Saturation = 1.4;

    /// <summary>
    /// 已经算过的图片，几处界面共用同一份，随原图一起释放
    /// </summary>
    private static readonly ConditionalWeakTable<BitmapSource, Task<BitmapSource>> Cache = [];

    /// <summary>
    /// 取得图片的大致颜色，在 UI 线程上调用，计算不占用 UI 线程
    /// </summary>
    public static Task<BitmapSource> GetAsync(BitmapSource source) => Cache.GetValue(source, static image =>
    {
        if (!image.IsFrozen && image.CanFreeze)
        {
            // 冻结后才能在其他线程上读取
            image.Freeze();
        }

        return image.IsFrozen ? Task.Run(() => Create(image)) : Task.FromResult(Create(image));
    });

    /// <summary>
    /// 缩小、模糊，再让颜色鲜艳一些
    /// </summary>
    private static BitmapSource Create(BitmapSource source)
    {
        var scale = (double)Width / source.PixelWidth;
        var small = new FormatConvertedBitmap(new TransformedBitmap(source, new ScaleTransform(scale, scale)), PixelFormats.Bgr24, null, 0);
        var stride = small.PixelWidth * 3;
        var pixels = new byte[stride * small.PixelHeight];
        small.CopyPixels(pixels, stride, 0);

        using var mat = Mat.FromPixelData(small.PixelHeight, small.PixelWidth, MatType.CV_8UC3, pixels);
        // 边缘向外延伸，避免四周发暗
        Cv2.GaussianBlur(mat, mat, new Size(0, 0), Sigma, Sigma, BorderTypes.Replicate);
        // 让每个像素远离自己的灰度
        const double b = 0.114 * (1 - Saturation), g = 0.587 * (1 - Saturation), r = 0.299 * (1 - Saturation);
        using var matrix = Mat.FromArray(new[,] { { b + Saturation, g, r }, { b, g + Saturation, r }, { b, g, r + Saturation } });
        Cv2.Transform(mat, mat, matrix);

        var result = BitmapSource.Create(small.PixelWidth, small.PixelHeight, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
        result.Freeze();
        return result;
    }
}
