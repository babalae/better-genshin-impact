using System.Windows;
using System.Windows.Controls;
using Microsoft.Xaml.Behaviors;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 结果列表的滚动：选中项改变时滚动到可见位置，用于焦点不在列表、由搜索框方向键移动选择的场景；
/// 换成另一组内容时回到顶部，同一组内容刷新时保持原来的位置。
/// </summary>
public sealed class ListBoxSelectionScrollBehavior : Behavior<ListBox>
{
    /// <summary><see cref="ContentKey"/> 的依赖属性。</summary>
    public static readonly DependencyProperty ContentKeyProperty = DependencyProperty.Register(nameof(ContentKey), typeof(string),
        typeof(ListBoxSelectionScrollBehavior), new PropertyMetadata(null, (sender, _) => ((ListBoxSelectionScrollBehavior)sender).ScrollToTop()));

    /// <summary>当前内容的标识，例如搜索文字或分类名称；在列表内容更新之后改变。</summary>
    public string? ContentKey
    {
        get => (string?)GetValue(ContentKeyProperty);
        set => SetValue(ContentKeyProperty, value);
    }

    /// <summary>开始监听选择变化。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.SelectionChanged += OnSelectionChanged;
    }

    /// <summary>停止监听。</summary>
    protected override void OnDetaching()
    {
        AssociatedObject.SelectionChanged -= OnSelectionChanged;
        base.OnDetaching();
    }

    /// <summary>滚动到新的选中项。</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AssociatedObject.SelectedItem is { } item) AssociatedObject.ScrollIntoView(item);
    }

    /// <summary>回到顶部；有选中项时显示选中项。列表没有显示时不处理，重新显示时内容标识会再次改变。</summary>
    private void ScrollToTop()
    {
        if (AssociatedObject is { IsVisible: true, Items.Count: > 0 } list) list.ScrollIntoView(list.SelectedItem ?? list.Items[0]);
    }
}
