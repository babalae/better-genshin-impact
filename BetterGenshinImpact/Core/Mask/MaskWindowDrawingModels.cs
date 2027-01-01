using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace BetterGenshinImpact.Core.Mask;

/// <summary>
/// 绘制分组的类型，决定分组在遮罩窗口上的显示规则
/// </summary>
public enum MaskWindowDrawingKind
{
    /// <summary>
    /// 识别结果（调试可视化）：受「在遮罩上显示识别结果」开关和统一样式控制
    /// </summary>
    Recognition,

    /// <summary>
    /// 功能提示（技能 CD、地脉 OCR 区域等）：遮罩可见就显示，使用图形自带样式
    /// </summary>
    Feature,
}

/// <summary>
/// 绘制分组。一组图形按 Name 整体替换，Kind 决定显示规则
/// </summary>
public readonly record struct MaskWindowDrawingGroup(string Name, MaskWindowDrawingKind Kind = MaskWindowDrawingKind.Recognition)
{
    public static implicit operator MaskWindowDrawingGroup(string name) => new(name);
}

/// <summary>
/// 遮罩窗口上的图形。坐标统一使用游戏捕获区域的物理像素（与截图 Mat 相同）
/// </summary>
public abstract record MaskWindowDrawingShape;

public sealed record MaskWindowDrawingRect(Rect Bounds, MaskWindowDrawingStroke? Stroke = null) : MaskWindowDrawingShape;

public sealed record MaskWindowDrawingLine(Point From, Point To, MaskWindowDrawingStroke? Stroke = null) : MaskWindowDrawingShape;

public sealed record MaskWindowDrawingText(string Text, Point Origin, MaskWindowDrawingTextStyle? Style = null) : MaskWindowDrawingShape;

/// <summary>
/// 带标题的文字面板（如剧情简介）：圆角半透明底板 + 细描边 + 可选标题 + 按宽度自动折行的正文。
/// 面板贴住展示区域左上角并按内容收缩，正文超出区域高度时自动缩小字号以完整显示；区域超出遮罩时会被平移回可见范围
/// </summary>
/// <param name="Bounds">展示区域（面板的最大范围，字号缩到下限仍放不下时会向下超出），单位为捕获像素</param>
/// <param name="Body">正文纯文本</param>
/// <param name="Style">面板样式</param>
/// <param name="Title">标题，为空时不绘制标题行</param>
/// <param name="Highlights">正文中需要以强调色加粗显示的区间</param>
public sealed record MaskWindowDrawingTextPanel(
    Rect Bounds,
    string Body,
    MaskWindowDrawingTextPanelStyle Style,
    string? Title = null,
    IReadOnlyList<MaskWindowDrawingTextRange>? Highlights = null) : MaskWindowDrawingShape;

/// <summary>
/// 数值徽标（如技能 CD）：固定尺寸的圆角色块 + 居中粗体数字 + 可选的底边进度条。
/// 字号、圆角、描边、进度条粗细等按徽标高度等比例计算，徽标尺寸固定，数值变化时不会左右跳动
/// </summary>
/// <param name="Bounds">徽标范围，单位为捕获像素</param>
/// <param name="Text">显示文字</param>
/// <param name="Style">徽标样式</param>
/// <param name="Progress">底边进度条，为空时不绘制进度条，数字在色块内垂直居中</param>
public sealed record MaskWindowDrawingBadge(
    Rect Bounds,
    string Text,
    MaskWindowDrawingBadgeStyle Style,
    MaskWindowDrawingProgress? Progress = null) : MaskWindowDrawingShape;

/// <summary>
/// 数值徽标样式
/// </summary>
/// <param name="Foreground">文字颜色</param>
/// <param name="Background">色块颜色（含透明度）</param>
/// <param name="Border">描边颜色</param>
public sealed record MaskWindowDrawingBadgeStyle(
    Color Foreground,
    Color Background,
    Color Border);

/// <summary>
/// 徽标底边进度条
/// </summary>
/// <param name="Value">进度，0～1，超出范围时按边界处理</param>
/// <param name="Fill">已完成部分的颜色</param>
/// <param name="Track">底槽颜色</param>
public readonly record struct MaskWindowDrawingProgress(double Value, Color Fill, Color Track);

/// <summary>
/// 文字面板样式。内边距、圆角、行距等按字号等比例计算
/// </summary>
/// <param name="Foreground">正文颜色</param>
/// <param name="Background">底板颜色（含透明度）</param>
/// <param name="Accent">强调色：标题、正文强调、描边和分隔线</param>
/// <param name="FontSize">正文字号，单位为 DIP（与遮罩上其它文字一样，由调用方按遮罩字体缩放规则换算）</param>
public sealed record MaskWindowDrawingTextPanelStyle(
    Color Foreground,
    Color Background,
    Color Accent,
    double FontSize);

/// <summary>
/// 文本区间
/// </summary>
/// <param name="Start">起始下标</param>
/// <param name="Length">长度</param>
public readonly record struct MaskWindowDrawingTextRange(int Start, int Length);

/// <summary>
/// 线条样式。Thickness 为 DIP
/// </summary>
public readonly record struct MaskWindowDrawingStroke(Color Color, double Thickness = 2)
{
    /// <summary>
    /// 兼容业务代码里现有的 System.Drawing.Pen（如 Pens.Lime、识别对象的 DrawOnWindowPen）
    /// </summary>
    public static MaskWindowDrawingStroke? FromPen(System.Drawing.Pen? pen)
    {
        if (pen == null)
        {
            return null;
        }

        var c = pen.Color;
        return new MaskWindowDrawingStroke(Color.FromArgb(c.A, c.R, c.G, c.B), pen.Width);
    }
}

/// <summary>
/// 文字样式。为 null 的字段使用 MaskWindowConfig 中的识别结果样式
/// </summary>
/// <param name="Foreground">文字颜色</param>
/// <param name="FontSize">字号，单位为捕获像素</param>
/// <param name="Background">不为空时在文字下方绘制圆角底色</param>
/// <param name="Numeric">是否使用数字字体（Fgi）</param>
public sealed record MaskWindowDrawingTextStyle(
    Color? Foreground = null,
    double? FontSize = null,
    Color? Background = null,
    bool Numeric = false);

/// <summary>
/// 绘制快照中的一个分组
/// </summary>
public sealed record MaskWindowDrawingEntry(MaskWindowDrawingGroup Group, IReadOnlyList<MaskWindowDrawingShape> Shapes);

/// <summary>
/// 绘制内容的不可变快照，UI 线程直接读取
/// </summary>
public sealed record MaskWindowDrawingSnapshot(long Version, IReadOnlyList<MaskWindowDrawingEntry> Entries)
{
    public static MaskWindowDrawingSnapshot Empty { get; } = new(0, Array.Empty<MaskWindowDrawingEntry>());

    public bool IsEmpty => Entries.Count == 0;
}
