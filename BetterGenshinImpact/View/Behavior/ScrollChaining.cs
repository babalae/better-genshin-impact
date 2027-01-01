using System.Windows;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 页面中间的小滚动区域滚到头以后，滚轮继续滚动外层页面，避免鼠标停在上面时页面滚不动。
/// </summary>
public static class ScrollChaining
{
    /// <summary>向控件模板内的滚动区域继承，默认不改变现有行为。</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ScrollChaining),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>读取控件或其父级指定的设置。</summary>
    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    /// <summary>指定此控件及其内部滚动区域滚到头后滚动外层页面。</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);
}
