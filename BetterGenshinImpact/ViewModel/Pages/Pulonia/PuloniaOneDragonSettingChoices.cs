using System;
using System.Linq;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Resin;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>一条龙设置卡片的展示选项；只修饰界面副本，不改变执行器 Schema。</summary>
internal static class PuloniaOneDragonSettingChoices
{
    /// <summary>为秘境、首领补充展示选项，为战斗策略与备选秘境标记专用选择器，并展开战斗对象。</summary>
    internal static JObject Decorate(string name, JObject schema, JToken? value, string taskType)
    {
        var result = (JObject)schema.DeepClone();
        var key = System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
        // 仅装饰界面 Schema，执行合同仍为封闭的嵌套 resin_usage 对象。
        if (key == "resin_usage" && ResinUsageViewModelSupport.GetTask(taskType) is not null)
        {
            result["x-resin-usage"] = taskType;
            return result;
        }
        // 战斗设置同样只标记界面形态，由战斗队伍卡片整体选择，不逐项展开
        if (key == "combat" && CombatCapabilityRegistry.Find(taskType) is not null)
        {
            result["x-combat-team"] = taskType;
            return result;
        }
        if (key is "strategy_name" or "combat_strategy_path")
        {
            result.Remove("enum");
            result["x-combat-strategy-kinds"] = (int)PuloniaTaskParameterGuide.GetStrategyKinds(taskType);
        }
        // 备选秘境与自动秘境设置页一致，使用按国家分组的秘境选择框，只列出真实秘境。
        // 体力计划的移涌活动秘境同样使用秘境选择框，只列出对应类型，并带“跟随培养计划 / 指定秘境”来源单选项；标记值为选项列表类型。
        var domainPicker = PuloniaTaskParameterGuide.GetDomainPicker(key);
        if (domainPicker is not null)
        {
            result.Remove("enum");
            result["x-domain-picker"] = domainPicker;
        }
        // 战斗策略使用独立字段形态，由选择控件扫描目录。
        var choices = PuloniaTaskParameterGuide.GetChoices(key, taskType);
        if (choices is not null)
        {
            // 外部导入的暂不可用选项仍显示，用户可以主动选择替代项。
            result["enum"] = new JArray(choices.Concat(value?.Type == JTokenType.String ? [value.Value<string>()!] : Array.Empty<string>()).Distinct());
        }
        result["description"] = PuloniaTaskParameterGuide.GetDescription(key)
            ?? result.Value<string>("description") ?? "未修改的设置继续使用参数来源中的值。";
        if (value is JObject values && key != "settings")
        {
            var properties = result["properties"] as JObject ?? new JObject(values.Properties()
                .Select(p => new JProperty(p.Name, InferSchema(p.Value))));
            result["properties"] = new JObject(properties.Properties().Select(p => new JProperty(p.Name,
                Decorate(p.Name, (JObject)p.Value, values[p.Name], taskType))));
        }
        return result;
    }

    /// <summary>只有值没有对象子 Schema 的额外参数，按现有 JSON 类型建立展示字段。</summary>
    private static JObject InferSchema(JToken value) => new()
    {
        ["type"] = value.Type switch
        {
            JTokenType.Boolean => "boolean", JTokenType.Integer => "integer", JTokenType.Float => "number",
            JTokenType.Object => "object", JTokenType.Array => "array", JTokenType.Null => new JArray("string", "null"), _ => "string"
        }
    };

    // 策略目录统一由 CombatStrategyCatalog / CombatStrategyPicker 按需加载。
}
