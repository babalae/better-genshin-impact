using Microsoft.Xaml.Behaviors;
using System.Windows;
using System.Windows.Controls;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>内容变长时保持显示末尾，用于对话；用户向上翻看时不打扰，换成另一组内容时重新显示末尾。</summary>
public sealed class StickToEndBehavior : Behavior<ScrollViewer>
{
    /// <summary>离末尾多近时算作停在末尾。</summary>
    private const double Tolerance = 24;

    /// <summary><see cref="ContentKey"/> 的依赖属性。</summary>
    public static readonly DependencyProperty ContentKeyProperty = DependencyProperty.Register(nameof(ContentKey), typeof(object),
        typeof(StickToEndBehavior), new PropertyMetadata(null, (sender, _) => ((StickToEndBehavior)sender).IsAtEnd = true));

    /// <summary><see cref="IsAtEnd"/> 的依赖属性。</summary>
    public static readonly DependencyProperty IsAtEndProperty = DependencyProperty.Register(nameof(IsAtEnd), typeof(bool),
        typeof(StickToEndBehavior), new PropertyMetadata(true));

    /// <summary>当前内容的标识，例如对话对象。</summary>
    public object? ContentKey
    {
        get => GetValue(ContentKeyProperty);
        set => SetValue(ContentKeyProperty, value);
    }

    /// <summary>当前是否停在末尾，由这里写入；不在末尾时可以显示“回到末尾”的按钮。</summary>
    public bool IsAtEnd
    {
        get => (bool)GetValue(IsAtEndProperty);
        private set => SetValue(IsAtEndProperty, value);
    }

    /// <summary>开始监听滚动。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.ScrollChanged += OnScrollChanged;
    }

    /// <summary>停止监听。</summary>
    protected override void OnDetaching()
    {
        AssociatedObject.ScrollChanged -= OnScrollChanged;
        base.OnDetaching();
    }

    /// <summary>区分内容变化和用户滚动：停在末尾时内容变化就跟过去，其他情况记下是否停在末尾。</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs args)
    {
        // 内部的列表和文本框也会触发这个事件
        if (args.OriginalSource != AssociatedObject)
        {
            return;
        }

        if (IsAtEnd && (args.ExtentHeightChange != 0 || args.ViewportHeightChange != 0))
        {
            AssociatedObject.ScrollToEnd();
        }
        else
        {
            IsAtEnd = AssociatedObject.VerticalOffset >= AssociatedObject.ScrollableHeight - Tolerance;
        }
    }
}
