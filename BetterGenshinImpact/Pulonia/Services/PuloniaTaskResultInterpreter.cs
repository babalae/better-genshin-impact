using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 按任务类型解释节点结果：各执行器的关键结果键、获得物与资源类别都在这里描述，界面只负责格式化展示。
/// 只给出用户能看懂且实际返回的内容；没有登记中文名的扩展字段不展示，完整数据保留在运行记录文件中。
/// </summary>
public static class PuloniaTaskResultInterpreter
{
    /// <summary>
    /// 奖励汇总在结果数据中的路径，对应 ResinClaimData.Rewards 按 SoloTaskJson 序列化后的 items。
    /// </summary>
    public const string RewardItemsKey = "rewards.items";

    /// <summary>
    /// 体力计划的任务类型；结果按阶段展示。
    /// </summary>
    private static readonly string ResinPlanTaskType = PuloniaSoloTaskExecutor.ToTaskType(ResinPlanTask.TaskId);

    /// <summary>路线 CD 结果中“下次可执行时间”的字段名。</summary>
    private const string RouteNextEligibleKey = "route_next_eligible_at";

    /// <summary>Shell 的输出字段：结果键、标签与截断标记。</summary>
    private static readonly (string Key, string Label, string TruncatedKey)[] ShellOutputFields =
    [
        ("standard_output", "输出", "standard_output_truncated"), ("standard_error", "错误输出", "standard_error_truncated")
    ];

    /// <summary>
    /// 结果中不单独展示的字段：节点状态、说明文字或获得物已经表达了同样的内容，或只用于排查问题。
    /// </summary>
    private static readonly HashSet<string> HiddenKeys = new(
    [
        "rewards", "collected_items", "is_success", "error_message", "route_basis", "route_rule_source", "route_last_success_at"
    ], StringComparer.Ordinal);

    /// <summary>
    /// 快照节点资源路径的中文标签。
    /// </summary>
    public static string GetResourcePathLabel(string taskType) => taskType switch
    {
        "pathing" => "路线文件", "javascript" => "JS 项目目录", "keymouse" => "录制文件", _ => "资源路径"
    };

    /// <summary>
    /// 读取节点识别到的获得物：领奖任务的奖励（rewards.items），或地图追踪的拾取统计（collected_items）。
    /// </summary>
    /// <param name="result">节点尝试结果。</param>
    /// <returns>获得物列表；没有识别到或执行器不统计时为空。</returns>
    public static IReadOnlyList<PuloniaTaskGain> ReadGains(PuloniaTaskNodeResult result)
    {
        // 1. 奖励：每项必须带 name，否则是其他执行器的同名数据，不解释
        if (result.Data.SelectToken(RewardItemsKey) is JArray items
            && items.All(item => item is JObject entry && entry["name"] is { Type: JTokenType.String }))
            return items.OfType<JObject>().Select(item => new PuloniaTaskGain(item.Value<string>("name")!,
                item["count"] is { Type: JTokenType.Integer } count ? count.Value<int>() : null)).ToArray();
        // 2. 地图追踪的拾取统计：物品名 → 数量
        if (result.Data["collected_items"] is JObject collected)
            return collected.Properties().Select(item => new PuloniaTaskGain(item.Name,
                item.Value is { Type: JTokenType.Integer } count ? count.Value<int>() : null)).ToArray();
        return [];
    }

    /// <summary>
    /// 分类型挑选关键结果并保持展示顺序：树脂使用、类型关键字段，最后是其余有中文名的字段。
    /// 获得物由 <see cref="ReadGains"/> 读取，这里不重复列出。
    /// </summary>
    /// <param name="result">节点尝试结果。</param>
    /// <returns>按展示顺序排列的结果项；没有可展示的内容时为空列表。</returns>
    public static IReadOnlyList<PuloniaTaskResultEntry> ReadEntries(PuloniaTaskNodeResult result)
    {
        // 没有执行的任务（例如路线还在 CD）没有结果，跳过的原因已经写在说明文字里
        if (result.Attempt == 0)
            return [];
        var entries = new List<PuloniaTaskResultEntry>();
        var handled = new HashSet<string>(HiddenKeys, StringComparer.Ordinal);
        var data = result.Data;
        // 1. 树脂使用
        if (data["resin"] is JObject resin)
        {
            handled.Add("resin");
            try
            {
                var report = SoloTaskJson.Deserialize<ResinUsageReport>(resin.ToString());
                report.Claims ??= new();
                report.Consumed ??= new();
                entries.Add(new PuloniaTaskResultEntry("树脂使用", new JValue(ResinUsageText.Report(report))));
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException)
            {
                // 损坏或其他执行器的 resin 数据不推算出一份报告，也不展示原始内容。
            }
        }
        // 2. 各类型的关键结果
        if (result.TaskType == "shell")
            AddShellFields(entries, handled, data);
        else if (result.TaskType == "pathing")
            AddPathingFields(entries, handled, data);
        else if (result.TaskType == ResinPlanTaskType)
            AddResinPlanFields(entries, handled, data);
        // 3. 其余字段只展示登记了中文名且有内容的
        foreach (var property in data.Properties().Where(item => !handled.Contains(item.Name) && HasContent(item.Value)))
            if (PuloniaTaskFieldNames.GetDisplayName(property.Name) is var label && label != property.Name)
                entries.Add(new PuloniaTaskResultEntry(label, property.Value));
        return entries;
    }

    /// <summary>值是否有可展示的内容；空文字、空集合与 null 不展示。</summary>
    /// <param name="value">执行器返回的值。</param>
    private static bool HasContent(JToken value) => value.Type switch
    {
        JTokenType.Null or JTokenType.Undefined => false,
        JTokenType.String => !string.IsNullOrWhiteSpace(value.Value<string>()),
        _ => value is not JContainer container || container.HasValues
    };

    /// <summary>解释 Shell 结果：退出码与有内容的输出；输出过长被截断时在标签中说明。</summary>
    /// <param name="entries">结果项列表。</param>
    /// <param name="handled">已处理的字段名。</param>
    /// <param name="data">节点结果数据。</param>
    private static void AddShellFields(List<PuloniaTaskResultEntry> entries, HashSet<string> handled, JObject data)
    {
        handled.Add("exit_code");
        if (data["exit_code"] is { Type: JTokenType.Integer } exitCode)
            entries.Add(new PuloniaTaskResultEntry("退出码", exitCode));
        foreach (var (key, label, truncatedKey) in ShellOutputFields)
        {
            handled.Add(key);
            handled.Add(truncatedKey);
            if (data[key] is { } output && HasContent(output))
                entries.Add(new PuloniaTaskResultEntry(label + (data.Value<bool?>(truncatedKey) == true ? "（过长，只保留了一部分）" : ""), output));
        }
    }

    /// <summary>
    /// 解释体力计划结果：预算一行，每个阶段一行“结果：说明”；全部奖励另由 ReadGains 合并给出。
    /// </summary>
    private static void AddResinPlanFields(List<PuloniaTaskResultEntry> entries, HashSet<string> handled, JObject data)
    {
        if (data["budget"] is JObject budget)
        {
            handled.Add("budget");
            entries.Add(new PuloniaTaskResultEntry("体力预算", new JValue(FormatResinPlanBudget(budget))));
        }

        // 活动识别结果一行；未执行识别（旧记录或 null）时不展示
        if (data.ContainsKey("events"))
        {
            handled.Add("events");
            if (data["events"] is JObject events)
                entries.Add(new PuloniaTaskResultEntry("活动识别", new JValue(FormatResinPlanEvents(events))));
        }

        if (data["steps"] is not JArray steps)
            return;
        handled.Add("steps");
        var index = 0;
        foreach (var step in steps.OfType<JObject>())
        {
            index++;
            entries.Add(new PuloniaTaskResultEntry($"第 {index} 步 · {step.Value<string>("name")}",
                new JValue(FormatResinPlanStep(step))));
        }
    }

    /// <summary>格式化体力计划的预算行。</summary>
    private static string FormatResinPlanBudget(JObject budget)
    {
        var max = budget.Value<int?>("max_resin") ?? 0;
        var condensed = budget["start_condensed"] is { Type: JTokenType.Integer } value ? value.ToString() : "数量未识别";
        var text = (max > 0 ? $"最多 {max} 点" : "全部可用树脂")
                   + $"；开始时原粹 {budget.Value<int?>("start_original") ?? 0}、浓缩 {condensed}"
                   + $"；领奖共消耗 {budget.Value<int?>("spent_points") ?? 0} 点";
        var crafted = budget.Value<int?>("crafted_condensed") ?? 0;
        return crafted > 0 ? text + $"；合成浓缩 {crafted} 个" : text;
    }

    /// <summary>格式化体力计划的活动识别：移涌活动与紊乱爆发期状态。</summary>
    private static string FormatResinPlanEvents(JObject events)
    {
        if (events.Value<bool?>("recognized") != true)
        {
            var message = events.Value<string>("message");
            return string.IsNullOrWhiteSpace(message) ? "未能识别活动页，按没有活动处理" : $"未能识别活动页（{message}），按没有活动处理";
        }

        // 每个移涌活动显示为“名称（今日剩余双倍 3/3）”；未知的活动值（例如后续版本新增）按原文展示
        var overflows = (events["overflows"] as JArray)?.OfType<JObject>()
            .Select(item =>
            {
                var text = item.Value<string>("event") ?? string.Empty;
                var name = Enum.TryParse<ResinPlanOverflowEvent>(text, out var value) ? ResinPlanEventDetector.DisplayName(value) : text;
                var remaining = ResinPlanEventDetector.FormatRemaining(new ResinPlanOverflowStatus
                {
                    RemainingClaims = item.Value<int?>("remaining_claims"),
                    DailyClaims = item.Value<int?>("daily_claims")
                });
                return $"{name}（今日剩余双倍 {remaining}）";
            })
            .ToArray() ?? [];
        var burst = Enum.TryParse<StygianBurstState>(events.Value<string>("stygian_burst"), out var state)
            ? ResinPlanEventDetector.DisplayName(state)
            : "未识别";
        return (overflows.Length > 0 ? "移涌活动：" + string.Join("、", overflows) : "没有移涌活动")
               + "；幽境危战紊乱爆发期：" + burst;
    }

    /// <summary>格式化体力计划的一个阶段：结果、对象、说明与本步奖励。</summary>
    private static string FormatResinPlanStep(JObject step)
    {
        var kind = step.Value<string>("kind") switch
        {
            nameof(SoloTaskResultKind.Succeeded) => "成功",
            nameof(SoloTaskResultKind.Unverified) => "已执行，未核验",
            nameof(SoloTaskResultKind.Partial) => "部分完成",
            nameof(SoloTaskResultKind.Failed) => "失败",
            _ => "跳过"
        };
        var target = step.Value<string>("target");
        var text = string.IsNullOrWhiteSpace(target) ? kind : $"{kind}（{target}）";
        var message = step.Value<string>("message");
        if (!string.IsNullOrWhiteSpace(message))
            text += "：" + message;
        if (step.Value<bool?>("executed") != true)
            return text;

        // 只列出子任务实际识别到的奖励；不具备识别能力的任务明确标注，不推算收益
        var rewards = (step.SelectToken("rewards.items") as JArray)?.OfType<JObject>()
            .Select(item => $"{item.Value<string>("name")} ×{item.Value<int?>("count") ?? 0}").ToArray() ?? [];
        if (rewards.Length > 0)
            text += "；奖励：" + string.Join("、", rewards);
        else if (step.Value<bool?>("rewards_recognized") != true && (step.SelectToken("resin.claim_count")?.Value<int?>() ?? 0) > 0)
            text += "；此任务暂不识别奖励";
        return text;
    }

    /// <summary>
    /// 解释地图追踪结果：战斗与复活次数只在发生过时展示，路线 CD 展示材料、刷新规则与下次可执行时间。
    /// 是否完整执行由节点状态表达，失败原因就是节点的说明文字，拾取由 <see cref="ReadGains"/> 给出。
    /// </summary>
    /// <param name="entries">结果项列表。</param>
    /// <param name="handled">已处理的字段名。</param>
    /// <param name="data">节点结果数据。</param>
    private static void AddPathingFields(List<PuloniaTaskResultEntry> entries, HashSet<string> handled, JObject data)
    {
        foreach (var (key, label) in new[] { ("success_fight_count", "战斗次数"), ("revive_count", "复活次数") })
        {
            handled.Add(key);
            if (data[key] is { Type: JTokenType.Integer } count && count.Value<int>() > 0)
                entries.Add(new PuloniaTaskResultEntry(label, count));
        }
        // 时间以 UTC ISO 字符串保存，按本机时间展示，与跳过消息和 CD 总览一致
        handled.Add(RouteNextEligibleKey);
        if (DateTimeOffset.TryParse(data.Value<string>(RouteNextEligibleKey), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            entries.Add(new PuloniaTaskResultEntry(PuloniaTaskFieldNames.GetDisplayName(RouteNextEligibleKey),
                new JValue(time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))));
    }
}
