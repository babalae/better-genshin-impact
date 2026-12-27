using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>
/// 从设置页的 XAML 中提取设置项，新增设置项时不需要另外登记。识别两种现有写法：
/// 1. 卡片：CardControl 或 CardExpander，标题是 Header 里的第一段文字；
/// 2. 行：卡片内同时含有文字和控件的 Grid，标题是其中的第一段文字。
/// 模板生成的内容（例如遮罩样式的各个分组）没有固定文字，不提取。
/// </summary>
public static class SettingXamlReader
{
    /// <summary>常用说法的特性名，写在标题文字上，见 <c>View/Behavior/SettingSearch.cs</c>。</summary>
    private const string KeywordsAttribute = "SettingSearch.Keywords";

    /// <summary>可以操作的控件；行里至少要有一个，否则只是说明文字。</summary>
    private static readonly HashSet<string> ControlNames =
    [
        "ToggleSwitch", "ToggleButton", "CheckBox", "RadioButton", "ComboBox", "TextBox", "NumberBox", "PasswordBox", "Slider",
        "Button", "HyperlinkButton", "DropDownButton", "SplitButton", "AutoSuggestBox", "HotKeyTextBox", "CombatStrategyPicker"
    ];

    /// <summary>控件上保存设置值的属性；其他属性的绑定只影响显示。</summary>
    private static readonly HashSet<string> ValueAttributes =
        ["IsChecked", "Text", "Value", "SelectedItem", "SelectedValue", "SelectedIndex", "SelectedCascadingItem", "Strategy"];

    /// <summary>
    /// 提取一个页面的全部设置项，按界面上的先后排列。
    /// </summary>
    /// <param name="page">页面 XAML 的根元素</param>
    /// <param name="resolveView">按类名取得内嵌视图的 XAML；不是内嵌视图时返回 null</param>
    public static IReadOnlyList<SettingXamlItem> Read(XElement page, Func<string, XElement?> resolveView)
    {
        var items = new List<SettingXamlItem>();
        ReadChildren(page, [], items, resolveView);
        return items;
    }

    /// <summary>依次处理子元素。</summary>
    private static void ReadChildren(XElement parent, IReadOnlyList<string> path, List<SettingXamlItem> items, Func<string, XElement?> resolveView)
    {
        foreach (var child in parent.Elements()) ReadElement(child, path, items, resolveView);
    }

    /// <summary>识别一个元素：内嵌视图、卡片、行，其余继续向内查找。</summary>
    private static void ReadElement(XElement element, IReadOnlyList<string> path, List<SettingXamlItem> items, Func<string, XElement?> resolveView)
    {
        if (IsTemplateOrResource(element)) return;

        // 1. 内嵌视图：设置项写在另一个文件里，视为就在这个位置
        if (resolveView(element.Name.LocalName) is { } view)
        {
            ReadChildren(view, path, items, resolveView);
            return;
        }

        // 2. 卡片：记录标题，再处理标题以外的内容
        if (IsCard(element))
        {
            var header = element.Elements().FirstOrDefault(child => child.Name.LocalName == element.Name.LocalName + ".Header");
            var headerTexts = header is null ? [] : FindTexts(header).ToArray();
            var contentPath = path;
            if (headerTexts.Length > 0)
            {
                contentPath = [.. path, headerTexts[0].Text];
                // CardControl 的控件就在卡片里；CardExpander 里的控件属于各行，只有标题栏上的才属于卡片
                items.Add(CreateItem(true, contentPath, headerTexts, element.Name.LocalName == "CardControl" ? element : header!));
            }
            foreach (var child in element.Elements().Where(child => child != header)) ReadElement(child, contentPath, items, resolveView);
            return;
        }

        // 3. 行：只识别卡片内的，且不再包含更小的行
        if (path.Count > 0 && element.Name.LocalName == "Grid" && ContainsControl(element) && !ContainsNestedRow(element))
        {
            var texts = FindRowTexts(element).ToArray();
            if (texts.Length > 0)
            {
                items.Add(CreateItem(false, [.. path, texts[0].Text], texts, element));
                return;
            }
        }

        ReadChildren(element, path, items, resolveView);
    }

    /// <summary>由标题和其后的文字生成设置项；第二段文字作为说明，<paramref name="scope"/> 内的控件属于这个设置项。</summary>
    private static SettingXamlItem CreateItem(bool isCard, IReadOnlyList<string> path, IReadOnlyList<(string Text, XElement Element)> texts, XElement scope)
    {
        var keywords = texts[0].Element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == KeywordsAttribute)?.Value;
        return new SettingXamlItem(isCard, path, texts.Count > 1 ? texts[1].Text : string.Empty,
            keywords?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [], FindBindings(scope).DistinctBy(binding => binding.Path).ToArray());
    }

    /// <summary>元素内各控件的值绑定到的设置，按出现顺序；同一设置只取第一个。</summary>
    private static IEnumerable<SettingXamlBinding> FindBindings(XElement scope)
    {
        string? label = null;
        foreach (var element in scope.Descendants())
        {
            // 每个控件的文字从上一个控件之后开始，第一段是名称，其后是说明
            if (element.Name.LocalName == "TextBlock")
            {
                label ??= ReadText(element);
                continue;
            }

            var path = element.Attributes().Where(attribute => ValueAttributes.Contains(attribute.Name.LocalName))
                .Select(attribute => ReadBindingPath(attribute.Value)).FirstOrDefault(path => path is not null);
            if (path is null) continue;
            yield return new SettingXamlBinding(path, label);
            label = null;
        }
    }

    /// <summary>读取 <c>{Binding 路径, …}</c> 或 <c>{Binding Path=路径, …}</c> 中的路径；其他内容返回 null。</summary>
    private static string? ReadBindingPath(string value)
    {
        const string prefix = "{Binding ";
        if (!value.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var path = value[prefix.Length..].TrimEnd('}').Split(',')[0].Trim();
        if (path.StartsWith("Path=", StringComparison.Ordinal)) path = path["Path=".Length..];
        return path.Contains('=') ? null : path;
    }

    /// <summary>元素内的全部固定文字。</summary>
    private static IEnumerable<(string Text, XElement Element)> FindTexts(XElement parent)
    {
        foreach (var child in parent.Elements())
        {
            if (IsTemplateOrResource(child)) continue;
            if (child.Name.LocalName == "TextBlock")
            {
                if (ReadText(child) is { } text) yield return (text, child);
                continue;
            }
            foreach (var item in FindTexts(child)) yield return item;
        }
    }

    /// <summary>行的文字：只看 Grid 自身和其中的 StackPanel，不进入按钮等控件内部。</summary>
    private static IEnumerable<(string Text, XElement Element)> FindRowTexts(XElement parent)
    {
        foreach (var child in parent.Elements())
        {
            if (child.Name.LocalName == "TextBlock" && ReadText(child) is { } text) yield return (text, child);
            if (child.Name.LocalName != "StackPanel") continue;
            foreach (var item in FindRowTexts(child)) yield return item;
        }
    }

    /// <summary>读取 TextBlock 的固定文字：<c>{i18n:T 原文}</c> 取原文；绑定等其他标记扩展没有固定文字，返回 null。</summary>
    private static string? ReadText(XElement textBlock)
    {
        var value = textBlock.Attribute("Text")?.Value;
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.StartsWith('{') ? TExtension.ParseKey(value) : value;
    }

    /// <summary>内部是否还有含文字和控件的 Grid 或卡片。</summary>
    private static bool ContainsNestedRow(XElement grid)
        => grid.Descendants().Any(child => (child.Name.LocalName == "Grid" || IsCard(child)) && ContainsControl(child) && FindTexts(child).Any());

    /// <summary>内部是否有可以操作的控件。</summary>
    private static bool ContainsControl(XElement element)
        => element.Descendants().Any(child => ControlNames.Contains(child.Name.LocalName));

    /// <summary>是否为设置卡片。</summary>
    private static bool IsCard(XElement element) => element.Name.LocalName is "CardControl" or "CardExpander";

    /// <summary>模板、样式和资源不是界面上的固定内容。</summary>
    private static bool IsTemplateOrResource(XElement element)
        => element.Name.LocalName is "DataTemplate" or "ControlTemplate" or "Style" || element.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal);
}
