using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>正在运行的任务种类。</summary>
public enum ActivityKind
{
    /// <summary>任务计划运行，包括快速运行和脚本。</summary>
    Run,

    /// <summary>独立任务。</summary>
    SoloRun,

    /// <summary>从界面启动、没有运行 ID 的任务，例如旧调度器。</summary>
    Other
}

/// <summary>当前正在运行的任务。</summary>
/// <param name="Kind">任务种类。</param>
/// <param name="Id">运行 ID，可用于查询和停止；<see cref="ActivityKind.Other"/> 没有 ID。</param>
/// <param name="Name">任务名称。</param>
/// <param name="Paused">是否已暂停。</param>
public sealed record ActivityDto(ActivityKind Kind, string? Id, string? Name, bool Paused);

/// <summary>汇总本实例正在运行的任务，供状态查询和事件共用。</summary>
public sealed class ActivityReader(IPuloniaTaskService tasks, SoloTaskExecutionService soloTasks, SoloTaskRegistry registry)
{
    /// <summary>读取正在运行的任务和排队的计划数量。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>正在运行的任务，空闲时为 null；排队的计划数量。</returns>
    public async Task<(ActivityDto? Activity, int QueuedRuns)> ReadAsync(CancellationToken ct)
    {
        var runs = await tasks.ListRunsAsync(ct).ConfigureAwait(false);
        var queuedRuns = runs.Count(run => run.Status == PuloniaTaskRunStatus.Queued);
        var isPaused = RunnerContext.Instance.IsSuspend;

        if (runs.FirstOrDefault(run => run.Status is PuloniaTaskRunStatus.Running or PuloniaTaskRunStatus.Cancelling) is { } run)
        {
            return (new ActivityDto(ActivityKind.Run, run.RunId, run.PlanName, isPaused), queuedRuns);
        }

        if (soloTasks.GetStatus() is { IsActive: true } solo)
        {
            return (new ActivityDto(ActivityKind.SoloRun, solo.RunId.ToString(), registry.GetDisplayName(solo.TaskId), isPaused), queuedRuns);
        }

        // 所有任务都要先取得这个信号量，取不到说明有其他入口启动的任务在运行
        var isBusy = TaskControl.TaskSemaphore.CurrentCount == 0;
        return (isBusy ? new ActivityDto(ActivityKind.Other, null, null, isPaused) : null, queuedRuns);
    }

    /// <summary>要求当前没有任务在运行，用于启动不能排队的内容。</summary>
    /// <exception cref="ExternalAccessException">已有任务在运行。</exception>
    public async Task RequireIdleAsync(CancellationToken ct)
    {
        if ((await ReadAsync(ct).ConfigureAwait(false)).Activity is { } activity)
        {
            throw CreateBusy(activity);
        }
    }

    /// <summary>要求没有任务正在操作游戏，已暂停的任务不算。</summary>
    /// <exception cref="ExternalAccessException">有任务在运行，且没有暂停。</exception>
    public async Task RequireNotRunningAsync(CancellationToken ct)
    {
        if ((await ReadAsync(ct).ConfigureAwait(false)).Activity is { Paused: false } activity)
        {
            throw CreateBusy(activity);
        }
    }

    /// <summary>说明正在运行什么。</summary>
    private static ExternalAccessException CreateBusy(ActivityDto activity) => new(ExternalErrorCodes.Busy,
        activity.Name is null ? "当前实例正在运行其他任务。" : $"当前实例正在运行“{activity.Name}”。", activity);
}
