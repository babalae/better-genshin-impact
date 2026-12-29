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
        typeof(StickToEndBehavior), new PropertyMetadata(null, (sender, _) => ((StickToEndBehavior)sender)._isAtEnd = true));

    /// <summary>当前是否停在末尾。</summary>
    private bool _isAtEnd = true;

    /// <summary>当前内容的标识，例如对话对象。</summary>
    public object? ContentKey
    {
        get => GetValue(ContentKeyProperty);
        set => SetValue(ContentKeyProperty, value);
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

    /// <summary>区分内容变化和用户滚动：内容变化时跟到末尾，用户滚动时记下是否停在末尾。</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs args)
    {
        // 内部的列表和文本框也会触发这个事件
        if (args.OriginalSource != AssociatedObject)
        {
            return;
        }

        if (args.ExtentHeightChange == 0 && args.ViewportHeightChange == 0)
        {
            _isAtEnd = AssociatedObject.VerticalOffset >= AssociatedObject.ScrollableHeight - Tolerance;
        }
        else if (_isAtEnd)
        {
            AssociatedObject.ScrollToEnd();
        }
    }
}
