using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 遮罩窗口的绘制层：渲染 <see cref="IMaskWindowDrawingBoard"/> 的快照（识别框、线、文字、技能 CD）。
/// 只在绑定的快照或样式变化时重绘这一层，不会触发整个窗口重绘。
/// </summary>
public sealed class MaskWindowDrawingLayer : FrameworkElement
{
    public static readonly DependencyProperty SnapshotProperty =
        DependencyProperty.Register(
            nameof(Snapshot),
            typeof(MaskWindowDrawingSnapshot),
            typeof(MaskWindowDrawingLayer),
            new FrameworkPropertyMetadata(MaskWindowDrawingSnapshot.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowRecognitionProperty =
        DependencyProperty.Register(
            nameof(ShowRecognition),
            typeof(bool),
            typeof(MaskWindowDrawingLayer),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DrawingStyleProperty =
        DependencyProperty.Register(
            nameof(DrawingStyle),
            typeof(MaskWindowDrawingStyle),
            typeof(MaskWindowDrawingLayer),
            new FrameworkPropertyMetadata(MaskWindowDrawingStyle.Default, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 技能 CD 样式的内边距与圆角相对字号的比例（原实现为 26 号字配 6/2/5 的边距与圆角）
    /// </summary>
    private const double BadgePaddingXRatio = 6d / 26d;
    private const double BadgePaddingYRatio = 2d / 26d;
    private const double BadgeRadiusRatio = 5d / 26d;

    /// <summary>
    /// 文字面板各部分尺寸相对正文字号的比例
    /// </summary>
    private const double PanelPaddingXRatio = 0.9;
    private const double PanelPaddingYRatio = 0.7;
    private const double PanelRadiusRatio = 0.4;
    private const double PanelBorderRatio = 0.06;
    private const double PanelTitleSizeRatio = 0.8;
    private const double PanelTitleGapRatio = 0.4;
    private const double PanelLineHeightRatio = 1.6;
    private const double PanelShadowOffsetRatio = 0.06;
    private const double PanelDiamondRatio = 0.38;

    /// <summary>
    /// 文字面板与遮罩边缘保持的最小距离（本层单位）
    /// </summary>
    private const double PanelScreenMargin = 8;

    /// <summary>
    /// 文字阴影颜色，在亮色游戏画面或透明底板上保持文字轮廓清晰
    /// </summary>
    private static readonly Color PanelTextShadowColor = Color.FromArgb(0xB0, 0, 0, 0);

    private const int MaxCacheSize = 256;

    private static readonly CultureInfo TextCulture = CultureInfo.GetCultureInfo("zh-cn");
    private static readonly Lazy<Typeface> TextTypeface = new(CreateTextTypeface);
    private static readonly Lazy<Typeface> NumericTypeface = new(CreateNumericTypeface);

    /// <summary>
    /// 加粗的界面字体，用于文字面板标题（字体缺少粗体字形时由 WPF 模拟加粗）
    /// </summary>
    private static readonly Lazy<Typeface> BoldTextTypeface = new(() =>
        new Typeface(TextTypeface.Value.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));

    private readonly Dictionary<(Color Color, double Thickness), Pen> _penCache = new();
    private readonly Dictionary<Color, SolidColorBrush> _brushCache = new();

    public MaskWindowDrawingLayer()
    {
        IsHitTestVisible = false;
    }

    public MaskWindowDrawingSnapshot? Snapshot
    {
        get => (MaskWindowDrawingSnapshot?)GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
    }

    /// <summary>
    /// 对应配置「在遮罩上显示识别结果」，只影响 Recognition 分组
    /// </summary>
    public bool ShowRecognition
    {
        get => (bool)GetValue(ShowRecognitionProperty);
        set => SetValue(ShowRecognitionProperty, value);
    }

    public MaskWindowDrawingStyle? DrawingStyle
    {
        get => (MaskWindowDrawingStyle?)GetValue(DrawingStyleProperty);
        set => SetValue(DrawingStyleProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var snapshot = Snapshot;
        if (snapshot == null || snapshot.IsEmpty)
        {
            return;
        }

        var style = DrawingStyle ?? MaskWindowDrawingStyle.Default;
        var showRecognition = ShowRecognition;
        var metrics = MaskWindowLayerMetrics.From(this);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (var entry in snapshot.Entries)
        {
            var isRecognition = entry.Group.Kind == MaskWindowDrawingKind.Recognition;
            if (isRecognition && !showRecognition)
            {
                continue;
            }

            foreach (var shape in entry.Shapes)
            {
                switch (shape)
                {
                    case MaskWindowDrawingRect rect:
                        DrawRect(dc, rect, ResolveStroke(rect.Stroke, style.RectStroke, isRecognition, style), metrics);
                        break;
                    case MaskWindowDrawingLine line:
                        DrawLine(dc, line, ResolveStroke(line.Stroke, style.LineStroke, isRecognition, style), metrics);
                        break;
                    case MaskWindowDrawingText text:
                        DrawText(dc, text, style, metrics, pixelsPerDip);
                        break;
                    case MaskWindowDrawingTextPanel panel:
                        DrawTextPanel(dc, panel, metrics, pixelsPerDip);
                        break;
                }
            }
        }
    }

    private static MaskWindowDrawingStroke ResolveStroke(MaskWindowDrawingStroke? own, MaskWindowDrawingStroke unified,
        bool isRecognition, MaskWindowDrawingStyle style)
    {
        if (isRecognition && style.OverrideRecognitionStroke)
        {
            return unified;
        }

        return own ?? MaskWindowDrawingStyle.DefaultStroke;
    }

    private void DrawRect(DrawingContext dc, MaskWindowDrawingRect rect, MaskWindowDrawingStroke stroke, MaskWindowLayerMetrics metrics)
    {
        var bounds = rect.Bounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        var unitRect = new Rect(
            bounds.X * metrics.PixelToUnitX,
            bounds.Y * metrics.PixelToUnitY,
            bounds.Width * metrics.PixelToUnitX,
            bounds.Height * metrics.PixelToUnitY);
        dc.DrawRectangle(null, GetPen(stroke, metrics), unitRect);
    }

    private void DrawLine(DrawingContext dc, MaskWindowDrawingLine line, MaskWindowDrawingStroke stroke, MaskWindowLayerMetrics metrics)
    {
        var from = new Point(line.From.X * metrics.PixelToUnitX, line.From.Y * metrics.PixelToUnitY);
        var to = new Point(line.To.X * metrics.PixelToUnitX, line.To.Y * metrics.PixelToUnitY);
        dc.DrawLine(GetPen(stroke, metrics), from, to);
    }

    private void DrawText(DrawingContext dc, MaskWindowDrawingText text, MaskWindowDrawingStyle style,
        MaskWindowLayerMetrics metrics, double pixelsPerDip)
    {
        if (string.IsNullOrEmpty(text.Text))
        {
            return;
        }

        var textStyle = text.Style;
        var fontSizePx = Math.Max(1, textStyle?.FontSize ?? style.TextFontSize);
        var fontSize = fontSizePx * metrics.PixelToUnitY;
        var typeface = textStyle?.Numeric == true ? NumericTypeface.Value : TextTypeface.Value;
        var foreground = GetBrush(textStyle?.Foreground ?? style.TextColor);
        var origin = new Point(text.Origin.X * metrics.PixelToUnitX, text.Origin.Y * metrics.PixelToUnitY);

        var formattedText = new FormattedText(
            text.Text,
            TextCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            foreground,
            pixelsPerDip);

        if (textStyle?.Background is { } background)
        {
            var paddingX = fontSize * BadgePaddingXRatio;
            var paddingY = fontSize * BadgePaddingYRatio;
            var radius = fontSize * BadgeRadiusRatio;
            var badge = new Rect(
                origin.X - paddingX,
                origin.Y - paddingY,
                formattedText.Width + paddingX * 2,
                formattedText.Height + paddingY * 2);
            dc.DrawRoundedRectangle(GetBrush(background), null, badge, radius, radius);
        }

        dc.DrawText(formattedText, origin);
    }

    /// <summary>
    /// 绘制文字面板：底板与描边 → 标题行（菱形装饰、标题、渐隐分隔线）→ 正文。文字均先绘制阴影再绘制本体
    /// </summary>
    private void DrawTextPanel(DrawingContext dc, MaskWindowDrawingTextPanel panel, MaskWindowLayerMetrics metrics,
        double pixelsPerDip)
    {
        if (string.IsNullOrEmpty(panel.Body))
        {
            return;
        }

        // 1. 按正文字号换算各部分尺寸
        var style = panel.Style;
        var fontSize = Math.Max(1, style.FontSize) * metrics.PixelToUnitY;
        var paddingX = fontSize * PanelPaddingXRatio;
        var paddingY = fontSize * PanelPaddingYRatio;
        var radius = fontSize * PanelRadiusRatio;
        var titleGap = fontSize * PanelTitleGapRatio;
        var lineHeight = fontSize * PanelLineHeightRatio;
        var shadowOffset = Math.Max(metrics.DipToUnit, fontSize * PanelShadowOffsetRatio);
        var borderThickness = Math.Max(metrics.DipToUnit, fontSize * PanelBorderRatio);

        // 正文宽度不超过遮罩可用宽度
        var maxTextWidth = Math.Max(fontSize, style.MaxTextWidth * metrics.PixelToUnitX);
        if (ActualWidth > 0)
        {
            maxTextWidth = Math.Min(maxTextWidth, Math.Max(fontSize, ActualWidth - PanelScreenMargin * 2 - paddingX * 2));
        }

        // 2. 标题行：标题文字 + 上下间距 + 分隔线
        FormattedText? title = null;
        FormattedText? titleShadow = null;
        var diamondSize = fontSize * PanelDiamondRatio;
        var titleIndent = 0d;
        var headerHeight = 0d;
        if (!string.IsNullOrWhiteSpace(panel.Title))
        {
            var titleFontSize = fontSize * PanelTitleSizeRatio;
            title = CreatePanelTitle(panel.Title, style.Accent, titleFontSize, pixelsPerDip);
            titleShadow = CreatePanelTitle(panel.Title, PanelTextShadowColor, titleFontSize, pixelsPerDip);
            titleIndent = diamondSize + fontSize * 0.4;
            headerHeight = title.Height + titleGap * 2;
        }

        // 3. 正文：高度上限保证整个面板能放进遮罩，超出部分以省略号截断
        var maxTextHeight = double.MaxValue;
        if (ActualHeight > 0)
        {
            maxTextHeight = Math.Max(lineHeight, ActualHeight - PanelScreenMargin * 2 - paddingY * 2 - headerHeight);
        }

        var body = CreatePanelBody(panel, style.Foreground, style.Accent, fontSize, lineHeight, maxTextWidth, maxTextHeight, pixelsPerDip);
        var bodyShadow = CreatePanelBody(panel, PanelTextShadowColor, PanelTextShadowColor, fontSize, lineHeight, maxTextWidth, maxTextHeight, pixelsPerDip);

        // 4. 计算面板外框，超出遮罩时平移回可见区域
        var contentWidth = Math.Max(body.Width, title == null ? 0 : titleIndent + title.Width);
        var width = contentWidth + paddingX * 2;
        var height = paddingY * 2 + headerHeight + body.Height;
        var x = panel.Origin.X * metrics.PixelToUnitX;
        var y = panel.Origin.Y * metrics.PixelToUnitY;
        if (ActualWidth > 0)
        {
            x = Math.Max(0, Math.Min(x, ActualWidth - PanelScreenMargin - width));
        }

        if (ActualHeight > 0)
        {
            y = Math.Max(0, Math.Min(y, ActualHeight - PanelScreenMargin - height));
        }

        // 5. 底板与描边（描边内缩半个线宽，避免被圆角裁切）
        var bounds = new Rect(x, y, width, height);
        dc.DrawRoundedRectangle(GetBrush(style.Background), null, bounds, radius, radius);
        var borderBounds = bounds;
        borderBounds.Inflate(-borderThickness / 2, -borderThickness / 2);
        dc.DrawRoundedRectangle(null, GetPen(WithOpacity(style.Accent, 0.45), borderThickness), borderBounds, radius, radius);

        // 6. 标题行
        var contentLeft = x + paddingX;
        var bodyTop = y + paddingY;
        if (title != null && titleShadow != null)
        {
            var titleTop = y + paddingY;
            DrawDiamond(dc, new Point(contentLeft + diamondSize / 2, titleTop + title.Height / 2), diamondSize, style.Accent);
            dc.DrawText(titleShadow, new Point(contentLeft + titleIndent + shadowOffset, titleTop + shadowOffset));
            dc.DrawText(title, new Point(contentLeft + titleIndent, titleTop));

            // 分隔线从左向右渐隐
            var separatorY = titleTop + title.Height + titleGap;
            var separatorBrush = new LinearGradientBrush(WithOpacity(style.Accent, 0.6), WithOpacity(style.Accent, 0), 0);
            separatorBrush.Freeze();
            var separatorPen = new Pen(separatorBrush, Math.Max(metrics.DipToUnit, fontSize * 0.04));
            separatorPen.Freeze();
            dc.DrawLine(separatorPen, new Point(contentLeft, separatorY), new Point(contentLeft + contentWidth, separatorY));

            bodyTop = separatorY + titleGap;
        }

        // 7. 正文
        dc.DrawText(bodyShadow, new Point(contentLeft + shadowOffset, bodyTop + shadowOffset));
        dc.DrawText(body, new Point(contentLeft, bodyTop));
    }

    /// <summary>
    /// 创建面板标题文本（加粗）
    /// </summary>
    private FormattedText CreatePanelTitle(string title, Color color, double fontSize, double pixelsPerDip)
    {
        return new FormattedText(
            title,
            TextCulture,
            FlowDirection.LeftToRight,
            BoldTextTypeface.Value,
            fontSize,
            GetBrush(color),
            pixelsPerDip);
    }

    /// <summary>
    /// 创建面板正文文本：按宽度自动折行、设置行距，强调区间使用强调色并加粗。
    /// 阴影与正文须用同一方法创建，保证加粗后的折行位置一致
    /// </summary>
    private FormattedText CreatePanelBody(MaskWindowDrawingTextPanel panel, Color foreground, Color highlight,
        double fontSize, double lineHeight, double maxTextWidth, double maxTextHeight, double pixelsPerDip)
    {
        var text = new FormattedText(
            panel.Body,
            TextCulture,
            FlowDirection.LeftToRight,
            TextTypeface.Value,
            fontSize,
            GetBrush(foreground),
            pixelsPerDip)
        {
            MaxTextWidth = maxTextWidth,
            MaxTextHeight = maxTextHeight,
            LineHeight = lineHeight,
            Trimming = TextTrimming.CharacterEllipsis,
        };

        if (panel.Highlights == null)
        {
            return text;
        }

        var highlightBrush = GetBrush(highlight);
        foreach (var range in panel.Highlights)
        {
            var start = Math.Clamp(range.Start, 0, panel.Body.Length);
            var length = Math.Min(range.Length, panel.Body.Length - start);
            if (length <= 0)
            {
                continue;
            }

            text.SetForegroundBrush(highlightBrush, start, length);
            text.SetFontWeight(FontWeights.Bold, start, length);
        }

        return text;
    }

    /// <summary>
    /// 以 center 为中心绘制菱形装饰
    /// </summary>
    private void DrawDiamond(DrawingContext dc, Point center, double size, Color color)
    {
        var half = size / 2;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(center.X, center.Y - half), true, true);
            context.LineTo(new Point(center.X + half, center.Y), false, false);
            context.LineTo(new Point(center.X, center.Y + half), false, false);
            context.LineTo(new Point(center.X - half, center.Y), false, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(GetBrush(color), null, geometry);
    }

    /// <summary>
    /// 按比例缩放颜色的透明度
    /// </summary>
    private static Color WithOpacity(Color color, double opacity)
    {
        return Color.FromArgb((byte)Math.Round(color.A * Math.Clamp(opacity, 0, 1)), color.R, color.G, color.B);
    }

    private Pen GetPen(MaskWindowDrawingStroke stroke, MaskWindowLayerMetrics metrics)
    {
        return GetPen(stroke.Color, Math.Max(0, stroke.Thickness) * metrics.DipToUnit);
    }

    /// <summary>
    /// 获取缓存的画笔，thickness 为本层单位
    /// </summary>
    private Pen GetPen(Color color, double thickness)
    {
        var key = (color, thickness);
        if (_penCache.TryGetValue(key, out var pen))
        {
            return pen;
        }

        if (_penCache.Count >= MaxCacheSize)
        {
            _penCache.Clear();
        }

        pen = new Pen(GetBrush(color), thickness);
        pen.Freeze();
        _penCache[key] = pen;
        return pen;
    }

    private SolidColorBrush GetBrush(Color color)
    {
        if (_brushCache.TryGetValue(color, out var brush))
        {
            return brush;
        }

        if (_brushCache.Count >= MaxCacheSize)
        {
            _brushCache.Clear();
        }

        brush = new SolidColorBrush(color);
        brush.Freeze();
        _brushCache[color] = brush;
        return brush;
    }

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
            return TextTypeface.Value;
        }
    }
}
