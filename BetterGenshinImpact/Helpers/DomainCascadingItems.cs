using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.Service;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 秘境级联选择框的选项：第一级为国家，第二级为该国家的秘境（显示“秘境名 | 奖励”，Tag 为秘境名）。
/// 只列出真实的秘境；“跟随培养计划”属于秘境来源，由界面的单选项单独选择，不放在这里。
/// 最后一组为用户添加的自定义秘境（<see cref="AutoDomainConfig.CustomDomains"/>）。
/// </summary>
public static class DomainCascadingItems
{
    private static IReadOnlyList<ICascadingItem>? _items;

    public static IReadOnlyList<ICascadingItem> Items =>
        _items ??= BuildItems();

    private static readonly Dictionary<string, (int Order, string Text)> TalentRewardDisplays = new()
    {
        ["「自由」的哲学"] = (1, "「自由」(1/4)"),
        ["「抗争」的哲学"] = (2, "「抗争」(2/5)"),
        ["「诗文」的哲学"] = (3, "「诗文」(3/6)"),
        ["「繁荣」的哲学"] = (1, "「繁荣」(1/4)"),
        ["「勤劳」的哲学"] = (2, "「勤劳」(2/5)"),
        ["「黄金」的哲学"] = (3, "「黄金」(3/6)"),
        ["「浮世」的哲学"] = (1, "「浮世」(1/4)"),
        ["「风雅」的哲学"] = (2, "「风雅」(2/5)"),
        ["「天光」的哲学"] = (3, "「天光」(3/6)"),
        ["「诤言」的哲学"] = (1, "「诤言」(1/4)"),
        ["「巧思」的哲学"] = (2, "「巧思」(2/5)"),
        ["「笃行」的哲学"] = (3, "「笃行」(3/6)"),
        ["「公平」的哲学"] = (1, "「公平」(1/4)"),
        ["「正义」的哲学"] = (2, "「正义」(2/5)"),
        ["「秩序」的哲学"] = (3, "「秩序」(3/6)"),
        ["「角逐」的哲学"] = (1, "「角逐」(1/4)"),
        ["「焚燔」的哲学"] = (2, "「焚燔」(2/5)"),
        ["「纷争」的哲学"] = (3, "「纷争」(3/6)"),
        ["「月光」的哲学"] = (1, "「月光」(1/4)"),
        ["「乐园」的哲学"] = (2, "「乐园」(2/5)"),
        ["「浪迹」的哲学"] = (3, "「浪迹」(3/6)"),
        ["「慈爱」的哲学"] = (1, "「慈爱」(1/4)"),
        ["「坚忍」的哲学"] = (2, "「坚忍」(2/5)"),
        ["「荣光」的哲学"] = (3, "「荣光」(3/6)")
    };

    private static IReadOnlyList<ICascadingItem> BuildItems()
    {
        var items = MapLazyAssets.Get().CountryToDomains.Keys
            .Reverse()
            .Select(country => (ICascadingItem)new CascadingItem(
                country,
                MapLazyAssets.Get().CountryToDomains[country]
                    .AsEnumerable()
                    .Reverse()
                    .Select(d => (ICascadingItem)new CascadingItem(
                        d.Name! + " | " + FormatRewards(d.Rewards))
                    {
                        Tag = d.Name
                    })
            ))
            .ToList();
        // 自定义秘境放在最后：选择框打开时会自动展开第一个分组，空的分组放在前面会让它无法展开
        items.Add(new CascadingItem(CustomGroupLabel, CustomDomainChildren()));
        return items;
    }

    /// <summary>自定义秘境分组的标题。</summary>
    public const string CustomGroupLabel = "自定义秘境";

    /// <summary>
    /// 自定义秘境节点缓存，按标签复用同一个实例，保证选中值转换器返回的节点与下拉列表中的节点一致。
    /// </summary>
    private static readonly Dictionary<string, ICascadingItem> CustomItemCache = new();

    /// <summary><see cref="CustomItemCache"/> 的锁。</summary>
    private static readonly object CustomItemCacheLock = new();

    /// <summary>
    /// 自定义秘境节点（显示“秘境名 | 自定义·类型”，Tag 为秘境名）。
    /// 迭代器每次枚举都会重新读取配置，新增或删除后再次打开选择框即可看到变化。
    /// </summary>
    /// <returns>自定义秘境节点。</returns>
    private static IEnumerable<ICascadingItem> CustomDomainChildren()
    {
        // 集合只在界面线程修改，先取快照再枚举
        var entries = ConfigService.Config?.AutoDomainConfig.CustomDomains.ToList() ?? [];
        foreach (var entry in entries)
        {
            var label = $"{entry.Name} | 自定义·{CustomDomainTypes.GetLabel(entry.Type)}";
            ICascadingItem? item;
            lock (CustomItemCacheLock)
            {
                if (!CustomItemCache.TryGetValue(label, out item))
                {
                    item = new CascadingItem(label) { Tag = entry.Name };
                    CustomItemCache[label] = item;
                }
            }

            yield return item;
        }
    }

    private static string FormatRewards(IEnumerable<string> rewards)
    {
        return string.Join(" ", rewards
            .Select((reward, index) => TalentRewardDisplays.TryGetValue(reward, out var display)
                ? (display.Order, Index: index, display.Text)
                : (Order: int.MaxValue, Index: index, Text: reward))
            .OrderBy(reward => reward.Order)
            .ThenBy(reward => reward.Index)
            .Select(reward => reward.Text));
    }
}
