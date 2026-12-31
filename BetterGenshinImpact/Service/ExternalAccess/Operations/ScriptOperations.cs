using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>脚本种类。</summary>
public enum ScriptType
{
    /// <summary>地图追踪路线。</summary>
    Pathing,

    /// <summary>JS 脚本。</summary>
    Javascript,

    /// <summary>键鼠录制脚本。</summary>
    Keymouse
}

/// <summary>浏览脚本的参数。</summary>
/// <param name="Type">脚本种类。</param>
/// <param name="Path">目录。</param>
/// <param name="Q">搜索文字。</param>
/// <param name="Limit">最多返回的条数。</param>
public sealed record ListScriptsRequest([property: Description("脚本种类")] ScriptType Type,
    [property: Description("要浏览的目录，取自上一次结果的 path；不填则从最上层开始")] string? Path = null,
    [property: Description("搜索文字；填写后在该目录及其下级中搜索")] string? Q = null,
    [property: Description("最多返回多少条，默认 200")] int Limit = 200);

/// <summary>一个脚本或目录。</summary>
/// <param name="Path">路径，用于继续浏览或运行。</param>
/// <param name="Name">名称。</param>
/// <param name="IsDirectory">是否可以继续浏览。</param>
/// <param name="Description">说明。</param>
/// <param name="Version">版本，只有 JS 脚本有值。</param>
/// <param name="Authors">作者，只有 JS 脚本有值。</param>
/// <param name="Tags">标签。</param>
public sealed record ScriptDto(string Path, string Name, bool IsDirectory, string Description, string Version,
    IReadOnlyList<string> Authors, IReadOnlyList<string> Tags);

/// <summary>指定一个脚本。</summary>
/// <param name="Type">脚本种类。</param>
/// <param name="Path">脚本路径。</param>
public sealed record ScriptRequest([property: Description("脚本种类")] ScriptType Type,
    [property: Description("脚本或目录的路径，取自 scripts.list")] string Path);

/// <summary>JS 脚本的一个设置项。</summary>
/// <param name="Name">设置名，运行时作为 parameters.settings 的键；分隔线没有名称。</param>
/// <param name="Type">控件种类：input-text、select、checkbox、multi-checkbox、cascade-select 或 separator。</param>
/// <param name="Label">展示的文字。</param>
/// <param name="Options">可选内容。</param>
/// <param name="CascadeOptions">两级可选内容，键为第一级。</param>
/// <param name="Default">默认值。</param>
public sealed record ScriptSettingDto(string Name, string Type, string Label, IReadOnlyList<string>? Options,
    IReadOnlyDictionary<string, List<string>>? CascadeOptions, JsonNode? Default);

/// <summary>一个脚本的说明和设置项。</summary>
/// <param name="Script">脚本。</param>
/// <param name="Readme">README 的 Markdown 原文；没有时为 null。</param>
/// <param name="Settings">可以填写的设置项，只有 JS 脚本才有。</param>
/// <param name="SettingsError">设置项无法读取的原因。</param>
/// <param name="HasSettingsPage">是否另有网页形式的设置页；这种设置页只能在软件中打开。</param>
public sealed record ScriptDetailDto(ScriptDto Script, string? Readme, IReadOnlyList<ScriptSettingDto> Settings, string? SettingsError,
    bool HasSettingsPage);

/// <summary>直接运行脚本的参数。</summary>
/// <param name="Type">脚本种类。</param>
/// <param name="Path">脚本路径。</param>
/// <param name="Parameters">脚本参数。</param>
public sealed record RunScriptRequest([property: Description("脚本种类")] ScriptType Type,
    [property: Description("脚本或路线目录的路径，取自 scripts.list")] string Path,
    [property: Description("覆盖默认值的任务参数，通常不需要填写；JS 脚本的设置项写在 settings 中，见 scripts.get")] JsonObject? Parameters = null);

/// <summary>浏览和直接运行路线、JS 脚本与键鼠脚本。</summary>
public sealed class ScriptOperations(
    AccountRunScheduler scheduler,
    ScriptFinder scripts,
    PuloniaTaskCreationService taskCreation) : IExternalOperations
{
    /// <summary>浏览脚本。</summary>
    [ExternalOperation("scripts.list", ExternalAccessLevel.Read, "浏览或搜索路线、JS 脚本和键鼠脚本", Exposure = ExternalExposure.Public)]
    public async Task<IReadOnlyList<ScriptDto>> ListAsync(ListScriptsRequest request, CancellationToken ct)
    {
        var parent = ScriptFinder.Normalize(request.Path);
        var prefix = parent.Length == 0 ? string.Empty : parent + "/";
        return (await scripts.ListAsync(request.Type, ct).ConfigureAwait(false))
            .Where(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && item.Path.Length > prefix.Length)
            .Where(item => string.IsNullOrWhiteSpace(request.Q)
                ? item.Path.IndexOf('/', prefix.Length) < 0
                : item.Resource.SearchText.Contains(request.Q.Trim(), StringComparison.OrdinalIgnoreCase))
            .Take(request.Limit)
            .Select(item => ToDto(item.Resource)).ToArray();
    }

    /// <summary>取得脚本的说明和设置项。</summary>
    [ExternalOperation("scripts.get", ExternalAccessLevel.Read, "取得一个脚本的说明；JS 脚本还包括 README 和可以填写的设置项", Exposure = ExternalExposure.Public)]
    public async Task<ScriptDetailDto> GetAsync(ScriptRequest request, CancellationToken ct)
    {
        var resource = await scripts.FindAsync(request.Type, request.Path, ct).ConfigureAwait(false);
        using var preview = await PuloniaTaskResourcePreviewLoader.LoadAsync(resource, scripts.GetDefinition(request.Type).TaskType, ct)
            .ConfigureAwait(false);
        return new ScriptDetailDto(ToDto(resource),
            preview.MarkdownFilePath is { } readme ? await File.ReadAllTextAsync(readme, ct).ConfigureAwait(false) : null,
            preview.JavaScriptSettingItems.Select(item => new ScriptSettingDto(item.Name, item.Type, item.Label, item.Options, item.CascadeOptions,
                JsonSerializer.SerializeToNode(item.Default))).ToArray(),
            preview.JavaScriptSettingsError, preview.HasSettingsHtml);
    }

    /// <summary>直接运行一个脚本。</summary>
    [ExternalOperation("scripts.run", ExternalAccessLevel.Control, "为账号直接运行一个脚本或一个路线目录，返回运行 ID；游戏没有打开时自动打开，已有任务时排队，之后用 runs.get 查看进度",
        Exposure = ExternalExposure.Public, StartsBackgroundWork = true)]
    public async Task<RunStartedDto> RunAsync(RunScriptRequest request, ExternalAccount account, CancellationToken ct)
    {
        var resource = await scripts.FindAsync(request.Type, request.Path, ct).ConfigureAwait(false);
        var task = await taskCreation.BuildAsync(new PuloniaTaskCreationRequest
        {
            Name = resource.DisplayName,
            Definition = scripts.GetDefinition(request.Type),
            Resource = resource,
            Overrides = ExternalAccessJson.ToJObject(request.Parameters)
        }).ConfigureAwait(false);

        // 与快速运行相同：建立只含这个脚本的临时计划，不写入计划目录
        var plan = new PuloniaTaskPlan
        {
            Id = PuloniaId.QuickRunPlanId,
            Name = resource.DisplayName,
            RootTask = new PuloniaTask { Name = resource.DisplayName, Children = [task] }
        };
        var runs = await scheduler.SubmitAsync(new AccountRunRequest(PuloniaTaskRequest.CreateQuickRun(), [account.Id]) { Plan = plan }, ct: ct).ConfigureAwait(false);
        return new RunStartedDto(runs[0]);
    }

    /// <summary>转换为对外数据。</summary>
    private static ScriptDto ToDto(PuloniaTaskResourceDescriptor resource) => new(ScriptFinder.Normalize(resource.RelativePath),
        resource.DisplayName, resource.IsDirectory, resource.Description, resource.Version, resource.Authors, resource.Tags);
}
