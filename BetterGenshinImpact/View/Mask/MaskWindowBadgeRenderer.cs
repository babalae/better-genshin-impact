using System;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 数值徽标（如技能 CD）的绘制实现。遮罩绘制层和编辑模式下的预览共用，保证两者外观一致。
/// 所有尺寸均为调用方元素的本层单位
/// </summary>
internal static class MaskWindowBadgeRenderer
{
    /// <summary>
    /// 各部分尺寸相对徽标高度的比例（以 1080P 下 74×36 的徽标为基准：圆角 7、描边 1.2、投影 2、进度条 5、字号 25）
    /// </summary>
    private const double RadiusRatio = 7d / 36;
    private const double BorderRatio = 1.2 / 36;
    private const double ShadowOffsetRatio = 2d / 36;
    private const double ProgressHeightRatio = 5d / 36;
    private const double FontSizeRatio = 25d / 36;

    /// <summary>
    /// 有进度条时数字上移的距离（相对徽标高度），让数字在进度条以上的区域居中
    /// </summary>
    private const double TextLiftRatio = 2d / 36;

    /// <summary>
    /// 数字加粗：用同色描边模拟粗体，线宽相对字号的比例（数字字体只有常规字重）
    /// </summary>
    private const double EmboldenRatio = 0.036;

    /// <summary>
    /// 色块下方投影的颜色，让徽标在亮色画面上也有清晰的轮廓
    /// </summary>
    private static readonly Color ShadowColor = Color.FromArgb(0x59, 0, 0, 0);

    /// <summary>
    /// 绘制徽标：投影 → 圆角色块与描边 → 底边进度条（随圆角裁切） → 加粗数字
    /// </summary>
    /// <param name="dc">绘制上下文</param>
    /// <param name="badge">徽标内容与样式（其中的 Bounds 由调用方换算后另行传入）</param>
    /// <param name="bounds">徽标范围，本层单位</param>
    /// <param name="hairline">细线（描边、投影偏移）的最小宽度，一般为 1 DIP</param>
    /// <param name="pixelsPerDip">文字渲染使用的 DPI 比例</param>
    public static void Draw(DrawingContext dc, MaskWindowDrawingBadge badge, Rect bounds, double hairline, double pixelsPerDip)
    {
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var style = badge.Style;
        var height = bounds.Height;
        var radius = height * RadiusRatio;

        // 1. 投影：向下偏移的同形色块
        var shadowOffset = Math.Max(hairline, height * ShadowOffsetRatio);
        var shadowRect = new Rect(bounds.X, bounds.Y + shadowOffset, bounds.Width, bounds.Height);
        dc.DrawRoundedRectangle(CreateBrush(ShadowColor), null, shadowRect, radius, radius);

        // 2. 色块与描边
        var borderPen = new Pen(CreateBrush(style.Border), Math.Max(hairline, height * BorderRatio));
        borderPen.Freeze();
        dc.DrawRoundedRectangle(CreateBrush(style.Background), borderPen, bounds, radius, radius);

        // 3. 底边进度条：贴着色块底边，按色块圆角裁切，先画底槽再画已完成部分
        if (badge.Progress is { } progress)
        {
            var barHeight = Math.Max(hairline, height * ProgressHeightRatio);
            var track = new Rect(bounds.Left, bounds.Bottom - barHeight, bounds.Width, barHeight);
            var value = double.IsFinite(progress.Value) ? Math.Clamp(progress.Value, 0, 1) : 0;

            dc.PushClip(new RectangleGeometry(bounds, radius, radius));
            dc.DrawRectangle(CreateBrush(progress.Track), null, track);
            if (value > 0)
            {
                dc.DrawRectangle(CreateBrush(progress.Fill), null, new Rect(track.Left, track.Top, track.Width * value, track.Height));
            }

            dc.Pop();
        }

        // 4. 数字：水平居中；按大写高度垂直居中，避免字体行高带来的上下偏移；有进度条时略微上移
        if (string.IsNullOrEmpty(badge.Text))
        {
            return;
        }

        var typeface = MaskWindowTypefaces.Numeric.Value;
        var fontSize = Math.Max(1, height * FontSizeRatio);
        var foreground = CreateBrush(style.Foreground);
        var text = new FormattedText(
            badge.Text,
            MaskWindowTypefaces.TextCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            foreground,
            pixelsPerDip);

        var centerY = bounds.Top + height / 2 - (badge.Progress != null ? height * TextLiftRatio : 0);
        var capsHeight = typeface.CapsHeight > 0 ? typeface.CapsHeight * fontSize : fontSize * 0.7;
        var origin = new Point(
            bounds.Left + (bounds.Width - text.WidthIncludingTrailingWhitespace) / 2,
            centerY - text.Baseline + capsHeight / 2);

        // 同色描边加粗，数字在游戏画面上更醒目
        var emboldenPen = new Pen(foreground, fontSize * EmboldenRatio) { LineJoin = PenLineJoin.Round };
        emboldenPen.Freeze();
        dc.DrawGeometry(foreground, emboldenPen, text.BuildGeometry(origin));
    }

    private static SolidColorBrush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
