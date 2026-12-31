using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个任务类型。</summary>
/// <param name="TaskType">任务类型。</param>
public sealed record TaskTypeRequest([property: Description("任务类型，取自 taskTypes.list")] string TaskType);

/// <summary>可以放进计划的一种任务。</summary>
/// <param name="TaskType">任务类型。</param>
/// <param name="Name">名称。</param>
/// <param name="Description">说明。</param>
/// <param name="Group">分组；脚本类任务没有分组。</param>
/// <param name="RequiresPath">是否需要选择脚本；需要时路径取自 scripts.list。</param>
public sealed record TaskTypeDto(string TaskType, string Name, string Description, string Group, bool RequiresPath);

/// <summary>共享设置的一个可选项。</summary>
/// <param name="Value">保存的值。</param>
/// <param name="Label">展示的文字。</param>
public sealed record TaskSettingChoiceDto(JsonNode? Value, string Label);

/// <summary>共享设置的显示条件：指定设置的值在列表中时显示。</summary>
/// <param name="Key">设置项 ID。</param>
/// <param name="Values">值列表。</param>
/// <param name="Negate">为 true 时相反，值不在列表中才显示。</param>
public sealed record TaskSettingConditionDto(string Key, IReadOnlyList<JsonNode?> Values, bool Negate);

/// <summary>任务可以使用的一项共享设置。没有填写时依次沿用上级分组和计划中的值。</summary>
/// <param name="Key">设置项 ID，作为任务 settings 的键。</param>
/// <param name="Category">分类名称。</param>
/// <param name="Name">名称。</param>
/// <param name="Description">说明。</param>
/// <param name="Schema">值的 JSON Schema。</param>
/// <param name="Default">默认值。</param>
/// <param name="Choices">可选内容；为空表示自由填写。</param>
/// <param name="Unit">单位。</param>
/// <param name="Advanced">是否属于通常不需要修改的设置。</param>
/// <param name="VisibleWhen">全部条件成立时才需要显示。</param>
public sealed record TaskSettingDto(string Key, string Category, string Name, string Description, JsonNode? Schema, JsonNode? Default,
    IReadOnlyList<TaskSettingChoiceDto> Choices, string? Unit, bool Advanced, IReadOnlyList<TaskSettingConditionDto> VisibleWhen)
{
    /// <summary>由设置项定义转换。</summary>
    public static TaskSettingDto From(PuloniaSettingDefinition setting) => new(setting.Key,
        PuloniaSettingCatalog.GetCategory(setting.Category).DisplayName, setting.DisplayName, setting.Description,
        ExternalAccessJson.ToNode(setting.ValueSchema), ExternalAccessJson.ToNode(setting.DefaultValue),
        setting.Choices.Select(choice => new TaskSettingChoiceDto(ExternalAccessJson.ToNode(choice.Value), choice.Label)).ToArray(),
        setting.Unit, setting.IsAdvanced,
        setting.VisibleWhen.Select(condition => new TaskSettingConditionDto(condition.Key,
            condition.Values.Select(ExternalAccessJson.ToNode).ToArray(), condition.Negate)).ToArray());
}

/// <summary>一种任务的参数和设置说明。</summary>
/// <param name="Type">任务类型。</param>
/// <param name="ParameterSchema">任务参数的 JSON Schema，带中文名、说明和可选内容。</param>
/// <param name="DefaultParameters">任务参数的默认值。</param>
/// <param name="Settings">可以使用的共享设置。</param>
public sealed record TaskTypeDetailDto(TaskTypeDto Type, JsonNode? ParameterSchema, JsonNode? DefaultParameters, IReadOnlyList<TaskSettingDto> Settings);

/// <summary>建立计划任务的参数。</summary>
/// <param name="TaskType">任务类型。</param>
/// <param name="Name">任务名称。</param>
/// <param name="Path">脚本路径。</param>
/// <param name="Parameters">任务参数。</param>
/// <param name="Settings">共享设置。</param>
/// <param name="DirectoryMode">选择目录时的添加方式。</param>
public sealed record CreatePlanTaskRequest(
    [property: Description("任务类型，取自 taskTypes.list；group 表示空的分组")] string TaskType,
    [property: Description("任务名称；不填则使用脚本或任务类型的名称")] string? Name = null,
    [property: Description("脚本或目录的路径，取自 scripts.list；不需要脚本的任务不填")] string? Path = null,
    [property: Description("与默认值不同的任务参数，见 taskTypes.get")] JsonObject? Parameters = null,
    [property: Description("要单独设置的共享设置，键为设置项 ID，见 taskTypes.get")] JsonObject? Settings = null,
    [property: Description("选择目录时的添加方式：reference 每次运行前重新读取目录，structured 按子目录展开成分组，flat 全部展开到同一个分组")]
    PuloniaTaskDirectoryImportMode DirectoryMode = PuloniaTaskDirectoryImportMode.Reference);

/// <summary>任务类型的查询，以及按任务类型建立可以放进计划的任务。Shell 任务可以执行任意命令，不提供。</summary>
public sealed class TaskTypeOperations(
    IPuloniaTaskService tasks,
    ScriptFinder scripts,
    PuloniaTaskCreationService taskCreation,
    TaskParameterDescriber describer) : IExternalOperations
{
    /// <summary>不能经接口使用的任务类型。</summary>
    private const string ShellTaskType = "shell";

    /// <summary>分组的任务类型。</summary>
    private const string GroupTaskType = "group";

    /// <summary>列出任务类型。</summary>
    [ExternalOperation("taskTypes.list", ExternalAccessLevel.Read, "列出可以放进计划的任务类型，包括各独立任务、路线、JS 脚本和键鼠脚本", Exposure = ExternalExposure.FirstParty)]
    public IReadOnlyList<TaskTypeDto> List() => tasks.Definitions.Where(definition => definition.TaskType != ShellTaskType)
        .OrderBy(definition => definition.IsSoloTask).ThenBy(definition => definition.Order).Select(ToDto).ToArray();

    /// <summary>取得一种任务的参数和设置说明。</summary>
    [ExternalOperation("taskTypes.get", ExternalAccessLevel.Read, "取得一种任务的参数和共享设置说明，包括中文名、默认值和可选内容", Exposure = ExternalExposure.FirstParty)]
    public async Task<TaskTypeDetailDto> GetAsync(TaskTypeRequest request, CancellationToken ct)
    {
        var definition = Find(request.TaskType);
        // 由共享设置决定的参数在 settings 中说明，与软件的任务编辑器一致
        var sharedParameters = definition.SettingBindings.Values.Select(path => path.Split('.')[0]).ToHashSet(StringComparer.Ordinal);
        var schema = (JObject)definition.ParameterSchema.DeepClone();
        var defaults = (JObject)definition.DefaultParameters.DeepClone();
        foreach (var name in sharedParameters)
        {
            (schema["properties"] as JObject)?.Remove(name);
            defaults.Remove(name);
        }

        return new TaskTypeDetailDto(ToDto(definition),
            await describer.DescribeAsync(schema, definition.TaskType, definition.AdvancedParameters, ct).ConfigureAwait(false),
            ExternalAccessJson.ToNode(defaults),
            PuloniaSettingCatalog.Definitions.Where(setting => definition.SettingBindings.ContainsKey(setting.Key)).Select(TaskSettingDto.From).ToArray());
    }

    /// <summary>建立一个任务，不保存。</summary>
    [ExternalOperation("plans.createTask", ExternalAccessLevel.Control, "按任务类型或脚本生成一个计划任务并返回，不会保存；放进计划内容的 children 后用 plans.create 或 plans.update 保存",
        Exposure = ExternalExposure.FirstParty)]
    public async Task<JsonNode?> CreateTaskAsync(CreatePlanTaskRequest request, CancellationToken ct)
    {
        var task = request.TaskType == GroupTaskType
            ? new PuloniaTask { Name = request.Name ?? "新分组", TaskType = GroupTaskType }
            : await BuildAsync(request, ct).ConfigureAwait(false);
        task.Settings.Merge(ExternalAccessJson.ToJObject(request.Settings));
        PuloniaTaskValidator.ValidateSettings(task.Settings, "settings");
        return JsonNode.Parse(PuloniaTaskJson.Write(task));
    }

    /// <summary>按任务类型和脚本生成任务。</summary>
    private async Task<PuloniaTask> BuildAsync(CreatePlanTaskRequest request, CancellationToken ct)
    {
        var definition = Find(request.TaskType);
        PuloniaTaskResourceDescriptor? resource = null;
        if (TryGetScriptType(definition, out var scriptType))
        {
            resource = await scripts.FindAsync(scriptType, request.Path ?? throw new ArgumentException("需要用 path 指定脚本。"), ct).ConfigureAwait(false);
        }

        return await taskCreation.BuildAsync(new PuloniaTaskCreationRequest
        {
            Name = request.Name ?? resource?.DisplayName ?? definition.DisplayName,
            Definition = definition,
            Resource = resource,
            Overrides = ExternalAccessJson.ToJObject(request.Parameters),
            DirectoryImportMode = request.DirectoryMode
        }).ConfigureAwait(false);
    }

    /// <summary>查找任务类型。</summary>
    private PuloniaTaskDefinition Find(string taskType)
    {
        if (taskType == ShellTaskType)
        {
            throw new ExternalAccessException(ExternalErrorCodes.Forbidden, "不能通过接口使用 Shell 任务，请在软件中操作。");
        }

        return tasks.Definitions.FirstOrDefault(definition => definition.TaskType == taskType)
               ?? throw new KeyNotFoundException($"没有任务类型 {taskType}。");
    }

    /// <summary>转换为对外数据。</summary>
    private static TaskTypeDto ToDto(PuloniaTaskDefinition definition) => new(definition.TaskType, definition.DisplayName, definition.Description,
        definition.Group, TryGetScriptType(definition, out _));

    /// <summary>任务类型对应的脚本种类；不需要脚本的任务返回 false。</summary>
    private static bool TryGetScriptType(PuloniaTaskDefinition definition, out ScriptType scriptType)
        => Enum.TryParse(definition.TaskType, ignoreCase: true, out scriptType) && Enum.IsDefined(scriptType);
}
