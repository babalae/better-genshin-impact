using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Agent.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 比较计划、战斗队伍等完整内容的前后差别，列出新增、移除和改动的部分，用于确认卡片。
/// 列表中的对象按 ID 对应，位置用对象自己的名称表示。
/// </summary>
internal static class JsonChangeFinder
{
    /// <summary>值最多显示的长度。</summary>
    private const int MaxValueLength = 120;

    /// <summary>由软件维护、不需要用户确认的字段。</summary>
    private static readonly HashSet<string> IgnoredNames = ["revision", "schema_version", "updated_at", "created_at"];

    /// <summary>显示用的 JSON 选项，中文不转义。</summary>
    private static readonly JsonSerializerOptions DisplayOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>找出全部差别。</summary>
    /// <param name="before">改前的内容；新建时为 null。</param>
    /// <param name="after">改后的内容。</param>
    public static IReadOnlyList<AgentApprovalRow> Find(JsonNode? before, JsonNode? after)
    {
        var rows = new List<AgentApprovalRow>();
        Compare(before, after, [], rows);
        return rows;
    }

    /// <summary>值的显示文字。</summary>
    public static string Format(JsonNode? value)
    {
        var text = value switch
        {
            null => "无",
            JsonValue item when item.TryGetValue<bool>(out var isOn) => isOn ? "开" : "关",
            JsonValue item when item.TryGetValue<string>(out var content) => content.Length == 0 ? "空" : content,
            _ => value.ToJsonString(DisplayOptions)
        };
        return text.Length > MaxValueLength ? text[..MaxValueLength] + "…" : text;
    }

    /// <summary>比较同一位置的两个值。</summary>
    /// <param name="before">改前的值。</param>
    /// <param name="after">改后的值。</param>
    /// <param name="path">从外到内的名称。</param>
    /// <param name="rows">找到的差别。</param>
    private static void Compare(JsonNode? before, JsonNode? after, string[] path, List<AgentApprovalRow> rows)
    {
        if (JsonNode.DeepEquals(before, after))
        {
            return;
        }

        if (after is JsonObject newObject && before is null or JsonObject && after is JsonObject)
        {
            var oldObject = before as JsonObject;
            foreach (var name in newObject.Select(item => item.Key).Union(oldObject?.Select(item => item.Key) ?? []).Where(name => !IgnoredNames.Contains(name)))
            {
                Compare(oldObject?[name], newObject[name], [.. path, PuloniaTaskFieldNames.GetDisplayName(name)], rows);
            }

            return;
        }

        if (after is JsonArray newItems && before is null or JsonArray && after is JsonArray && IsObjectList(before) && IsObjectList(after))
        {
            CompareItems(before as JsonArray ?? [], newItems, path, rows);
            return;
        }

        rows.Add(new AgentApprovalRow(path.LastOrDefault() ?? "内容", GetLocation(path[..^Math.Min(1, path.Length)]), before is null ? null : Format(before), Format(after)));
    }

    /// <summary>比较由对象组成的列表。</summary>
    private static void CompareItems(JsonArray before, JsonArray after, string[] path, List<AgentApprovalRow> rows)
    {
        var oldItems = before.ToDictionary(GetKey);
        foreach (var item in after)
        {
            var label = GetLabel(item!);
            if (oldItems.Remove(GetKey(item), out var oldItem))
            {
                Compare(oldItem, item, [.. path, label], rows);
                continue;
            }

            rows.Add(new AgentApprovalRow(label, GetLocation(path), null, "新增"));
            // 新增分组时把里面的任务也列出来
            if (item!["children"] is JsonArray children)
            {
                CompareItems([], children, [.. path, label], rows);
            }
        }

        rows.AddRange(oldItems.Values.Select(item => new AgentApprovalRow(GetLabel(item!), GetLocation(path), null, "移除")));
        var order = before.Select(GetKey).Where(key => after.Any(item => GetKey(item) == key));
        if (!order.SequenceEqual(after.Select(GetKey).Where(key => before.Any(item => GetKey(item) == key))))
        {
            rows.Add(new AgentApprovalRow(path.LastOrDefault() ?? "列表", GetLocation(path[..^Math.Min(1, path.Length)]), null, "调整顺序"));
        }
    }

    /// <summary>是否为可以逐项对应的对象列表：每项都是对象，标识各不相同。</summary>
    private static bool IsObjectList(JsonNode? node)
        => node is null || node is JsonArray items && items.All(item => item is JsonObject) && items.Select(GetKey).Distinct().Count() == items.Count;

    /// <summary>列表中对象的标识；没有 ID 时用全部内容。</summary>
    private static string GetKey(JsonNode? item) => item?["id"] is JsonValue id ? id.ToString() : item?.ToJsonString() ?? string.Empty;

    /// <summary>列表中对象的名称；触发器用运行时间表示。</summary>
    private static string GetLabel(JsonNode item)
        => item["hotkey"]?.ToString() is { Length: > 0 } hotkey && item["kind"]?.ToString().Equals("hotkey", StringComparison.OrdinalIgnoreCase) == true ? $"快捷键 {hotkey}"
            : item["cron"]?.ToString() is { Length: > 0 } cron ? PuloniaCronDescriber.Describe(cron)
            : item["name"]?.ToString() is { Length: > 0 } name ? name
            : item["id"]?.ToString() ?? "一项内容";

    /// <summary>所在位置；最上层时为 null。</summary>
    private static string? GetLocation(string[] path) => path.Length == 0 ? null : string.Join(" › ", path);
}
