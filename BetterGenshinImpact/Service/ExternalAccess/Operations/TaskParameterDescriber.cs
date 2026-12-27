using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>
/// 给任务参数的 JSON Schema 补充填写时需要的内容：<c>title</c> 为中文名，<c>description</c> 为说明，
/// <c>x-choices</c> 为建议的可选内容，<c>x-advanced</c> 表示通常不需要填写。
/// </summary>
public sealed class TaskParameterDescriber
{
    /// <summary>补充说明，不修改传入的 Schema。</summary>
    /// <param name="schema">参数 Schema。</param>
    /// <param name="taskType">任务类型。</param>
    /// <param name="advanced">通常不需要填写的参数。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<JsonNode?> DescribeAsync(JObject schema, string taskType, IReadOnlyList<string> advanced, CancellationToken ct)
    {
        var result = (JObject)schema.DeepClone();
        var strategies = await ListStrategiesAsync(PuloniaTaskParameterGuide.GetStrategyKinds(taskType), ct).ConfigureAwait(false);
        Describe(result, taskType, strategies);
        foreach (var name in advanced)
        {
            if (result["properties"]?[name] is JObject property)
            {
                property["x-advanced"] = true;
            }
        }

        return ExternalAccessJson.ToNode(result);
    }

    /// <summary>逐级补充对象各属性的说明。</summary>
    private static void Describe(JObject schema, string taskType, IReadOnlyList<string> strategies)
    {
        if (schema["items"] is JObject items)
        {
            Describe(items, taskType, strategies);
        }

        foreach (var property in (schema["properties"] as JObject)?.Properties() ?? [])
        {
            if (property.Value is not JObject child)
            {
                continue;
            }

            var key = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);
            if (PuloniaTaskFieldNames.GetDisplayName(key) is var title && title != key)
            {
                child["title"] = title;
            }

            if (PuloniaTaskParameterGuide.GetDescription(key) is { } description)
            {
                child["description"] = description;
            }

            if (GetChoices(key, taskType, strategies) is { } choices)
            {
                child["x-choices"] = new JArray(choices);
            }

            Describe(child, taskType, strategies);
        }
    }

    /// <summary>参数可以选择的内容；没有时为 null。</summary>
    /// <param name="key">蛇形参数名。</param>
    /// <param name="taskType">任务类型。</param>
    /// <param name="strategies">可以使用的战斗策略。</param>
    internal static IEnumerable<string>? GetChoices(string key, string taskType, IReadOnlyList<string> strategies)
    {
        if (key is "strategy" or "strategy_name" or "combat_strategy_path")
        {
            return strategies;
        }

        if (key == "guardian_avatar")
        {
            return SettingChoices.AvatarIndexes;
        }

        // 留空表示不使用备选秘境，或移涌期间跟随养成计划
        return PuloniaTaskParameterGuide.GetDomainPicker(key) is { } picker
            ? TrainingGuideDomainOptions.ForPicker(picker).SelectMany(country => country.Children ?? [])
                .Select(domain => domain.Tag).OfType<string>().Prepend(string.Empty)
            : PuloniaTaskParameterGuide.GetChoices(key, taskType);
    }

    /// <summary>列出可以使用的战斗策略。</summary>
    /// <param name="kinds">允许的策略类型。</param>
    /// <param name="ct">取消令牌。</param>
    internal static async Task<IReadOnlyList<string>> ListStrategiesAsync(CombatStrategyKind kinds, CancellationToken ct)
    {
        var catalog = await CombatStrategyCatalog.LoadAsync(kinds, ct).ConfigureAwait(false);
        List<string> strategies = [CombatStrategyResolver.AutoSelectName];
        if (kinds.HasFlag(CombatStrategyKind.Combo))
        {
            strategies.Add(AutoFightParam.ComboStrategyName);
        }

        strategies.AddRange(catalog.Roots.Values.SelectMany(CombatStrategyCatalog.Flatten).Select(node => node.Strategy?.Value).OfType<string>());
        return strategies;
    }
}
