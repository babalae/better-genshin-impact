using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 文字面板（如剧情简介）的绘制实现。遮罩绘制层和编辑模式下的预览共用，保证两者外观一致。
/// 所有尺寸均为调用方元素的本层单位
/// </summary>
internal static class MaskWindowTextPanelRenderer
{
    /// <summary>
    /// 各部分尺寸相对正文字号的比例
    /// </summary>
    private const double PaddingXRatio = 0.9;
    private const double PaddingYRatio = 0.7;
    private const double RadiusRatio = 0.4;
    private const double BorderRatio = 0.06;
    private const double TitleSizeRatio = 0.8;
    private const double TitleGapRatio = 0.4;
    private const double LineHeightRatio = 1.6;
    private const double ShadowOffsetRatio = 0.06;
    private const double DiamondRatio = 0.38;
    private const double DiamondGapRatio = 0.4;
    private const double SeparatorRatio = 0.04;

    /// <summary>
    /// 面板与可见范围边缘保持的最小距离
    /// </summary>
    private const double VisibleAreaMargin = 8;

    /// <summary>
    /// 文字阴影颜色，在亮色游戏画面或透明底板上保持文字轮廓清晰
    /// </summary>
    private static readonly Color TextShadowColor = Color.FromArgb(0xB0, 0, 0, 0);

    /// <summary>
    /// 绘制文字面板：底板与描边 → 标题行（菱形装饰、标题、渐隐分隔线）→ 正文。文字均先绘制阴影再绘制本体
    /// </summary>
    /// <param name="dc">绘制上下文</param>
    /// <param name="panel">面板内容与样式（其中的 Bounds 与 FontSize 由调用方换算后另行传入）</param>
    /// <param name="bounds">展示区域：面板贴住左上角并按内容收缩，不超过该区域</param>
    /// <param name="fontSize">正文字号</param>
    /// <param name="hairline">细线（描边、分隔线）的最小线宽，一般为 1 DIP</param>
    /// <param name="pixelsPerDip">文字渲染使用的 DPI 比例</param>
    /// <param name="visibleArea">可见范围，面板超出时平移回来并限制大小；为空时不处理</param>
    public static void Draw(DrawingContext dc, MaskWindowDrawingTextPanel panel, Rect bounds, double fontSize,
        double hairline, double pixelsPerDip, Rect? visibleArea)
    {
        if (string.IsNullOrEmpty(panel.Body) || bounds.IsEmpty)
        {
            return;
        }

        // 1. 按正文字号换算各部分尺寸
        var style = panel.Style;
        fontSize = Math.Max(1, fontSize);
        var paddingX = fontSize * PaddingXRatio;
        var paddingY = fontSize * PaddingYRatio;
        var radius = fontSize * RadiusRatio;
        var titleGap = fontSize * TitleGapRatio;
        var lineHeight = fontSize * LineHeightRatio;
        var shadowOffset = Math.Max(hairline, fontSize * ShadowOffsetRatio);
        var borderThickness = Math.Max(hairline, fontSize * BorderRatio);

        // 可用区域 = 展示区域与可见范围的交集（仅用于限制大小，位置在第 4 步平移）
        var maxWidth = bounds.Width;
        var maxHeight = bounds.Height;
        if (visibleArea is { IsEmpty: false } area)
        {
            maxWidth = Math.Min(maxWidth, area.Width - VisibleAreaMargin * 2);
            maxHeight = Math.Min(maxHeight, area.Height - VisibleAreaMargin * 2);
        }

        // 2. 标题行：标题文字 + 上下间距 + 分隔线
        FormattedText? title = null;
        FormattedText? titleShadow = null;
        var diamondSize = fontSize * DiamondRatio;
        var titleIndent = 0d;
        var headerHeight = 0d;
        if (!string.IsNullOrWhiteSpace(panel.Title))
        {
            var titleFontSize = fontSize * TitleSizeRatio;
            title = CreateTitle(panel.Title, style.Accent, titleFontSize, pixelsPerDip);
            titleShadow = CreateTitle(panel.Title, TextShadowColor, titleFontSize, pixelsPerDip);
            titleIndent = diamondSize + fontSize * DiamondGapRatio;
            headerHeight = title.Height + titleGap * 2;
        }

        // 3. 正文：宽度和高度受可用区域限制，超出部分以省略号截断
        var maxTextWidth = Math.Max(fontSize, maxWidth - paddingX * 2);
        var maxTextHeight = Math.Max(lineHeight, maxHeight - paddingY * 2 - headerHeight);
        var body = CreateBody(panel, style.Foreground, style.Accent, fontSize, lineHeight, maxTextWidth, maxTextHeight, pixelsPerDip);
        var bodyShadow = CreateBody(panel, TextShadowColor, TextShadowColor, fontSize, lineHeight, maxTextWidth, maxTextHeight, pixelsPerDip);

        // 4. 计算面板外框，超出可见范围时平移回来
        var contentWidth = Math.Max(body.Width, title == null ? 0 : titleIndent + title.Width);
        var width = contentWidth + paddingX * 2;
        var height = paddingY * 2 + headerHeight + body.Height;
        var x = bounds.X;
        var y = bounds.Y;
        if (visibleArea is { IsEmpty: false } visible)
        {
            x = Math.Max(visible.Left, Math.Min(x, visible.Right - VisibleAreaMargin - width));
            y = Math.Max(visible.Top, Math.Min(y, visible.Bottom - VisibleAreaMargin - height));
        }

        // 5. 底板与描边（描边内缩半个线宽，避免被圆角裁切）
        var panelRect = new Rect(x, y, width, height);
        dc.DrawRoundedRectangle(CreateBrush(style.Background), null, panelRect, radius, radius);
        var borderRect = panelRect;
        borderRect.Inflate(-borderThickness / 2, -borderThickness / 2);
        var borderPen = new Pen(CreateBrush(WithOpacity(style.Accent, 0.45)), borderThickness);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(null, borderPen, borderRect, radius, radius);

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
            var separatorPen = new Pen(separatorBrush, Math.Max(hairline, fontSize * SeparatorRatio));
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
    private static FormattedText CreateTitle(string title, Color color, double fontSize, double pixelsPerDip)
    {
        return new FormattedText(
            title,
            MaskWindowTypefaces.TextCulture,
            FlowDirection.LeftToRight,
            MaskWindowTypefaces.BoldText.Value,
            fontSize,
            CreateBrush(color),
            pixelsPerDip);
    }

    /// <summary>
    /// 创建面板正文文本：按宽度自动折行、设置行距，强调区间使用强调色并加粗。
    /// 阴影与正文须用同一方法创建，保证加粗后的折行位置一致
    /// </summary>
    private static FormattedText CreateBody(MaskWindowDrawingTextPanel panel, Color foreground, Color highlight,
        double fontSize, double lineHeight, double maxTextWidth, double maxTextHeight, double pixelsPerDip)
    {
        var text = new FormattedText(
            panel.Body,
            MaskWindowTypefaces.TextCulture,
            FlowDirection.LeftToRight,
            MaskWindowTypefaces.Text.Value,
            fontSize,
            CreateBrush(foreground),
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

        var highlightBrush = CreateBrush(highlight);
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
    private static void DrawDiamond(DrawingContext dc, Point center, double size, Color color)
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
        dc.DrawGeometry(CreateBrush(color), null, geometry);
    }

    /// <summary>
    /// 创建冻结的纯色画刷。面板只在内容或样式变化时重绘，无需缓存
    /// </summary>
    private static SolidColorBrush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 按比例缩放颜色的透明度
    /// </summary>
    private static Color WithOpacity(Color color, double opacity)
    {
        return Color.FromArgb((byte)Math.Round(color.A * Math.Clamp(opacity, 0, 1)), color.R, color.G, color.B);
    }
}
