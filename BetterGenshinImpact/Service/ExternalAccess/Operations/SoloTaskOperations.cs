using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.Interface;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个独立任务。</summary>
/// <param name="TaskId">任务标识。</param>
public sealed record SoloTaskRequest([property: Description("任务标识，取自 soloTasks.list")] string TaskId);

/// <summary>独立任务摘要。</summary>
/// <param name="TaskId">任务标识。</param>
/// <param name="Name">名称。</param>
/// <param name="Description">说明。</param>
/// <param name="Group">分组。</param>
public sealed record SoloTaskDto(string TaskId, string Name, string Description, string Group);

/// <summary>独立任务的参数说明。</summary>
/// <param name="TaskId">任务标识。</param>
/// <param name="Name">名称。</param>
/// <param name="Description">说明。</param>
/// <param name="Group">分组。</param>
/// <param name="ParameterSchema">参数的 JSON Schema。</param>
/// <param name="CurrentParameters">按当前设置生成的参数；还缺内容时为 null。</param>
/// <param name="RequiredInput">启动前还需要补充什么；不需要时为 null。</param>
public sealed record SoloTaskDetailDto(string TaskId, string Name, string Description, string Group,
    JsonNode? ParameterSchema, JsonNode? CurrentParameters, string? RequiredInput);

/// <summary>启动独立任务的参数。</summary>
/// <param name="TaskId">任务标识。</param>
/// <param name="Parameters">覆盖当前设置的参数。</param>
/// <param name="RunId">调用方指定的运行 ID。</param>
public sealed record StartSoloRunRequest([property: Description("任务标识，取自 soloTasks.list")] string TaskId,
    [property: Description("任务参数，没有写的使用账号的当前设置；字段见 soloTasks.get")] JsonObject? Parameters = null,
    [property: Description("自己生成的运行 ID（GUID），重复提交时不会重复启动")] Guid? RunId = null);

/// <summary>指定一次独立任务运行。</summary>
/// <param name="RunId">运行 ID。</param>
public sealed record SoloRunRequest([property: Description("运行 ID")] Guid RunId);

/// <summary>独立任务运行的状态。</summary>
public enum SoloRunStatus
{
    /// <summary>正在准备。</summary>
    Starting,

    /// <summary>正在执行。</summary>
    Running,

    /// <summary>正在停止。</summary>
    Stopping,

    /// <summary>执行完毕，任务自己的结果见 <see cref="SoloRunDto.Result"/>。</summary>
    Completed,

    /// <summary>已取消。</summary>
    Cancelled,

    /// <summary>发生错误。</summary>
    Faulted,

    /// <summary>没有开始执行，例如截图器启动失败。</summary>
    Rejected
}

/// <summary>独立任务自己的结果。</summary>
/// <param name="Kind">结果种类。</param>
/// <param name="Message">说明。</param>
/// <param name="ReasonCode">原因代码。</param>
/// <param name="Data">结果数据。</param>
public sealed record SoloTaskResultDto(SoloTaskResultKind Kind, string Message, string? ReasonCode, JsonNode? Data);

/// <summary>一次独立任务运行。</summary>
/// <param name="RunId">运行 ID。</param>
/// <param name="TaskId">任务标识。</param>
/// <param name="TaskName">任务名称。</param>
/// <param name="Status">状态。</param>
/// <param name="StartedAt">开始时间；对外接口启动之前就在运行的任务为 null。</param>
/// <param name="FinishedAt">结束时间，结束后才有。</param>
/// <param name="Message">错误说明。</param>
/// <param name="Result">任务结果，结束后才有。</param>
public sealed record SoloRunDto(Guid RunId, string TaskId, string TaskName, SoloRunStatus Status, DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt = null, string? Message = null, SoloTaskResultDto? Result = null);

/// <summary>独立任务：查看参数、启动、查询结果和停止。独立任务不排队，已有任务时拒绝启动。</summary>
public sealed class SoloTaskOperations(
    SoloTaskRegistry registry,
    SoloTaskParamFactory paramFactory,
    SoloTaskExecutionService execution,
    SoloRunHistory history,
    TaskParameterDescriber describer,
    IConfigService configs,
    IAccountConfigService accountConfigs,
    Lazy<AccountGameService> games) : IExternalOperations
{
    /// <summary>启动独立任务的操作 ID。</summary>
    internal const string StartId = "soloRuns.start";

    /// <summary>列出可以单独运行的任务。</summary>
    [ExternalOperation("soloTasks.list", ExternalEffect.Read, "列出自动秘境、自动伐木等可以单独运行的任务", Permission = ExternalPermission.Tasks)]
    public IReadOnlyList<SoloTaskDto> List() => registry.GetByScope(SoloTaskScopes.Standalone)
        .OrderBy(task => task.Order).Select(task => new SoloTaskDto(task.TaskId, task.DisplayName, task.Description, task.Group)).ToArray();

    /// <summary>取得任务的参数说明。</summary>
    [ExternalOperation("soloTasks.get", ExternalEffect.Read, "取得一个独立任务的参数说明，以及按账号当前设置生成的参数；在桌面分身或网页版云原神里玩的账号，打开游戏后才有生成的参数", Permission = ExternalPermission.Tasks)]
    public async Task<SoloTaskDetailDto> GetAsync(SoloTaskRequest request, ExternalAccount account, CancellationToken ct)
    {
        var task = Find(request.TaskId);
        JsonNode? parameters = null;
        string? requiredInput = null;
        if (ReferenceEquals(configs.Runtime.Account, accountConfigs.GetFor(account.Id).Account))
        {
            try
            {
                parameters = JsonNode.Parse(task.SerializeParam(paramFactory.Create(task.TaskId)));
            }
            catch (SoloTaskInputRequiredException exception)
            {
                requiredInput = exception.Message;
            }
        }
        else if (games.Value.Find(account.Id) is { IsOpen: true, Place: not GamePlace.Local })
        {
            // 参数按进程正在使用的设置生成，别的账号由它自己的后台进程生成
            return (await games.Value.InvokeAsync<SoloTaskDetailDto>(account.Id, "soloTasks.get", request, ct).ConfigureAwait(false))!;
        }

        return new SoloTaskDetailDto(task.TaskId, task.DisplayName, task.Description, task.Group,
            await describer.DescribeAsync(PuloniaSoloTaskSchema.Create(task.ParamType), PuloniaSoloTaskExecutor.ToTaskType(task.TaskId), [], ct)
                .ConfigureAwait(false), parameters, requiredInput);
    }

    /// <summary>启动独立任务。</summary>
    [ExternalOperation(StartId, ExternalEffect.Control, "启动一个独立任务，没有写的参数使用账号的当前设置；游戏没有打开时先打开，等到能够操作才返回；已有任务在运行时返回 busy",
        Permission = ExternalPermission.Tasks, StartsBackgroundWork = true, RunsInGame = true, OpensGame = true)]
    public async Task<SoloRunDto> StartAsync(StartSoloRunRequest request)
    {
        var task = Find(request.TaskId);
        var response = await execution.StartAsync(new SoloTaskStartRequest
        {
            RunId = request.RunId ?? Guid.NewGuid(),
            TaskId = task.TaskId,
            Parameters = CreateParameters(task, ExternalAccessJson.ToJObject(request.Parameters))
        }).ConfigureAwait(false);
        return response.Accepted
            ? history.Read(response.Status)
            : throw new ExternalAccessException(ExternalErrorCodes.Busy, response.ErrorMessage ?? "已有任务在运行。",
                new { runId = response.Status.RunId, taskId = response.Status.TaskId });
    }

    /// <summary>列出运行。</summary>
    [ExternalOperation("soloRuns.list", ExternalEffect.Read, "列出账号正在运行和最近结束的独立任务，包括从软件界面启动的，最近开始的在前；关闭桌面分身、网页版云原神或重启软件后不再保留",
        Permission = ExternalPermission.Basic, RunsInGame = true)]
    public IReadOnlyList<SoloRunDto> ListRuns() => history.List();

    /// <summary>查询一次运行。</summary>
    [ExternalOperation("soloRuns.get", ExternalEffect.Read, "查询一次独立任务运行的状态和结果；关闭桌面分身、网页版云原神或重启软件后不再保留", Permission = ExternalPermission.Basic, RunsInGame = true)]
    public SoloRunDto GetRun(SoloRunRequest request) => history.List().FirstOrDefault(run => run.RunId == request.RunId)
        ?? throw new KeyNotFoundException($"没有运行 {request.RunId}。");

    /// <summary>停止一次运行，不等待它退出。</summary>
    [ExternalOperation("soloRuns.stop", ExternalEffect.Control, "停止一次独立任务运行，不等待它退出",
        Permission = ExternalPermission.Tasks, StartsBackgroundWork = true, RunsInGame = true)]
    public async Task StopAsync(SoloRunRequest request)
    {
        var response = await execution.StopAsync(new SoloTaskStopRequest { RunId = request.RunId }).ConfigureAwait(false);
        if (!response.Accepted)
        {
            throw new KeyNotFoundException(response.ErrorMessage);
        }
    }

    /// <summary>用调用方的参数覆盖当前设置，并按任务的参数类型校验。</summary>
    private JObject CreateParameters(SoloTaskDescriptor task, JObject overrides)
    {
        var parameters = JObject.Parse(task.SerializeParam(CreateBaseParameters(task, overrides)));
        if (overrides.Properties().FirstOrDefault(property => !parameters.ContainsKey(property.Name)) is { } unknown)
        {
            throw new ArgumentException($"任务 {task.TaskId} 没有参数 {unknown.Name}。");
        }

        parameters.Merge(overrides, new JsonMergeSettings
        {
            MergeArrayHandling = MergeArrayHandling.Replace,
            MergeNullValueHandling = MergeNullValueHandling.Merge
        });
        _ = task.DeserializeParam(parameters.ToString());
        return parameters;
    }

    /// <summary>按当前设置生成参数；设置中缺少的内容可以由调用方的参数补上。</summary>
    private object CreateBaseParameters(SoloTaskDescriptor task, JObject overrides)
    {
        try
        {
            return paramFactory.Create(task.TaskId);
        }
        catch (SoloTaskInputRequiredException exception)
        {
            if (exception.ParameterName is { } name && overrides.ContainsKey(name))
            {
                return task.CreateDefaultParam();
            }

            throw new ExternalAccessException(ExternalErrorCodes.NeedsInput, exception.Message, new { parameter = exception.ParameterName });
        }
    }

    /// <summary>查找可以单独运行的任务。</summary>
    private SoloTaskDescriptor Find(string taskId)
        => registry.TryGet(taskId, out var task) && task.Scopes.HasFlag(SoloTaskScopes.Standalone)
            ? task
            : throw new KeyNotFoundException($"没有独立任务 {taskId}。");
}
