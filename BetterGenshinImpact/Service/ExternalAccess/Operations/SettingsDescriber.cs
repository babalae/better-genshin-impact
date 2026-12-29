using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.SettingSearch;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>
/// 为配置类生成 JSON Schema。类型和默认值来自配置类，名称和说明来自软件设置页，因此新增设置时不需要另外登记。
/// <c>title</c> 为中文名，<c>x-group</c> 为所在的卡片，<c>x-choices</c> 为可选内容，<c>x-choice-labels</c> 为逐项对应的展示文字，<c>x-enum-labels</c> 与 <c>enum</c> 逐项对应。
/// 没有出现在设置页上的设置（多为识别区域、坐标偏移等开发用的）没有 <c>title</c>。
/// </summary>
/// <param name="taskType">对应的任务类型，用于取得可选内容。</param>
/// <param name="strategies">可以使用的战斗策略。</param>
internal sealed class SettingsDescriber(string taskType, IReadOnlyList<string> strategies)
{
    /// <summary>设置页上的设置项，键为相对全部配置的属性路径。</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, (SettingXamlItem Item, SettingXamlBinding Binding)>> PageItems = new(SettingSearchIndex.LoadBindings);

    /// <summary>与配置文件一致的 JSON 选项；补上类型信息来源，还没有读写过配置时也能使用。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(ConfigService.JsonOptions)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        // 数字只写成数字，否则每个小数都会附带 NaN 等特殊写法
        NumberHandling = JsonNumberHandling.Strict
    };

    /// <summary>描述一个配置类。</summary>
    /// <param name="type">配置类。</param>
    /// <param name="path">相对全部配置的属性路径。</param>
    public JsonObject Describe(Type type, string path)
    {
        var defaults = Activator.CreateInstance(type)!;
        var properties = new JsonObject();
        foreach (var property in JsonOptions.GetTypeInfo(type).Properties)
        {
            // 只描述可以修改的设置，与 settings.update 一致
            if (property is { Get: { } get, Set: not null, AttributeProvider: MemberInfo member })
            {
                properties[property.Name] = DescribeProperty(property, $"{path}.{member.Name}", member.Name, get(defaults));
            }
        }

        return new JsonObject { ["type"] = "object", ["properties"] = properties };
    }

    /// <summary>是否为含有下级设置的配置类，而不是一个值。</summary>
    public static bool IsSection(Type type) => JsonOptions.GetTypeInfo(type).Kind == JsonTypeInfoKind.Object
                                               && type.GetConstructor(Type.EmptyTypes) is not null;

    /// <summary>描述一项设置。</summary>
    private JsonObject DescribeProperty(JsonPropertyInfo property, string path, string name, object? defaultValue)
    {
        // 1. 类型；下级配置逐项展开
        var type = property.PropertyType;
        var valueType = Nullable.GetUnderlyingType(type) ?? type;
        var isSection = IsSection(valueType);
        var schema = isSection ? Describe(valueType, path) : valueType.IsEnum ? DescribeEnum(valueType) : DescribeValue(property);
        if (!isSection)
        {
            schema["default"] = JsonSerializer.SerializeToNode(defaultValue, type, JsonOptions);
        }

        // 2. 名称和说明
        var key = JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
        AddTexts(schema, key, path);

        // 3. 可选内容
        if (valueType == typeof(string))
        {
            var choices = SettingChoices.Find(name)
                          ?? TaskParameterDescriber.GetChoices(key, taskType, strategies)?.Select(choice => new SettingChoice(choice, choice)).ToArray();
            if (choices is not null)
            {
                schema["x-choices"] = new JsonArray(choices.Select(choice => (JsonNode?)choice.Value).ToArray());
                schema["x-choice-labels"] = new JsonArray(choices.Select(choice => (JsonNode?)choice.Label).ToArray());
            }
        }

        return schema;
    }

    /// <summary>写入名称、说明和所在的卡片：以设置页为准，没有时使用任务参数的登记。</summary>
    private static void AddTexts(JsonObject schema, string key, string path)
    {
        var registeredName = PuloniaTaskFieldNames.GetDisplayName(key);
        registeredName = registeredName == key ? null : registeredName;
        var description = PuloniaTaskParameterGuide.GetDescription(key);
        if (!PageItems.Value.TryGetValue(path, out var entry))
        {
            SetText(schema, "title", registeredName);
            SetText(schema, "description", description);
            return;
        }

        // 一行有多个控件时，行的名称不一定是在说这一个
        var (item, binding) = entry;
        var isShared = item.Bindings.Count > 1;
        SetText(schema, "title", isShared ? registeredName ?? binding.Label ?? item.Path[^1] : item.Path[^1]);
        SetText(schema, "description", isShared || item.Description.Length == 0 ? description : item.Description);
        SetText(schema, "x-group", item.Path.Count > 1 ? item.Path[^2] : null);
    }

    /// <summary>描述数字、文字、开关和列表等值。</summary>
    private static JsonObject DescribeValue(JsonPropertyInfo property)
        => JsonOptions.GetJsonSchemaAsNode(property.PropertyType, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = !property.IsGetNullable })
            as JsonObject ?? new JsonObject();

    /// <summary>描述枚举，取值与配置文件的写法一致。</summary>
    private static JsonObject DescribeEnum(Type type)
    {
        var values = Enum.GetValues(type).Cast<object>().ToArray();
        return new JsonObject
        {
            ["enum"] = new JsonArray(values.Select(value => JsonSerializer.SerializeToNode(value, type, JsonOptions)).ToArray()),
            ["x-enum-labels"] = new JsonArray(values.Select(value => (JsonNode?)GetLabel(type, value)).ToArray())
        };
    }

    /// <summary>枚举值的展示文字，没有登记时使用名称。</summary>
    private static string GetLabel(Type type, object value)
        => type.GetField(value.ToString()!)?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? value.ToString()!;

    /// <summary>写入一段文字；没有内容时不写。</summary>
    private static void SetText(JsonObject schema, string name, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            schema[name] = text;
        }
    }
}
