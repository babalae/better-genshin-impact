using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 遮罩窗口的绘制层：渲染 <see cref="IMaskWindowDrawingBoard"/> 的快照（识别框、线、文字、文字面板、数值徽标）。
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
    /// 带底色文字的内边距与圆角相对字号的比例（原实现为 26 号字配 6/2/5 的边距与圆角）
    /// </summary>
    private const double BadgePaddingXRatio = 6d / 26d;
    private const double BadgePaddingYRatio = 2d / 26d;
    private const double BadgeRadiusRatio = 5d / 26d;

    private const int MaxCacheSize = 256;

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
                        DrawTextPanel(dc, panel, metrics, pixelsPerDip, RenderSize);
                        break;
                    case MaskWindowDrawingBadge badge:
                        DrawBadge(dc, badge, metrics, pixelsPerDip);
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
        var typeface = textStyle?.Numeric == true ? MaskWindowTypefaces.Numeric.Value : MaskWindowTypefaces.Text.Value;
        var foreground = GetBrush(textStyle?.Foreground ?? style.TextColor);
        var origin = new Point(text.Origin.X * metrics.PixelToUnitX, text.Origin.Y * metrics.PixelToUnitY);

        var formattedText = new FormattedText(
            text.Text,
            MaskWindowTypefaces.TextCulture,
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
    /// 绘制文字面板：展示区域从捕获像素换算到本层单位，字号从 DIP 换算到本层单位，超出本层范围时平移回可见区域
    /// </summary>
    private static void DrawTextPanel(DrawingContext dc, MaskWindowDrawingTextPanel panel, MaskWindowLayerMetrics metrics,
        double pixelsPerDip, Size layerSize)
    {
        var bounds = new Rect(
            panel.Bounds.X * metrics.PixelToUnitX,
            panel.Bounds.Y * metrics.PixelToUnitY,
            panel.Bounds.Width * metrics.PixelToUnitX,
            panel.Bounds.Height * metrics.PixelToUnitY);
        Rect? visibleArea = layerSize.Width > 0 && layerSize.Height > 0 ? new Rect(layerSize) : null;
        MaskWindowTextPanelRenderer.Draw(dc, panel, bounds, panel.Style.FontSize * metrics.DipToUnit,
            metrics.DipToUnit, pixelsPerDip, visibleArea);
    }

    /// <summary>
    /// 绘制数值徽标：范围从捕获像素换算到本层单位，细线按 DIP 换算
    /// </summary>
    private static void DrawBadge(DrawingContext dc, MaskWindowDrawingBadge badge, MaskWindowLayerMetrics metrics, double pixelsPerDip)
    {
        var bounds = new Rect(
            badge.Bounds.X * metrics.PixelToUnitX,
            badge.Bounds.Y * metrics.PixelToUnitY,
            badge.Bounds.Width * metrics.PixelToUnitX,
            badge.Bounds.Height * metrics.PixelToUnitY);
        MaskWindowBadgeRenderer.Draw(dc, badge, bounds, metrics.DipToUnit, pixelsPerDip);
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
}
