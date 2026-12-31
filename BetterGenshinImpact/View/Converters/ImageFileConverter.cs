using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace BetterGenshinImpact.View.Converters;

/// <summary>
/// 读取图片文件，读完就关闭，不影响删除。参数为最大高度，显示小图时用来节省内存；没有参数时按原始大小读取。
/// 文件不存在或已损坏时为 null。
/// </summary>
public sealed class ImageFileConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (parameter is string text)
            {
                // 指定的高度大于原图时会放大，所以先看原图的高度
                var height = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelHeight;
                image.DecodePixelHeight = Math.Min(height, int.Parse(text, CultureInfo.InvariantCulture));
                stream.Position = 0;
            }

            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
