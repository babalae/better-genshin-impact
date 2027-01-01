using System.Windows;
using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>占满可用宽度，高度按宽度的比例决定；用于图片卡片和横幅，图片载入前后高度不变。</summary>
public sealed class RatioBox : Decorator
{
    /// <summary><see cref="Ratio"/> 的依赖属性。</summary>
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(nameof(Ratio), typeof(double),
        typeof(RatioBox), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>高度与宽度之比，默认为 1，也就是正方形。</summary>
    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsFinite(constraint.Width)) return base.MeasureOverride(constraint);
        var size = new Size(constraint.Width, constraint.Width * Ratio);
        Child?.Measure(size);
        return size;
    }
}
