using System;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 文字面板预览：在遮罩编辑模式下以示例文本展示面板外观，与运行时绘制层使用同一套绘制实现。
/// 元素自身的范围即展示区域，面板贴住左上角按内容收缩
/// </summary>
public sealed class MaskWindowTextPanelPreview : FrameworkElement
{
    public static readonly DependencyProperty TitleProperty = Register(nameof(Title), typeof(string), null);

    public static readonly DependencyProperty MarkupTextProperty = Register(nameof(MarkupText), typeof(string), string.Empty);

    public static readonly DependencyProperty PanelForegroundProperty = Register(nameof(PanelForeground), typeof(Color), Colors.White);

    public static readonly DependencyProperty PanelBackgroundProperty = Register(nameof(PanelBackground), typeof(Color), Color.FromArgb(0xD9, 0, 0, 0));

    public static readonly DependencyProperty PanelAccentProperty = Register(nameof(PanelAccent), typeof(Color), Colors.Gold);

    public static readonly DependencyProperty PanelFontSizeProperty = Register(nameof(PanelFontSize), typeof(double), 26d);

    public MaskWindowTextPanelPreview()
    {
        IsHitTestVisible = false;
    }

    /// <summary>
    /// 标题
    /// </summary>
    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>
    /// 正文，支持 &lt;b&gt; 强调标记
    /// </summary>
    public string MarkupText
    {
        get => (string)GetValue(MarkupTextProperty);
        set => SetValue(MarkupTextProperty, value);
    }

    /// <summary>
    /// 正文颜色
    /// </summary>
    public Color PanelForeground
    {
        get => (Color)GetValue(PanelForegroundProperty);
        set => SetValue(PanelForegroundProperty, value);
    }

    /// <summary>
    /// 底板颜色
    /// </summary>
    public Color PanelBackground
    {
        get => (Color)GetValue(PanelBackgroundProperty);
        set => SetValue(PanelBackgroundProperty, value);
    }

    /// <summary>
    /// 强调色
    /// </summary>
    public Color PanelAccent
    {
        get => (Color)GetValue(PanelAccentProperty);
        set => SetValue(PanelAccentProperty, value);
    }

    /// <summary>
    /// 正文字号，单位为 DIP
    /// </summary>
    public double PanelFontSize
    {
        get => (double)GetValue(PanelFontSizeProperty);
        set => SetValue(PanelFontSizeProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var (text, highlights) = MaskWindowTextMarkup.Parse(MarkupText);
        var style = new MaskWindowDrawingTextPanelStyle(PanelForeground, PanelBackground, PanelAccent, PanelFontSize);
        var panel = new MaskWindowDrawingTextPanel(Rect.Empty, text, style, Title, highlights);

        // 与绘制层一致：字号与细线按 DIP 换算到本层单位
        var metrics = MaskWindowLayerMetrics.From(this);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        MaskWindowTextPanelRenderer.Draw(dc, panel, new Rect(RenderSize), PanelFontSize * metrics.DipToUnit,
            metrics.DipToUnit, pixelsPerDip, null);
    }

    private static DependencyProperty Register(string name, Type type, object? defaultValue)
    {
        return DependencyProperty.Register(name, type, typeof(MaskWindowTextPanelPreview),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));
    }
}
