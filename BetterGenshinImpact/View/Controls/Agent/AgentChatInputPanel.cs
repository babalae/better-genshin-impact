using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace BetterGenshinImpact.View.Controls.Agent;

/// <summary>
/// 输入框内的排列，三个子元素依次为左侧按钮、文字、右侧按钮。
/// 文字只有一行时三者并排；一行写不下或用户换行后，文字独占上面，按钮移到下面。
/// </summary>
public sealed class AgentChatInputPanel : Panel
{
    /// <summary>文字是否独占上面。</summary>
    private bool _isStacked;

    /// <summary>文字改变后重新判断是否放得下。</summary>
    public AgentChatInputPanel() => AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => InvalidateMeasure()));

    /// <summary>左侧按钮。</summary>
    private UIElement Left => InternalChildren[0];

    /// <summary>文字；只有一行时不能比按钮高。</summary>
    private UIElement Text => InternalChildren[1];

    /// <summary>右侧按钮。</summary>
    private UIElement Right => InternalChildren[2];

    /// <summary>按钮所在一行的高度。</summary>
    private double ButtonsHeight => Math.Max(Left.DesiredSize.Height, Right.DesiredSize.Height);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        // 1. 按钮需要多宽就占多宽
        Left.Measure(availableSize);
        Right.Measure(availableSize);

        // 2. 每次都先按并排的宽度排文字，超过一行才让它独占上面。只看并排的结果，所以不会在两种排列之间来回跳动
        Text.Measure(new Size(Math.Max(0, availableSize.Width - Left.DesiredSize.Width - Right.DesiredSize.Width), availableSize.Height));
        _isStacked = Text.DesiredSize.Height > ButtonsHeight;
        if (!_isStacked)
        {
            return new Size(availableSize.Width, ButtonsHeight);
        }

        Text.Measure(availableSize);
        return new Size(availableSize.Width, Text.DesiredSize.Height + ButtonsHeight);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        var (left, right) = (Left.DesiredSize.Width, Right.DesiredSize.Width);
        var top = finalSize.Height - ButtonsHeight;
        Left.Arrange(new Rect(0, top, left, ButtonsHeight));
        Right.Arrange(new Rect(finalSize.Width - right, top, right, ButtonsHeight));
        Text.Arrange(_isStacked
            ? new Rect(0, 0, finalSize.Width, top)
            : new Rect(left, 0, Math.Max(0, finalSize.Width - left - right), finalSize.Height));
        return finalSize;
    }
}
