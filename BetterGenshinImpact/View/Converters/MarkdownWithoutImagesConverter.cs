using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace BetterGenshinImpact.View.Converters;

/// <summary>
/// 把 Markdown 中的图片改成普通链接，用于显示模型写出的内容：图片会自动联网加载，
/// 模型受日志等内容诱导时可能借图片地址把对话内容发送出去。
/// </summary>
public sealed partial class MarkdownWithoutImagesConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string text ? ImageStartRegex().Replace(text, "[") : null;

    /// <summary>图片的开头；连续的感叹号一起去掉，避免只去掉一个后又成为图片。</summary>
    [GeneratedRegex(@"!+\[")]
    private static partial Regex ImageStartRegex();

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
