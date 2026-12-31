using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BetterGenshinImpact.Helpers.Ui;

/// <summary>读取剪贴板内容中的图片：截图等图片内容，或在资源管理器中复制的图片文件。</summary>
public static class DataObjectImages
{
    /// <summary>JPEG 质量，小字仍然清楚。</summary>
    private const int JpegQuality = 90;

    /// <summary>支持的图片文件。</summary>
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    /// <summary>是否应当作为图片粘贴；同时有文字时（例如从表格复制）仍粘贴文字。</summary>
    /// <param name="data">剪贴板内容。</param>
    public static bool HasImages(IDataObject data)
        => !data.GetDataPresent(DataFormats.UnicodeText) && (GetFiles(data).Any() || data.GetDataPresent(DataFormats.Bitmap));

    /// <summary>读取全部图片并转换为 JPEG，不保留透明部分。</summary>
    /// <param name="data">剪贴板内容。</param>
    /// <param name="maxSize">最大边长，超过时等比缩小。</param>
    /// <exception cref="Exception">文件不能读取，或不是有效的图片。</exception>
    public static IReadOnlyList<byte[]> ReadAsJpeg(IDataObject data, int maxSize)
    {
        var files = GetFiles(data).ToArray();
        return files.Length > 0 ? files.Select(file => Encode(ReadFile(file), maxSize)).ToArray()
            : data.GetData(DataFormats.Bitmap) is BitmapSource image ? [Encode(image, maxSize)] : [];
    }

    /// <summary>复制的图片文件；复制的不是文件时为空。</summary>
    private static IEnumerable<string> GetFiles(IDataObject data)
        => (data.GetData(DataFormats.FileDrop) as string[] ?? []).Where(file => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));

    /// <summary>读取图片文件，读完就关闭。</summary>
    private static BitmapSource ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    /// <summary>缩小并转换为 JPEG。</summary>
    private static byte[] Encode(BitmapSource image, int maxSize)
    {
        // 部分软件放进剪贴板的图片透明度全为 0，要先去掉透明度再缩小
        BitmapSource result = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        var scale = (double)maxSize / Math.Max(image.PixelWidth, image.PixelHeight);
        if (scale < 1)
        {
            result = new TransformedBitmap(result, new ScaleTransform(scale, scale));
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(result));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
