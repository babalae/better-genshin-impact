using System.Windows;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 设置搜索用到的附加属性，见 Docs/design/command-palette.md。只在 XAML 中写明，由 SettingXamlReader 从源码读取，运行时不起作用。
/// </summary>
public static class SettingSearch
{
    /// <summary>
    /// 用户的常用说法，空格分隔，写在设置项的标题文字上，例如“自动伐木”写“砍树 木头”。
    /// 名称和说明里已有的字不必重复。
    /// </summary>
    public static readonly DependencyProperty KeywordsProperty = DependencyProperty.RegisterAttached(
        "Keywords", typeof(string), typeof(SettingSearch), new PropertyMetadata(null));

    /// <summary>读取常用说法。</summary>
    public static string? GetKeywords(DependencyObject element) => (string?)element.GetValue(KeywordsProperty);

    /// <summary>设置常用说法。</summary>
    public static void SetKeywords(DependencyObject element, string? value) => element.SetValue(KeywordsProperty, value);
}
