using System.Collections.Generic;
using System.Linq;
using System.Windows;
using BetterGenshinImpact.Service.I18n;
using Wpf.Ui.Controls;
using EmojiTextBlock = Emoji.Wpf.TextBlock;
using TextBlock = System.Windows.Controls.TextBlock;

namespace BetterGenshinImpact.View.SettingSearch;

/// <summary>
/// 页面元素树中的一个节点。折叠的卡片没有生成可视树，因此沿逻辑树查找，并记住上级。
/// </summary>
/// <param name="Element">界面元素</param>
/// <param name="Parent">上级节点，页面自身为 null</param>
/// <param name="Card">所在的最近一层卡片；标题也算在卡片内</param>
/// <param name="IsInHeader">是否位于该卡片的标题部分</param>
internal sealed record SettingElementNode(DependencyObject Element, SettingElementNode? Parent, SettingElementNode? Card, bool IsInHeader)
{
    /// <summary>本节点是否为设置卡片。</summary>
    public bool IsCard => Element is CardControl or CardExpander;

    /// <summary>全部上级，从近到远。</summary>
    public IEnumerable<SettingElementNode> Ancestors()
    {
        for (var node = Parent; node is not null; node = node.Parent) yield return node;
    }

    /// <summary>全部下级，按界面上的先后排列。</summary>
    public IEnumerable<SettingElementNode> Descendants()
    {
        foreach (var child in Children())
        {
            yield return child;
            foreach (var descendant in child.Descendants()) yield return descendant;
        }
    }

    /// <summary>文字的中文原文；写死的文字取自身。不是文字时返回 null。</summary>
    public string? ReadText() => Element switch
    {
        // 支持彩色表情的文字控件另外定义了自己的 Text 属性，必须先判断
        EmojiTextBlock emoji => TExtension.GetKey(emoji, EmojiTextBlock.TextProperty) ?? emoji.Text,
        TextBlock text => TExtension.GetKey(text, TextBlock.TextProperty) ?? text.Text,
        _ => null
    };

    /// <summary>直接下级。卡片分为标题和内容；CardControl 的标题不在逻辑树里，需要单独取出。</summary>
    private IEnumerable<SettingElementNode> Children()
    {
        return Element switch
        {
            CardControl card => HeaderAndContent(card.Header, card.Content),
            CardExpander card => HeaderAndContent(card.Header, card.Content),
            _ => LogicalTreeHelper.GetChildren(Element).OfType<DependencyObject>()
                .Select(child => new SettingElementNode(child, this, Card, IsInHeader))
        };
    }

    /// <summary>卡片的标题和内容。</summary>
    private IEnumerable<SettingElementNode> HeaderAndContent(object? header, object? content)
    {
        if (header is DependencyObject headerElement) yield return new SettingElementNode(headerElement, this, this, true);
        if (content is DependencyObject contentElement) yield return new SettingElementNode(contentElement, this, this, false);
    }
}
