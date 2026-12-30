using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// 让内容保持 16:9，在可用的宽度和高度内尽量大。自身大小与内容相同，外层不要拉伸，否则两侧会留空
/// </summary>
public sealed class AspectRatioBox : Decorator
{
    /// <summary>
    /// 游戏画面的宽高比
    /// </summary>
    private const double Ratio = 16d / 9d;

    /// <summary>
    /// 内容实际显示的宽度，单位为屏幕像素。由控件写入，绑定到数据源后可据此选择图片的清晰度
    /// </summary>
    public static readonly DependencyProperty PixelWidthProperty = DependencyProperty.Register(
        nameof(PixelWidth), typeof(int), typeof(AspectRatioBox), new PropertyMetadata(0));

    /// <inheritdoc cref="PixelWidthProperty" />
    public int PixelWidth
    {
        get => (int)GetValue(PixelWidthProperty);
        set => SetValue(PixelWidthProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size constraint)
    {
        var size = Fit(constraint);
        Child?.Measure(size);
        return size;
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = Fit(arrangeSize);
        Child?.Arrange(new Rect(new Point((arrangeSize.Width - size.Width) / 2, (arrangeSize.Height - size.Height) / 2), size));
        SetCurrentValue(PixelWidthProperty, (int)Math.Ceiling(size.Width * VisualTreeHelper.GetDpi(this).DpiScaleX));
        return arrangeSize;
    }

    /// <summary>
    /// 可用空间内最大的 16:9；宽高都没有限制时为 0
    /// </summary>
    private static Size Fit(Size available)
    {
        var width = Math.Min(available.Width, available.Height * Ratio);
        return double.IsFinite(width) ? new Size(width, width / Ratio) : default;
    }
}
