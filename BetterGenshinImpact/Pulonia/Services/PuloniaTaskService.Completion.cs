using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 计划的“完成后”设置：开始和结束通知、检查每日奖励，以及队列清空后关闭游戏、桌面分身、软件或电脑。
/// 这些步骤失败只写日志，不改变本次运行的结果，也不影响后续排队的运行。
/// </summary>
public sealed partial class PuloniaTaskService
{
    /// <summary>其他实例仍在运行时，间隔多久再次检查能否关机或关闭桌面分身。</summary>
    internal TimeSpan CompletionRetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>“完成后”用到的外部能力；为空时忽略计划的“完成后”设置（纯任务服务和单元测试）。</summary>
    private readonly IPuloniaRunCompletion? _completion;

    /// <summary>
    /// 等待执行的完成后操作：队列中还有其他运行时先执行它们，最后只执行最近一次的操作。
    /// 只由消费循环读写，不落盘；程序重启后不再执行。
    /// </summary>
    private (string PlanName, PuloniaCompletionAction Action)? _pendingAction;

    /// <summary>是否已经提示过正在等待其他实例，避免每次检查都写日志。</summary>
    private bool _hasReportedWaiting;

    /// <summary>
    /// 从运行快照读取入口计划的用途和“完成后”设置，排队期间修改计划不影响本次运行。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <returns>入口计划；没有收尾能力，或只运行计划中的某个任务时为 null。</returns>
    private PuloniaTaskPlan? ReadCompletionPlan(RunState state)
    {
        if (_completion is null || state.Request.TargetTaskId is not null
            || !state.Snapshot.PlanJsonById.TryGetValue(state.Snapshot.PlanId, out var json))
            return null;
        try
        {
            return PuloniaTaskJson.Read<PuloniaTaskPlan>(json);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "读取“{Name}”的完成后设置失败，本次不执行", state.PlanName);
            return null;
        }
    }

    /// <summary>计划要求通知时发送“开始”通知。</summary>
    /// <param name="state">本次运行。</param>
    /// <param name="plan">入口计划；为空时不处理。</param>
    private Task NotifyRunStartedAsync(RunState state, PuloniaTaskPlan? plan)
        => plan is { Completion.Notify: true }
            ? RunCompletionStepAsync("发送开始通知", () =>
            {
                _completion!.NotifyStarted(state.PlanName, plan.Purpose);
                return Task.CompletedTask;
            })
            : Task.CompletedTask;

    /// <summary>
    /// 计划全部走完后检查每日奖励。仍属于本次运行：占用游戏输入，可以随运行停止。
    /// </summary>
    /// <param name="state">本次运行。</param>
    /// <param name="plan">入口计划；为空时不处理。</param>
    /// <param name="ct">运行令牌。</param>
    /// <exception cref="OperationCanceledException">检查期间运行被停止。</exception>
    private async Task CheckRunRewardsAsync(RunState state, PuloniaTaskPlan? plan, CancellationToken ct)
    {
        if (plan is not { Completion.CheckRewards: true })
            return;
        lock (_runsGate)
        {
            state.CurrentTaskAddress = null;
            state.Message = "任务已全部执行，正在检查每日奖励。";
        }
        RaiseRunChanged(state.RunId);
        await RunCompletionStepAsync("检查每日奖励", async () =>
        {
            using var lease = await _localNodes.AcquireLeaseAsync(ct).ConfigureAwait(false);
            // 持有任务锁期间标记会话，与节点执行一致
            using (GameTaskSessionScope.Enter())
                await _completion!.CheckRewardsAsync(lease.Runtime, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 运行归档后发送“结束”通知，并登记完成后操作。手动停止时两者都不执行，也取消之前登记的操作；
    /// 账户准备失败等需要人工处理的情况只通知、不登记，避免关机后错过问题。
    /// </summary>
    /// <param name="state">已经归档的运行。</param>
    /// <param name="plan">入口计划；为空时不处理。</param>
    /// <param name="status">最终状态。</param>
    private async Task FinishRunCompletionAsync(RunState state, PuloniaTaskPlan? plan, PuloniaTaskRunStatus status)
    {
        if (status == PuloniaTaskRunStatus.Cancelled)
        {
            _pendingAction = null;
            return;
        }
        if (plan is null)
            return;
        if (plan.Completion.Notify)
            await RunCompletionStepAsync("发送结束通知", () => _completion!.NotifyFinishedAsync(state.PlanName, plan.Purpose,
                status == PuloniaTaskRunStatus.Succeeded, DescribeRunResult(state))).ConfigureAwait(false);
        if (plan.Completion.Action == PuloniaCompletionAction.None)
            return;
        if (status is PuloniaTaskRunStatus.Succeeded or PuloniaTaskRunStatus.Failed)
        {
            _pendingAction = (state.PlanName, plan.Completion.Action);
            _hasReportedWaiting = false;
        }
        else
        {
            _logger.LogWarning("→ {Name} 需要人工处理，不执行完成后操作“{Action}”", state.PlanName, Describe(plan.Completion.Action));
        }
    }

    /// <summary>
    /// 本实例队列清空后执行登记的完成后操作。关机影响整台电脑，其他在线实例还有运行时继续等待；
    /// 关闭桌面分身会结束其中的任务，只等待分身中的运行。
    /// </summary>
    /// <returns>操作是否仍在等待；为 true 时调用方稍后再次检查。</returns>
    private async Task<bool> TryRunPendingActionAsync()
    {
        if (_pendingAction is not { } pending || _shutdown.IsCancellationRequested)
            return false;
        // 刚提交的运行先执行，它已经发出唤醒信号
        if (PickNextQueuedRun() is not null)
            return true;
        var isShutdown = pending.Action.HasFlag(PuloniaCompletionAction.Shutdown);
        if ((isShutdown || pending.Action.HasFlag(PuloniaCompletionAction.CloseChildSession))
            && await HasOtherActiveRunsAsync(isShutdown ? null : PuloniaInstanceKey.ChildSession).ConfigureAwait(false))
        {
            if (!_hasReportedWaiting)
                _logger.LogInformation("→ {Name} 已结束，{Instance}仍在运行任务，等任务结束后再执行：{Action}", pending.PlanName,
                    isShutdown ? "其他实例" : "桌面分身", Describe(pending.Action));
            _hasReportedWaiting = true;
            return true;
        }

        _pendingAction = null;
        _logger.LogInformation("→ {Name} 完成后操作：{Action}", pending.PlanName, Describe(pending.Action));
        if (isShutdown)
            _logger.LogWarning("电脑将在 60 秒后关机，需要取消时按 Win + R 运行 shutdown /a");
        await RunCompletionStepAsync("完成后操作", () => _completion!.RunActionAsync(pending.Action)).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// 其他在线实例是否还有执行中或排队的运行；已经退出的实例可能留下未更新的状态，不计入。
    /// </summary>
    /// <param name="onlyInstanceKey">只检查这个实例；为空时检查全部其他实例。</param>
    private async Task<bool> HasOtherActiveRunsAsync(string? onlyInstanceKey)
    {
        foreach (var file in _store.ListOtherInstanceStateFiles(_accounts.CurrentInstanceKey))
        {
            if (PuloniaInstanceKey.TryFromDirectoryName(file.DirectoryName) is not { } instanceKey
                || (onlyInstanceKey is not null && instanceKey != onlyInstanceKey)
                || !_accounts.IsInstanceOnline(instanceKey))
                continue;
            try
            {
                if (await PuloniaTaskStore.ReadInstanceStateAsync(file.Path, _shutdown.Token).ConfigureAwait(false)
                    is { } other && (other.ActiveRun is not null || other.PendingRequests.Count > 0))
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or PuloniaTaskValidationException)
            {
                // 读不出时无法确认已经结束，按仍在运行处理，稍后重试
                _logger.LogDebug(ex, "读取实例 {Instance} 的运行状态失败", instanceKey);
                return true;
            }
        }
        return false;
    }

    /// <summary>执行一个收尾步骤；失败只写日志，运行被停止时向上抛出。</summary>
    /// <param name="name">步骤名称，用于日志。</param>
    /// <param name="step">步骤内容。</param>
    /// <param name="ct">运行令牌；归档后的步骤不受它控制。</param>
    private async Task RunCompletionStepAsync(string name, Func<Task> step, CancellationToken ct = default)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 运行被停止时无论抛出什么异常都按取消处理
            ct.ThrowIfCancellationRequested();
            _logger.LogDebug(ex, "{Step}异常", name);
            _logger.LogWarning("{Step}失败：{Message}", name, ex.Message);
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>完成后操作的显示名称，多项以顿号分隔，用于日志。</summary>
    /// <param name="action">操作。</param>
    private static string Describe(PuloniaCompletionAction action)
    {
        var names = new List<string>();
        if (action.HasFlag(PuloniaCompletionAction.CloseGame)) names.Add("关闭游戏");
        if (action.HasFlag(PuloniaCompletionAction.CloseChildSession)) names.Add("关闭桌面分身");
        if (action.HasFlag(PuloniaCompletionAction.Shutdown)) names.Add("关机");
        if (action.HasFlag(PuloniaCompletionAction.CloseApp)) names.Add("关闭 BetterGI");
        return string.Join("、", names);
    }
}
