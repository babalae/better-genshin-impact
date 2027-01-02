using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 按操作的实际参数生成确认卡片的内容：设置显示界面上的名称和前后的值，计划等显示改动的部分，ID 换成名称。
/// </summary>
/// <param name="getOperations">取得执行对外操作的入口。</param>
public sealed class AgentApprovalDescriber(Func<ExternalOperationDispatcher> getOperations)
{
    /// <summary>修改设置的操作。</summary>
    public const string UpdateSettingsId = "settings.update";

    /// <summary>改变账号在哪里玩的操作。</summary>
    public const string SetPlaceId = "accounts.setPlace";

    /// <summary>账号一行的名称。</summary>
    public const string AccountRowName = "账号";

    /// <summary>操作键鼠的操作，逐个列出动作。</summary>
    public const string PerformInputId = "input.perform";

    /// <summary>卡片最多显示的行数。</summary>
    private const int MaxRows = 12;

    /// <summary>说明中的这些符号之后是补充内容，不放进名称。</summary>
    private static readonly char[] ClauseSeparators = ['，', '；', '。', '：'];

    /// <summary>用户不关心的参数。</summary>
    private static readonly HashSet<string> HiddenArguments = ["revision", "maxWidth", "maxCount"];

    /// <summary>操作说明的开头不适合直接作为名称的操作。</summary>
    private static readonly Dictionary<string, string> Titles = new()
    {
        [UpdateSettingsId] = "修改设置",
        [SetPlaceId] = "改变在哪里玩",
        ["quickRun.start"] = "运行",
        ["runs.start"] = "运行任务计划",
        ["scripts.run"] = "运行脚本",
        ["soloRuns.start"] = "启动独立任务",
        ["plans.update"] = "修改任务计划",
        ["plans.updateTrigger"] = "开关计划的触发器",
        ["combatTeams.update"] = "修改战斗队伍",
        ["triggers.update"] = "开关实时触发功能",
        ["system.shutdown"] = "退出 BetterGI",
        ["runtime.screenshot"] = "截取游戏画面并发给模型",
        ["runtime.activateWindow"] = "显示游戏画面",
        ["screen.getState"] = "查看当前界面",
        ["screen.readText"] = "识别画面文字",
        ["screen.findImage"] = "在画面中找图",
        ["screen.findColor"] = "在画面中找颜色",
        ["screen.getColor"] = "取得画面颜色",
        [PerformInputId] = "操作键鼠",
        ["code.search"] = "搜索源码",
        ["code.read"] = "阅读源码",
        ["code.list"] = "查看源码目录",
        ["logs.read"] = "查看日志",
        ["runs.wait"] = "等待任务结束",
        ["app.open"] = "打开页面"
    };

    /// <summary>把 ID 换成名称时使用的查询，键为“操作 ID 的开头/参数名”。</summary>
    private static readonly Dictionary<string, string> NameSources = new()
    {
        ["plans/planId"] = "plans.list",
        ["runs/planId"] = "plans.list",
        ["soloRuns/taskId"] = "soloTasks.list",
        ["triggers/id"] = "triggers.list",
        ["plugins/id"] = "plugins.list",
        ["storage/id"] = "storage.list",
        ["repositories/id"] = "repositories.list",
        ["notifications/id"] = "notifications.listChannels"
    };

    /// <summary>操作的简短名称，用于卡片标题和步骤。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="description">操作说明。</param>
    public static string GetTitle(string operationId, string description)
        => Titles.GetValueOrDefault(operationId) ?? description.Split(ClauseSeparators)[0];

    /// <summary>生成卡片的内容；查不到资料时退回到直接显示参数。</summary>
    /// <param name="tool">要执行的工具。</param>
    /// <param name="arguments">参数。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<IReadOnlyList<AgentApprovalRow>> DescribeAsync(AgentTool tool, JsonObject arguments, CancellationToken ct)
    {
        IReadOnlyList<AgentApprovalRow> rows;
        try
        {
            rows = tool.OperationId switch
            {
                UpdateSettingsId => await DescribeSettingsAsync(arguments, ct).ConfigureAwait(false),
                "plans.create" => JsonChangeFinder.Find(null, SelectPlanContent(arguments["document"])),
                "plans.update" => await DescribePlanAsync(arguments, ct).ConfigureAwait(false),
                PerformInputId => DescribeInput(arguments),
                "combatTeams.update" => JsonChangeFinder.Find(await QueryAsync("combatTeams.get", SelectAccount(arguments), ct).ConfigureAwait(false), arguments["document"]),
                _ => await DescribeArgumentsAsync(tool, arguments, ct).ConfigureAwait(false)
            };
            if (tool.TakesAccount && await DescribeAccountAsync(arguments, ct).ConfigureAwait(false) is { } account)
            {
                rows = [account, .. rows];
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 参数可能不正确，仍要让用户看到将要执行的内容
            rows = arguments.Select(item => new AgentApprovalRow(item.Key, null, null, JsonChangeFinder.Format(item.Value))).ToArray();
        }

        return rows.Count <= MaxRows ? rows
            : [.. rows.Take(MaxRows - 1), new AgentApprovalRow($"另有 {rows.Count - MaxRows + 1} 处", null, null, "没有列出")];
    }

    /// <summary>操作针对的账号；只有一个账号，或另外列出了多个账号时不显示。</summary>
    private async Task<AgentApprovalRow?> DescribeAccountAsync(JsonObject arguments, CancellationToken ct)
    {
        if (arguments["accounts"] is JsonArray { Count: > 0 }
            || await QueryAsync("accounts.list", new JsonObject(), ct).ConfigureAwait(false) is not JsonArray { Count: > 1 } accounts)
        {
            return null;
        }

        var text = arguments[ExternalOperationDispatcher.AccountArgument]?.ToString() ?? string.Empty;
        return new AgentApprovalRow(AccountRowName, null, null, FindName(accounts, text) ?? text);
    }

    /// <summary>只取出参数中的账号，用来查询同一个账号的内容。</summary>
    private static JsonObject SelectAccount(JsonObject arguments)
        => new() { [ExternalOperationDispatcher.AccountArgument] = arguments[ExternalOperationDispatcher.AccountArgument]?.DeepClone() };

    /// <summary>步骤中显示的参数，每项一行。</summary>
    /// <param name="operationId">操作 ID；不认识的工具为 null。</param>
    /// <param name="arguments">参数。</param>
    public static string FormatArguments(string? operationId, JsonObject arguments)
    {
        if (operationId == PerformInputId)
        {
            try
            {
                return string.Join('\n', DescribeInput(arguments).Select(row => $"{row.Name} {row.NewValue}"));
            }
            catch (JsonException)
            {
                // 参数不正确，按原样显示
            }
        }

        return string.Join('\n', arguments.Select(item => $"{item.Key}: {JsonChangeFinder.Format(item.Value)}"));
    }

    /// <summary>键鼠动作：每个动作一行。</summary>
    private static IReadOnlyList<AgentApprovalRow> DescribeInput(JsonObject arguments)
    {
        var request = arguments.Deserialize<PerformInputRequest>(ExternalAccessJson.ReadOptions)!;
        var rows = request.Steps.Select(step => step.Describe()).Select(step => new AgentApprovalRow(step.Name, null, null, step.Detail));
        return request.Background ? [new AgentApprovalRow("后台操作", null, null, "不切换窗口"), .. rows] : [.. rows];
    }

    /// <summary>设置：界面上的名称、所在卡片、前后的值。</summary>
    private async Task<IReadOnlyList<AgentApprovalRow>> DescribeSettingsAsync(JsonObject arguments, CancellationToken ct)
    {
        var section = (string)arguments["section"]!;
        var request = new JsonObject { ["section"] = section };
        var sections = await QueryAsync("settings.list", new JsonObject(), ct).ConfigureAwait(false);
        var sectionName = FindName(sections, section) ?? section;
        var schema = await QueryAsync("settings.describe", request, ct).ConfigureAwait(false);
        var target = SelectAccount(arguments);
        target["section"] = section;
        var current = await QueryAsync("settings.get", target, ct).ConfigureAwait(false);
        return DescribeValues(arguments["values"]!.AsObject(), schema, current, sectionName, SettingsOperations.FindConfigName(section)).ToArray();
    }

    /// <summary>逐项描述设置；下级设置展开成多行。</summary>
    private static IEnumerable<AgentApprovalRow> DescribeValues(JsonObject values, JsonNode? schema, JsonNode? current, string location, string? path)
    {
        foreach (var (name, value) in values)
        {
            var property = schema?["properties"]?[name];
            var title = (string?)property?["title"] ?? name;
            if (value is JsonObject nested && property?["properties"] is not null)
            {
                foreach (var row in DescribeValues(nested, property, current?[name], $"{location} › {title}", $"{path}.{name}"))
                {
                    yield return row;
                }

                continue;
            }

            var group = (string?)property?["x-group"];
            yield return new AgentApprovalRow(title, group is null || location.EndsWith(group, StringComparison.Ordinal) ? location : $"{location} › {group}",
                FormatSetting(current?[name], property), FormatSetting(value, property), $"{path}.{name}");
        }
    }

    /// <summary>设置值的显示文字，有可选内容时使用界面上的文字。</summary>
    private static string FormatSetting(JsonNode? value, JsonNode? property)
        => FindLabel(value, property?["enum"], property?["x-enum-labels"])
           ?? FindLabel(value, property?["x-choices"], property?["x-choice-labels"])
           ?? JsonChangeFinder.Format(value);

    /// <summary>在可选内容中查找对应的文字。</summary>
    private static string? FindLabel(JsonNode? value, JsonNode? choices, JsonNode? labels)
    {
        if (choices is not JsonArray items || labels is not JsonArray texts)
        {
            return null;
        }

        var index = items.Index().FirstOrDefault(item => JsonNode.DeepEquals(item.Item, value), (-1, null)).Index;
        return index >= 0 && index < texts.Count ? (string?)texts[index] : null;
    }

    /// <summary>计划：与已保存的内容比较；第一行是计划名称。</summary>
    private async Task<IReadOnlyList<AgentApprovalRow>> DescribePlanAsync(JsonObject arguments, CancellationToken ct)
    {
        var plan = await QueryAsync("plans.get", new JsonObject { ["planId"] = arguments["planId"]?.DeepClone() }, ct).ConfigureAwait(false);
        return [new AgentApprovalRow("任务计划", null, null, (string?)plan?["name"] ?? string.Empty),
            .. JsonChangeFinder.Find(SelectPlanContent(plan?["document"]), SelectPlanContent(arguments["document"]))];
    }

    /// <summary>取出计划中用户关心的部分：任务直接放在最上层，不显示没有意义的根分组。</summary>
    private static JsonObject SelectPlanContent(JsonNode? document)
    {
        var result = document?.DeepClone().AsObject() ?? throw new ArgumentException("没有计划内容。");
        result.Remove("id");
        if (result["root_task"] is JsonObject root)
        {
            result.Remove("root_task");
            result["children"] = root["children"]?.DeepClone();
        }

        return result;
    }

    /// <summary>其他操作：参数的中文名和内容。</summary>
    private async Task<IReadOnlyList<AgentApprovalRow>> DescribeArgumentsAsync(AgentTool tool, JsonObject arguments, CancellationToken ct)
    {
        var rows = new List<AgentApprovalRow>();
        foreach (var (name, value) in arguments.Where(item => !HiddenArguments.Contains(item.Key)
                                                              && !(tool.TakesAccount && item.Key == ExternalOperationDispatcher.AccountArgument)))
        {
            // 没有打开的开关和没有填写的内容不显示
            if (value is null || value is JsonValue flag && flag.TryGetValue<bool>(out var isOn) && !isOn && name != "enabled")
            {
                continue;
            }

            rows.Add(new AgentApprovalRow(GetArgumentName(tool.RequestType, name), null, null,
                await FindArgumentTextAsync(tool.OperationId, name, value, ct).ConfigureAwait(false) ?? JsonChangeFinder.Format(value)));
        }

        return rows;
    }

    /// <summary>参数的中文名，取自说明的开头；换成名称显示的参数去掉末尾的 ID。</summary>
    private static string GetArgumentName(Type? requestType, string name)
    {
        var description = requestType?.GetProperties().FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?.GetCustomAttribute<DescriptionAttribute>()?.Description;
        var title = description?.Split(ClauseSeparators)[0] ?? name;
        return title.EndsWith(" ID", StringComparison.Ordinal) ? title[..^" ID".Length] : title;
    }

    /// <summary>把 ID 换成名称；不是 ID 或查不到时为 null。</summary>
    private async Task<string?> FindArgumentTextAsync(string operationId, string name, JsonNode value, CancellationToken ct)
    {
        // 快速运行的标识由种类和名称组成
        if (operationId == "quickRun.start" && name == "key")
        {
            return value.ToString().Split(':', 2)[^1];
        }

        if (operationId == SetPlaceId && name == "place")
        {
            return value.ToString().ToLowerInvariant() switch { "desktop" => "桌面分身", "cloud" => "网页版云原神", "local" => "本机", _ => null };
        }

        if (operationId == "runs.start" && name == "mode")
        {
            return value.ToString() == "sequential" ? "依次运行" : "同时运行";
        }

        if (!NameSources.TryGetValue($"{operationId.Split('.')[0]}/{name}", out var source))
        {
            return null;
        }

        var items = await QueryAsync(source, new JsonObject(), ct).ConfigureAwait(false);
        return FindName(source == "plans.list" ? items?["plans"] : items, value.ToString());
    }

    /// <summary>在列表中按 ID 查找名称。</summary>
    private static string? FindName(JsonNode? items, string id)
        => (string?)(items as JsonArray)?.FirstOrDefault(item => (item?["id"] ?? item?["taskId"])?.ToString() == id)?["name"];

    /// <summary>执行一个查询操作，返回 JSON。</summary>
    private async Task<JsonNode?> QueryAsync(string operationId, JsonObject arguments, CancellationToken ct)
    {
        var result = await Task.Run(() => getOperations().InvokeAsync(operationId, (JsonObject)arguments.DeepClone(), ct), ct).ConfigureAwait(false);
        return result is null ? null : JsonSerializer.SerializeToNode(result, result.GetType(), ExternalAccessJson.WriteOptions);
    }
}
