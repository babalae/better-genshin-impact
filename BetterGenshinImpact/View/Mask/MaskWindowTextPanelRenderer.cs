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
    /// 自动缩小字号的下限（DIP），再小就难以辨认。缩到下限仍放不下时，面板向下超出展示区域，正文依旧完整
    /// </summary>
    private const double MinAutoFontSize = 10;

    /// <summary>
    /// 自动缩小字号的查找精度（DIP）
    /// </summary>
    private const double AutoFontSizePrecision = 0.25;

    /// <summary>
    /// 文字阴影颜色，在亮色游戏画面或透明底板上保持文字轮廓清晰
    /// </summary>
    private static readonly Color TextShadowColor = Color.FromArgb(0xB0, 0, 0, 0);

    /// <summary>
    /// 绘制文字面板：底板与描边 → 标题行（菱形装饰、标题、渐隐分隔线）→ 正文。文字均先绘制阴影再绘制本体。
    /// 正文始终完整显示：按指定字号放不下时整体缩小字号
    /// </summary>
    /// <param name="dc">绘制上下文</param>
    /// <param name="panel">面板内容与样式（其中的 Bounds 与 FontSize 由调用方换算后另行传入）</param>
    /// <param name="bounds">展示区域：面板贴住左上角并按内容收缩，仅在字号缩到下限仍放不下时向下超出</param>
    /// <param name="fontSize">正文字号，内容放不下时会自动缩小</param>
    /// <param name="hairline">1 DIP 对应的长度，用作细线（描边、分隔线）的最小线宽和自动缩小字号的下限换算</param>
    /// <param name="pixelsPerDip">文字渲染使用的 DPI 比例</param>
    /// <param name="visibleArea">可见范围，面板超出时平移回来并限制大小；为空时不处理</param>
    public static void Draw(DrawingContext dc, MaskWindowDrawingTextPanel panel, Rect bounds, double fontSize,
        double hairline, double pixelsPerDip, Rect? visibleArea)
    {
        if (string.IsNullOrEmpty(panel.Body) || bounds.IsEmpty)
        {
            return;
        }

        // 1. 可用区域 = 展示区域与可见范围的交集（仅用于限制大小，位置在第 5 步平移）
        var maxWidth = bounds.Width;
        var maxHeight = bounds.Height;
        if (visibleArea is { IsEmpty: false } area)
        {
            maxWidth = Math.Min(maxWidth, area.Width - VisibleAreaMargin * 2);
            maxHeight = Math.Min(maxHeight, area.Height - VisibleAreaMargin * 2);
        }

        // 2. 确定能完整放下内容的字号，再按字号换算各部分尺寸
        var style = panel.Style;
        fontSize = FitFontSize(panel, Math.Max(1, fontSize), hairline, maxWidth, maxHeight, pixelsPerDip);
        var paddingX = fontSize * PaddingXRatio;
        var paddingY = fontSize * PaddingYRatio;
        var radius = fontSize * RadiusRatio;
        var titleGap = fontSize * TitleGapRatio;
        var shadowOffset = Math.Max(hairline, fontSize * ShadowOffsetRatio);
        var borderThickness = Math.Max(hairline, fontSize * BorderRatio);

        // 3. 标题行：标题文字 + 上下间距 + 分隔线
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

        // 4. 正文：只限制宽度，不截断
        var body = CreateBody(panel, style.Foreground, style.Accent, fontSize, maxWidth, pixelsPerDip);
        var bodyShadow = CreateBody(panel, TextShadowColor, TextShadowColor, fontSize, maxWidth, pixelsPerDip);

        // 5. 计算面板外框，超出可见范围时平移回来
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

        // 6. 底板与描边（描边内缩半个线宽，避免被圆角裁切）
        var panelRect = new Rect(x, y, width, height);
        dc.DrawRoundedRectangle(CreateBrush(style.Background), null, panelRect, radius, radius);
        var borderRect = panelRect;
        borderRect.Inflate(-borderThickness / 2, -borderThickness / 2);
        var borderPen = new Pen(CreateBrush(WithOpacity(style.Accent, 0.45)), borderThickness);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(null, borderPen, borderRect, radius, radius);

        // 7. 标题行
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

        // 8. 正文
        dc.DrawText(bodyShadow, new Point(contentLeft + shadowOffset, bodyTop + shadowOffset));
        dc.DrawText(body, new Point(contentLeft, bodyTop));
    }

    /// <summary>
    /// 查找能在可用区域内完整放下内容的最大字号：原字号放得下时直接使用，否则在下限与原字号之间二分查找
    /// </summary>
    /// <param name="panel">面板内容</param>
    /// <param name="fontSize">原字号</param>
    /// <param name="dip">1 DIP 对应的长度，用于换算字号下限与查找精度</param>
    /// <param name="maxWidth">面板最大宽度</param>
    /// <param name="maxHeight">面板最大高度</param>
    /// <param name="pixelsPerDip">文字渲染使用的 DPI 比例</param>
    internal static double FitFontSize(MaskWindowDrawingTextPanel panel, double fontSize, double dip,
        double maxWidth, double maxHeight, double pixelsPerDip)
    {
        if (MeasureHeight(panel, fontSize, maxWidth, pixelsPerDip) <= maxHeight)
        {
            return fontSize;
        }

        // fits 始终为可用的字号（或下限），overflows 始终为放不下的字号
        var fits = Math.Min(fontSize, MinAutoFontSize * dip);
        var overflows = fontSize;
        while (overflows - fits > AutoFontSizePrecision * dip)
        {
            var middle = (fits + overflows) / 2;
            if (MeasureHeight(panel, middle, maxWidth, pixelsPerDip) <= maxHeight)
            {
                fits = middle;
            }
            else
            {
                overflows = middle;
            }
        }

        return fits;
    }

    /// <summary>
    /// 计算指定字号下完整显示标题和正文所需的面板高度，算法与绘制时一致
    /// </summary>
    internal static double MeasureHeight(MaskWindowDrawingTextPanel panel, double fontSize, double maxWidth, double pixelsPerDip)
    {
        var headerHeight = string.IsNullOrWhiteSpace(panel.Title)
            ? 0
            : CreateTitle(panel.Title, panel.Style.Accent, fontSize * TitleSizeRatio, pixelsPerDip).Height + fontSize * TitleGapRatio * 2;
        var body = CreateBody(panel, panel.Style.Foreground, panel.Style.Accent, fontSize, maxWidth, pixelsPerDip);
        return fontSize * PaddingYRatio * 2 + headerHeight + body.Height;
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
    /// 创建面板正文文本：按面板最大宽度自动折行、设置行距，不限制高度也不截断，强调区间使用强调色并加粗。
    /// 阴影与正文须用同一方法创建，保证加粗后的折行位置一致
    /// </summary>
    private static FormattedText CreateBody(MaskWindowDrawingTextPanel panel, Color foreground, Color highlight,
        double fontSize, double maxWidth, double pixelsPerDip)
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
            MaxTextWidth = Math.Max(fontSize, maxWidth - fontSize * PaddingXRatio * 2),
            LineHeight = fontSize * LineHeightRatio,
            Trimming = TextTrimming.None,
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
