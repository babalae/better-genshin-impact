using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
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

/// <summary>直接运行脚本的参数。</summary>
/// <param name="Type">脚本种类。</param>
/// <param name="Path">脚本路径。</param>
/// <param name="Parameters">脚本参数。</param>
public sealed record RunScriptRequest([property: Description("脚本种类")] ScriptType Type,
    [property: Description("脚本或路线目录的路径，取自 scripts.list")] string Path,
    [property: Description("覆盖默认值的任务参数，通常不需要填写")] JsonObject? Parameters = null);

/// <summary>浏览和直接运行路线、JS 脚本与键鼠脚本。</summary>
public sealed class ScriptOperations(
    IPuloniaTaskService tasks,
    PuloniaTaskResourceCatalog catalog,
    PuloniaTaskCreationService taskCreation) : IExternalOperations
{
    /// <summary>浏览脚本。</summary>
    [ExternalOperation("scripts.list", ExternalAccessLevel.Read, "浏览或搜索路线、JS 脚本和键鼠脚本")]
    public async Task<IReadOnlyList<ScriptDto>> ListAsync(ListScriptsRequest request, CancellationToken ct)
    {
        var parent = Normalize(request.Path);
        var prefix = parent.Length == 0 ? string.Empty : parent + "/";
        var index = await catalog.GetIndexAsync(GetDefinition(request.Type), ct: ct).ConfigureAwait(false);
        return index.Resources
            .Select(resource => (Resource: resource, Path: Normalize(resource.RelativePath)))
            .Where(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && item.Path.Length > prefix.Length)
            .Where(item => string.IsNullOrWhiteSpace(request.Q)
                ? item.Path.IndexOf('/', prefix.Length) < 0
                : item.Resource.SearchText.Contains(request.Q.Trim(), StringComparison.OrdinalIgnoreCase))
            .Take(request.Limit)
            .Select(item => new ScriptDto(item.Path, item.Resource.DisplayName, item.Resource.IsDirectory, item.Resource.Description,
                item.Resource.Version, item.Resource.Authors, item.Resource.Tags)).ToArray();
    }

    /// <summary>直接运行一个脚本。</summary>
    [ExternalOperation("scripts.run", ExternalAccessLevel.Control, "直接运行一个脚本或一个路线目录，返回运行 ID；之后用 runs.get 查看进度",
        StartsBackgroundWork = true)]
    public async Task<RunStartedDto> RunAsync(RunScriptRequest request, CancellationToken ct)
    {
        var definition = GetDefinition(request.Type);
        var path = Normalize(request.Path);
        var index = await catalog.GetIndexAsync(definition, ct: ct).ConfigureAwait(false);
        var resource = index.Resources.FirstOrDefault(item => string.Equals(Normalize(item.RelativePath), path, StringComparison.OrdinalIgnoreCase))
                       ?? throw new KeyNotFoundException($"没有脚本 {request.Path}。");
        var task = await taskCreation.BuildAsync(new PuloniaTaskCreationRequest
        {
            Name = resource.DisplayName,
            Definition = definition,
            Resource = resource,
            Overrides = ExternalAccessJson.ToJObject(request.Parameters)
        }).ConfigureAwait(false);

        // 与快速运行相同：建立只含这个脚本的临时计划，不写入计划目录
        return new RunStartedDto(await tasks.EnqueueTransientAsync(new PuloniaTaskPlan
        {
            Name = resource.DisplayName,
            RootTask = new PuloniaTask { Name = resource.DisplayName, Children = [task] }
        }, ct).ConfigureAwait(false));
    }

    /// <summary>脚本种类对应的任务定义。</summary>
    private PuloniaTaskDefinition GetDefinition(ScriptType type)
        => tasks.Definitions.First(definition => definition.TaskType == type.ToString().ToLowerInvariant());

    /// <summary>统一路径分隔符；本地目录的根为“.”，与空路径相同。</summary>
    private static string Normalize(string? path)
    {
        var normalized = (path ?? string.Empty).Replace('\\', '/').Trim('/');
        return normalized == "." ? string.Empty : normalized;
    }
}
