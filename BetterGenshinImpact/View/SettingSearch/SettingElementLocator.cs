using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BetterGenshinImpact.Service.SettingSearch;

namespace BetterGenshinImpact.View.SettingSearch;

/// <summary>
/// 按搜索条目中的各级名称在页面里找到对应的控件，规则与 <see cref="SettingXamlReader"/> 一致。
/// </summary>
internal static class SettingElementLocator
{
    /// <summary>查找设置项；页面结构与条目对不上时返回 null。</summary>
    /// <param name="page">页面</param>
    /// <param name="entry">卡片或行</param>
    public static SettingElementNode? Find(DependencyObject page, SettingSearchEntry entry)
    {
        // 1. 从外到内逐层进入卡片
        var scope = new SettingElementNode(page, null, null, false);
        var cardCount = entry.Kind == SettingSearchEntryKind.Card ? entry.Path.Count : entry.Path.Count - 1;
        foreach (var title in entry.Path.Take(cardCount))
        {
            if (PreferVisible(scope.Descendants().Where(node => node.IsCard && ReadCardTitle(node) == title)) is not { } card) return null;
            scope = card;
        }
        if (entry.Kind == SettingSearchEntryKind.Card) return scope;

        // 2. 在最内层卡片的内容里找标题文字，不进入更内层的卡片
        var text = PreferVisible(scope.Descendants()
            .Where(node => ReferenceEquals(node.Card, scope) && !node.IsInHeader && node.ReadText() == entry.Title));
        return text is null ? null : FindRow(text);
    }

    /// <summary>卡片标题：标题部分的第一段文字。</summary>
    private static string? ReadCardTitle(SettingElementNode card)
        => card.Descendants().TakeWhile(node => node.IsInHeader && ReferenceEquals(node.Card, card))
            .Select(node => node.ReadText()).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));

    /// <summary>由标题文字向外找到同时包含控件的一行；没有控件时取文字所在的面板。</summary>
    private static SettingElementNode FindRow(SettingElementNode text)
        => text.Ancestors().TakeWhile(node => !node.IsCard)
               .FirstOrDefault(node => node.Descendants().Any(child => child.Element is Control))
           ?? text.Parent!;

    /// <summary>不同模式下可能有同名的设置，优先取当前显示的。</summary>
    private static SettingElementNode? PreferVisible(IEnumerable<SettingElementNode> nodes)
    {
        SettingElementNode? first = null;
        foreach (var node in nodes)
        {
            if (node.Ancestors().Prepend(node).All(item => item.Element is not UIElement { Visibility: not Visibility.Visible })) return node;
            first ??= node;
        }
        return first;
    }
}
