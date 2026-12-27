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

/// <summary>运行计划的参数。</summary>
/// <param name="PlanId">计划 ID。</param>
/// <param name="TargetTaskId">只运行这个任务或分组。</param>
/// <param name="StartTaskAddress">从这个任务开始运行。</param>
/// <param name="AllowDuplicate">是否允许重复排队。</param>
public sealed record StartRunRequest([property: Description("计划 ID，取自 plans.list")] string PlanId,
    [property: Description("只运行计划中的这个任务或分组")] string? TargetTaskId = null,
    [property: Description("从计划中的这个任务开始运行")] string? StartTaskAddress = null,
    [property: Description("同一计划还没跑完时是否继续排队，默认拒绝")] bool AllowDuplicate = false);

/// <summary>指定一次运行。</summary>
/// <param name="RunId">运行 ID。</param>
public sealed record RunRequest([property: Description("运行 ID")] string RunId);

/// <summary>查询运行列表的参数。</summary>
/// <param name="Active">只返回没有结束的，或只返回已结束的。</param>
/// <param name="Limit">最多返回的条数。</param>
/// <param name="Before">分页起点。</param>
public sealed record ListRunsRequest([property: Description("true 只返回没有结束的，false 只返回已结束的，不填则全部返回")] bool? Active = null,
    [property: Description("最多返回多少条，默认 20，上限 100")] int Limit = 20,
    [property: Description("只返回比这个运行 ID 更早的运行，用于翻页")] string? Before = null);

/// <summary>正在执行的任务在本次运行中的位置。</summary>
/// <param name="TaskName">任务名称；还没有开始第一个任务时为 null。</param>
/// <param name="TaskType">任务类型。</param>
/// <param name="Index">第几个任务，从 1 开始；还没有开始第一个任务时为 0。</param>
/// <param name="Total">本次运行要依次处理的任务数，不含停用的任务。</param>
public sealed record RunProgressDto(string? TaskName, string? TaskType, int Index, int Total);

/// <summary>一次计划运行。</summary>
/// <param name="RunId">运行 ID。</param>
/// <param name="PlanId">计划 ID。</param>
/// <param name="PlanName">计划名称。</param>
/// <param name="Source">启动来源，经接口启动的为 <c>external</c>。</param>
/// <param name="Status">状态。</param>
/// <param name="Message">状态摘要或结束原因。</param>
/// <param name="CurrentTaskAddress">正在执行或最近结束的任务地址。</param>
/// <param name="Progress">执行进度，只有正在执行的运行才有。</param>
/// <param name="AccountId">使用的账户 ID；还没有确定，或不需要账户时为 null。</param>
/// <param name="SubmittedAt">提交时间。</param>
/// <param name="StartedAt">开始执行的时间。</param>
/// <param name="FinishedAt">结束时间。</param>
/// <param name="Results">已结束任务的结果，只在查询单次运行时返回。</param>
public sealed record RunDto(string RunId, string PlanId, string PlanName, string Source, PuloniaTaskRunStatus Status, string Message,
    string? CurrentTaskAddress, RunProgressDto? Progress, string? AccountId, DateTimeOffset SubmittedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt, IReadOnlyList<RunTaskResultDto>? Results);

/// <summary>运行识别到的一种获得物。</summary>
/// <param name="Name">名称。</param>
/// <param name="Count">数量，没有识别到时为 null。</param>
public sealed record RunGainDto(string Name, int? Count);

/// <summary>一项可以直接展示的关键结果。</summary>
/// <param name="Label">中文名称。</param>
/// <param name="Value">内容。</param>
public sealed record RunHighlightDto(string Label, JsonNode? Value);

/// <summary>运行中一个任务的结果。</summary>
/// <param name="TaskAddress">任务地址。</param>
/// <param name="TaskName">任务名称。</param>
/// <param name="TaskType">任务类型。</param>
/// <param name="Attempt">第几次尝试。</param>
/// <param name="Status">结果。</param>
/// <param name="Message">说明。</param>
/// <param name="StartedAt">开始时间。</param>
/// <param name="FinishedAt">结束时间。</param>
/// <param name="Gains">识别到的获得物。</param>
/// <param name="Highlights">整理后的关键结果，与软件的执行记录一致。</param>
/// <param name="Data">任务自己的结果数据。</param>
public sealed record RunTaskResultDto(string TaskAddress, string TaskName, string TaskType, int Attempt, PuloniaTaskNodeStatus Status,
    string Message, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, IReadOnlyList<RunGainDto> Gains,
    IReadOnlyList<RunHighlightDto> Highlights, JsonNode? Data)
{
    /// <summary>由节点结果转换。</summary>
    public static RunTaskResultDto From(PuloniaTaskNodeResult result) => new(result.TaskAddress, result.TaskName, result.TaskType,
        result.Attempt, result.Status, result.Message, result.StartedAt, result.FinishedAt,
        PuloniaTaskResultInterpreter.ReadGains(result).Select(gain => new RunGainDto(gain.Name, gain.Count)).ToArray(),
        PuloniaTaskResultInterpreter.ReadEntries(result).Select(entry => new RunHighlightDto(entry.Label, ExternalAccessJson.ToNode(entry.Value))).ToArray(),
        ExternalAccessJson.ToNode(result.Data));
}

/// <summary>任务计划的运行，只涉及当前实例。同一实例的运行依次排队。</summary>
public sealed class RunOperations(IPuloniaTaskService tasks, RunReader reader) : IExternalOperations
{
    /// <summary>经接口启动的运行在执行记录中的来源。</summary>
    private const string Source = "external";

    /// <summary>每页最多返回的条数。</summary>
    private const int MaxLimit = 100;

    /// <summary>运行一个已保存的计划。</summary>
    [ExternalOperation("runs.start", ExternalAccessLevel.Control, "运行一个已保存的任务计划，返回运行 ID；已有任务时排队等待", StartsBackgroundWork = true)]
    public async Task<RunStartedDto> StartAsync(StartRunRequest request, CancellationToken ct)
    {
        if (!request.AllowDuplicate)
        {
            await CheckDuplicateAsync(request.PlanId, ct).ConfigureAwait(false);
        }

        return new RunStartedDto(await tasks.EnqueueAsync(new PuloniaTaskRequest
        {
            PlanId = request.PlanId,
            TargetTaskId = request.TargetTaskId,
            StartTaskAddress = request.StartTaskAddress,
            Source = Source
        }, ct).ConfigureAwait(false));
    }

    /// <summary>列出运行，最近提交的在前。</summary>
    [ExternalOperation("runs.list", ExternalAccessLevel.Read, "列出当前实例的计划运行，最近提交的在前")]
    public async Task<IReadOnlyList<RunDto>> ListAsync(ListRunsRequest request, CancellationToken ct)
    {
        var runs = (await tasks.ListRunsAsync(ct).ConfigureAwait(false)).OrderByDescending(run => run.SubmittedAt).AsEnumerable();
        if (request.Before is { } before)
        {
            runs = runs.SkipWhile(run => run.RunId != before).Skip(1);
        }

        return runs.Where(run => request.Active is not { } active || PuloniaTaskRunClassifier.IsActive(run.Status) == active)
            .Take(Math.Clamp(request.Limit, 1, MaxLimit)).Select(run => reader.Read(run)).ToArray();
    }

    /// <summary>取得一次运行及各任务的结果。</summary>
    [ExternalOperation("runs.get", ExternalAccessLevel.Read, "取得一次计划运行的状态和各任务的结果")]
    public async Task<RunDto> GetAsync(RunRequest request, CancellationToken ct)
        => reader.Read(await FindAsync(request.RunId, ct).ConfigureAwait(false), includesResults: true);

    /// <summary>取消一次运行，不等待它退出。</summary>
    [ExternalOperation("runs.cancel", ExternalAccessLevel.Control, "取消一次计划运行，不等待它退出", StartsBackgroundWork = true)]
    public async Task CancelAsync(RunRequest request, CancellationToken ct)
    {
        await FindAsync(request.RunId, ct).ConfigureAwait(false);
        await tasks.RequestCancelAsync(request.RunId, ct).ConfigureAwait(false);
    }

    /// <summary>查找运行。</summary>
    private async Task<PuloniaTaskRunView> FindAsync(string runId, CancellationToken ct)
        => (await tasks.ListRunsAsync(ct).ConfigureAwait(false)).FirstOrDefault(run => run.RunId == runId)
           ?? throw new KeyNotFoundException($"没有运行 {runId}。");

    /// <summary>同一计划还没跑完时拒绝，避免机器人重复发送消息造成重复运行。</summary>
    private async Task CheckDuplicateAsync(string planId, CancellationToken ct)
    {
        var active = (await tasks.ListRunsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(run => run.PlanId == planId && PuloniaTaskRunClassifier.IsActive(run.Status));
        if (active is not null)
        {
            throw new ExternalAccessException(ExternalErrorCodes.Busy, $"计划“{active.PlanName}”还没有跑完。",
                new { runId = active.RunId, status = active.Status });
        }
    }
}
