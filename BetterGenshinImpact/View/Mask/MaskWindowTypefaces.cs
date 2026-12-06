using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 遮罩绘制层共用的字体与文化信息
/// </summary>
internal static class MaskWindowTypefaces
{
    /// <summary>
    /// 文字排版使用的文化信息
    /// </summary>
    public static readonly CultureInfo TextCulture = CultureInfo.GetCultureInfo("zh-cn");

    /// <summary>
    /// 界面字体（与主程序 TextThemeFontFamily 一致）
    /// </summary>
    public static readonly Lazy<Typeface> Text = new(CreateTextTypeface);

    /// <summary>
    /// 加粗的界面字体（字体缺少粗体字形时由 WPF 模拟加粗）
    /// </summary>
    public static readonly Lazy<Typeface> BoldText = new(() =>
        new Typeface(Text.Value.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));

    /// <summary>
    /// 数字字体（Fgi），用于技能 CD 等数字显示
    /// </summary>
    public static readonly Lazy<Typeface> Numeric = new(CreateNumericTypeface);

    private static Typeface CreateTextTypeface()
    {
        if (Application.Current?.TryFindResource("TextThemeFontFamily") is FontFamily fontFamily)
        {
            return fontFamily.GetTypefaces().First();
        }

        return new FontFamily("Microsoft Yahei UI").GetTypefaces().First();
    }

    private static Typeface CreateNumericTypeface()
    {
        try
        {
            var fgi = new FontFamily(new Uri("pack://application:,,,/"), "./Resources/Fonts/Fgi-Regular.ttf#Fgi-Regular")
                .GetTypefaces()
                .First();
            return new Typeface(fgi.FontFamily, fgi.Style, FontWeights.Medium, fgi.Stretch);
        }
        catch
        {
            return Text.Value;
        }
    }
}
