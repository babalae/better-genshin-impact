using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Model.GameUI;
using BetterGenshinImpact.Helpers.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.VisualBasic.FileIO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// item.csv 元数据缓存：按物品名反查背包页面与页内排序。
/// 加载失败时返回空缓存，不影响既有任务。
/// </summary>
public static class ItemMetadataCache
{
    /// <summary>一条物品元数据：所属页、页内排序与别名组。</summary>
    private record struct ItemEntry(GridScreenName Page, int? SortOrder, string[] Aliases);

    /// <summary>物品元数据索引：正式 item_name 索引与别名反查索引。</summary>
    private sealed record MetadataIndex(
        Dictionary<string, ItemEntry> Entries,
        Dictionary<string, ItemEntry> AliasEntries);

    private static readonly ILogger _logger = App.GetLogger<LoggerMarker>();
    private static readonly MetadataIndex _index = LoadIndexOrEmpty();

    /// <summary>
    /// 仅用于日志分类的占位类型
    /// </summary>
    private sealed class LoggerMarker { }

    /// <summary>
    /// 查物品所属背包页面。先按正式 item_name，再按 aliases 列的别名查找。
    /// </summary>
    /// <param name="itemName">物品名称（可以是别名）。</param>
    /// <param name="page">命中的背包页面。</param>
    /// <returns>命中返回 true；否则 false。</returns>
    public static bool TryGetPage(string itemName, out GridScreenName page)
    {
        if (TryGetEntry(itemName, out var entry))
        {
            page = entry.Page;
            return true;
        }
        page = default;
        return false;
    }

    /// <summary>
    /// 查物品页内排序；空/无效返回 false。支持用别名反查。
    /// </summary>
    /// <param name="itemName">物品名称（可以是别名）。</param>
    /// <param name="sortOrder">命中的页内排序。</param>
    /// <returns>命中且有效返回 true；否则 false。</returns>
    public static bool TryGetSortOrder(string itemName, out int sortOrder)
    {
        if (TryGetEntry(itemName, out var entry) && entry.SortOrder.HasValue)
        {
            sortOrder = entry.SortOrder.Value;
            return true;
        }
        sortOrder = 0;
        return false;
    }

    /// <summary>
    /// 取某个物品名所属的别名组（含正式 item_name 本身）。未收录时返回仅含自身的数组。
    /// aliases 列为空时返回仅含自身的数组。
    /// </summary>
    /// <param name="itemName">物品名（正式名或别名）。</param>
    /// <returns>别名组，去重且包含自身。</returns>
    public static string[] GetAliases(string itemName)
    {
        if (TryGetEntry(itemName, out var entry) && entry.Aliases.Length > 0)
        {
            return entry.Aliases;
        }
        return [itemName];
    }

    /// <summary>
    /// 该物品是否存在多个可显示名称（aliases 列用 | 分隔出多个名字）。
    /// </summary>
    /// <param name="itemName">物品名（正式名或别名）。</param>
    /// <returns>名字多于一个时返回 true。</returns>
    public static bool IsAmbiguousName(string itemName) => GetAliases(itemName).Length > 1;

    /// <summary>先按正式 item_name，再按别名查找条目。</summary>
    private static bool TryGetEntry(string itemName, out ItemEntry entry)
    {
        if (_index.Entries.TryGetValue(itemName, out entry))
        {
            return true;
        }
        return _index.AliasEntries.TryGetValue(itemName, out entry);
    }

    /// <summary>
    /// 容错加载：异常时记日志并返回空缓存，避免影响进程启动。
    /// </summary>
    /// <returns>物品元数据索引。</returns>
    private static MetadataIndex LoadIndexOrEmpty()
    {
        try
        {
            return LoadIndex();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "加载物品元数据失败，将无法按物品名解析背包页面与排序");
            var empty = new Dictionary<string, ItemEntry>();
            return new MetadataIndex(empty, new Dictionary<string, ItemEntry>());
        }
    }

    /// <summary>
    /// 读取 Assets/Model/ItemV2/item.csv，按 item_name 缓存 page / sort_order / aliases。
    /// </summary>
    /// <returns>物品元数据索引。</returns>
    private static MetadataIndex LoadIndex()
    {
        var dict = new Dictionary<string, ItemEntry>();
        using var parser = new TextFieldParser(Global.Absolute(@"Assets\Model\ItemV2\item.csv"), Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");

        var headers = parser.ReadFields()!;
        int nameIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "item_name", StringComparison.OrdinalIgnoreCase));
        int pageIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "page", StringComparison.OrdinalIgnoreCase));
        int sortOrderIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "sort_order", StringComparison.OrdinalIgnoreCase));
        int aliasesIndex = Array.FindIndex(headers, h => string.Equals(h?.Trim(), "aliases", StringComparison.OrdinalIgnoreCase));

        while (!parser.EndOfData)
        {
            var columns = parser.ReadFields()!;
            string name = columns[nameIndex].Trim();
            string pageStr = columns[pageIndex].Trim();
            string sortStr = columns[sortOrderIndex].Trim();
            string? aliasesStr = aliasesIndex >= 0 && aliasesIndex < columns.Length ? columns[aliasesIndex] : null;

            if (!pageStr.TryGetEnumValueFromDescription(out GridScreenName? pageNullable) || pageNullable == null)
            {
                continue;
            }

            GridScreenName page = pageNullable.Value;
            int? sortOrder = null;
            if (!string.IsNullOrEmpty(sortStr) && int.TryParse(sortStr, out int parsed))
            {
                sortOrder = parsed;
            }

            string[] aliases = SplitAliases(aliasesStr);
            if (dict.TryGetValue(name, out var existing))
            {
                // 同一个 item_name 可能有多行（如不同星级/变体），合并别名组。
                dict[name] = existing with
                {
                    SortOrder = existing.SortOrder ?? sortOrder,
                    Aliases = existing.Aliases.Concat(aliases).Distinct().ToArray()
                };
            }
            else
            {
                dict[name] = new ItemEntry(page, sortOrder, aliases);
            }
        }

        // 别名索引：只补正式 item_name 找不到时的反查，不覆盖正式名映射。
        var aliasEntries = new Dictionary<string, ItemEntry>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, ItemEntry> pair in dict)
        {
            foreach (string alias in pair.Value.Aliases)
            {
                if (alias != pair.Key)
                {
                    aliasEntries.TryAdd(alias, pair.Value);
                }
            }
        }

        return new MetadataIndex(dict, aliasEntries);
    }

    /// <summary>
    /// 把 aliases 列（用 | 分隔）解析成去重的名字数组；数据生成时 aliases 已包含 item_name 自身。
    /// </summary>
    internal static string[] SplitAliases(string? raw)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (string part in raw.Split('|'))
            {
                string alias = part.Trim();
                if (alias.Length > 0 && !list.Contains(alias))
                {
                    list.Add(alias);
                }
            }
        }
        return list.ToArray();
    }
}
