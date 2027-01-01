using System.Windows;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 按宽度切换排版：外层用 Below 写明不到多宽算窄，里面任何样式都可以用 IsNarrow 触发，不用知道自己放在哪里。
/// </summary>
/// <example>外层：behavior:NarrowLayout.Below="560"；里面：&lt;Trigger Property="behavior:NarrowLayout.IsNarrow" Value="True"&gt;</example>
public static class NarrowLayout
{
    /// <summary>不到这个宽度时使用窄的排版。</summary>
    public static readonly DependencyProperty BelowProperty = DependencyProperty.RegisterAttached(
        "Below", typeof(double), typeof(NarrowLayout), new PropertyMetadata(0d, OnBelowChanged));

    /// <summary>现在是否为窄的排版，由外层传给里面的全部内容。</summary>
    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.RegisterAttached(
        "IsNarrow", typeof(bool), typeof(NarrowLayout), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>读取不到多宽算窄。</summary>
    public static double GetBelow(DependencyObject element) => (double)element.GetValue(BelowProperty);

    /// <summary>设置不到多宽算窄。</summary>
    public static void SetBelow(DependencyObject element, double value) => element.SetValue(BelowProperty, value);

    /// <summary>读取现在是否为窄的排版。</summary>
    public static bool GetIsNarrow(DependencyObject element) => (bool)element.GetValue(IsNarrowProperty);

    /// <summary>设置现在是否为窄的排版。</summary>
    public static void SetIsNarrow(DependencyObject element, bool value) => element.SetValue(IsNarrowProperty, value);

    /// <summary>写明宽度后开始跟随控件的大小。</summary>
    private static void OnBelowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        element.SizeChanged -= OnSizeChanged;
        element.SizeChanged += OnSizeChanged;
    }

    /// <summary>宽度改变时重新判断。</summary>
    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        SetIsNarrow(element, e.NewSize.Width < GetBelow(element));
    }
}
