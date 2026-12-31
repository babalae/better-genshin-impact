using System;
using System.Globalization;
using System.Windows.Data;

namespace BetterGenshinImpact.View.Converters;

/// <summary>
/// 由滚动区域的可见高度得到内容的最大高度，让一组内容不用滚动就能看全。
/// 参数为“页面的上下边距,最小高度”：窗口很矮时不再继续压缩，改为滚动查看。
/// </summary>
[ValueConversion(typeof(double), typeof(double))]
public sealed class ViewportMaxHeightConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var numbers = ((string)parameter!).Split(',');
        return Math.Max((value as double? ?? 0) - double.Parse(numbers[0], CultureInfo.InvariantCulture),
            double.Parse(numbers[1], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 只用于单向显示，不支持反向换算。
    /// </summary>
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
