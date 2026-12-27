using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    [property: Description("任务参数，没有写的使用软件中的当前设置；字段见 soloTasks.get")] JsonObject? Parameters = null,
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
/// <param name="Status">状态。</param>
/// <param name="Message">错误说明。</param>
/// <param name="Result">任务结果，结束后才有。</param>
public sealed record SoloRunDto(Guid RunId, string TaskId, SoloRunStatus Status, string? Message = null, SoloTaskResultDto? Result = null)
{
    /// <summary>由运行中的状态转换。</summary>
    public static SoloRunDto From(SoloTaskStatusSnapshot status) => new(status.RunId!.Value, status.TaskId!, status.State switch
    {
        SoloTaskRunState.Starting => SoloRunStatus.Starting,
        SoloTaskRunState.Stopping => SoloRunStatus.Stopping,
        _ => SoloRunStatus.Running
    });

    /// <summary>由运行结果转换。</summary>
    public static SoloRunDto From(SoloTaskRunCompletedEventArgs args) => new(args.RunId, args.TaskId, args.Result.Outcome switch
    {
        SoloTaskRunOutcome.Completed => SoloRunStatus.Completed,
        SoloTaskRunOutcome.Cancelled => SoloRunStatus.Cancelled,
        SoloTaskRunOutcome.Faulted => SoloRunStatus.Faulted,
        _ => SoloRunStatus.Rejected
    }, args.Result.ErrorMessage, args.Result.TaskResult is { } result
        ? new SoloTaskResultDto(result.Kind, result.Message, result.ReasonCode, JsonSerializer.SerializeToNode(result.Data, SoloTaskJson.Options))
        : null);
}

/// <summary>独立任务：查看参数、启动、查询结果和停止。独立任务不排队，已有任务时拒绝启动。</summary>
public sealed class SoloTaskOperations : IExternalOperations
{
    /// <summary>保留的运行结果数量。</summary>
    private const int HistoryCapacity = 20;

    /// <summary>独立任务注册表。</summary>
    private readonly SoloTaskRegistry _registry;

    /// <summary>按当前设置生成参数。</summary>
    private readonly SoloTaskParamFactory _paramFactory;

    /// <summary>独立任务执行服务。</summary>
    private readonly SoloTaskExecutionService _execution;

    /// <summary>最近结束的运行，最旧的在前；只保存在内存中。</summary>
    private readonly Queue<SoloRunDto> _history = new();

    /// <summary>开始记录运行结果。</summary>
    public SoloTaskOperations(SoloTaskRegistry registry, SoloTaskParamFactory paramFactory, SoloTaskExecutionService execution)
    {
        _registry = registry;
        _paramFactory = paramFactory;
        _execution = execution;
        execution.RunCompleted += (_, args) => Remember(SoloRunDto.From(args));
    }

    /// <summary>列出可以单独运行的任务。</summary>
    [ExternalOperation("soloTasks.list", ExternalAccessLevel.Read, "列出自动秘境、自动伐木等可以单独运行的任务")]
    public IReadOnlyList<SoloTaskDto> List() => _registry.GetByScope(SoloTaskScopes.Standalone)
        .OrderBy(task => task.Order).Select(task => new SoloTaskDto(task.TaskId, task.DisplayName, task.Description, task.Group)).ToArray();

    /// <summary>取得任务的参数说明。</summary>
    [ExternalOperation("soloTasks.get", ExternalAccessLevel.Read, "取得一个独立任务的参数说明，以及按软件当前设置生成的参数")]
    public SoloTaskDetailDto Get(SoloTaskRequest request)
    {
        var task = Find(request.TaskId);
        JsonNode? parameters = null;
        string? requiredInput = null;
        try
        {
            parameters = JsonNode.Parse(task.SerializeParam(_paramFactory.Create(task.TaskId)));
        }
        catch (SoloTaskInputRequiredException exception)
        {
            requiredInput = exception.Message;
        }

        return new SoloTaskDetailDto(task.TaskId, task.DisplayName, task.Description, task.Group,
            ExternalAccessJson.ToNode(PuloniaSoloTaskSchema.Create(task.ParamType)), parameters, requiredInput);
    }

    /// <summary>启动独立任务。</summary>
    [ExternalOperation("soloRuns.start", ExternalAccessLevel.Control, "启动一个独立任务，没有写的参数使用软件中的当前设置；已有任务在运行时返回 busy",
        StartsBackgroundWork = true)]
    public async Task<SoloRunDto> StartAsync(StartSoloRunRequest request)
    {
        var task = Find(request.TaskId);
        var response = await _execution.StartAsync(new SoloTaskStartRequest
        {
            RunId = request.RunId ?? Guid.NewGuid(),
            TaskId = task.TaskId,
            Parameters = CreateParameters(task, ExternalAccessJson.ToJObject(request.Parameters))
        }).ConfigureAwait(false);
        return response.Accepted
            ? SoloRunDto.From(response.Status)
            : throw new ExternalAccessException(ExternalErrorCodes.Busy, response.ErrorMessage ?? "已有任务在运行。",
                new { runId = response.Status.RunId, taskId = response.Status.TaskId });
    }

    /// <summary>查询一次运行。</summary>
    [ExternalOperation("soloRuns.get", ExternalAccessLevel.Read, "查询一次独立任务运行的状态和结果；软件重启后不再保留")]
    public SoloRunDto GetRun(SoloRunRequest request)
    {
        // 先看正在运行的，再看历史；任务恰好在两次读取之间结束时，历史中已经有结果
        if (_execution.GetStatus() is { IsActive: true } status && status.RunId == request.RunId)
        {
            return SoloRunDto.From(status);
        }

        lock (_history)
        {
            return _history.FirstOrDefault(run => run.RunId == request.RunId) ?? throw new KeyNotFoundException($"没有运行 {request.RunId}。");
        }
    }

    /// <summary>停止一次运行，不等待它退出。</summary>
    [ExternalOperation("soloRuns.stop", ExternalAccessLevel.Control, "停止一次独立任务运行，不等待它退出", StartsBackgroundWork = true)]
    public async Task StopAsync(SoloRunRequest request)
    {
        var response = await _execution.StopAsync(new SoloTaskStopRequest { RunId = request.RunId }).ConfigureAwait(false);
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
            return _paramFactory.Create(task.TaskId);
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
        => _registry.TryGet(taskId, out var task) && task.Scopes.HasFlag(SoloTaskScopes.Standalone)
            ? task
            : throw new KeyNotFoundException($"没有独立任务 {taskId}。");

    /// <summary>记录运行结果，只保留最近的若干次。</summary>
    private void Remember(SoloRunDto run)
    {
        lock (_history)
        {
            _history.Enqueue(run);
            while (_history.Count > HistoryCapacity)
            {
                _history.Dequeue();
            }
        }
    }
}
