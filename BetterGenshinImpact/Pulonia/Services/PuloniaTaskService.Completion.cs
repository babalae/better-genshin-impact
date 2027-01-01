using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 计划的“完成后”设置中属于单次运行的部分：开始和结束通知、检查每日奖励。
/// 关闭游戏、软件或电脑由主程序在全部账号做完后执行。这些步骤失败只写日志，不改变本次运行的结果。
/// </summary>
public sealed partial class PuloniaTaskService
{
    /// <summary>“完成后”用到的外部能力；为空时忽略计划的“完成后”设置（纯任务服务和单元测试）。</summary>
    private readonly IPuloniaRunCompletion? _completion;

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
            ? RunCompletionStepAsync("发送开始通知", async () =>
                _completion!.NotifyStarted(await GetNotificationNameAsync(state).ConfigureAwait(false), plan.Purpose))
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

    /// <summary>运行归档后发送“结束”通知；手动停止时不发送。</summary>
    /// <param name="state">已经归档的运行。</param>
    /// <param name="plan">入口计划；为空时不处理。</param>
    /// <param name="status">最终状态。</param>
    private Task NotifyRunFinishedAsync(RunState state, PuloniaTaskPlan? plan, PuloniaTaskRunStatus status)
        => plan is { Completion.Notify: true } && status != PuloniaTaskRunStatus.Cancelled
            ? RunCompletionStepAsync("发送结束通知", async () => await _completion!.NotifyFinishedAsync(
                await GetNotificationNameAsync(state).ConfigureAwait(false), plan.Purpose,
                status == PuloniaTaskRunStatus.Succeeded, DescribeRunResult(state)).ConfigureAwait(false))
            : Task.CompletedTask;

    /// <summary>通知中使用的名称：有多个账号时带上账号名。</summary>
    /// <param name="state">本次运行。</param>
    private async Task<string> GetNotificationNameAsync(RunState state)
    {
        var accounts = (await _accounts.LoadAccountsAsync().ConfigureAwait(false)).Accounts;
        return accounts.Count > 1 && accounts.Find(item => item.Id == state.AccountId) is { } account
            ? $"{account.Name}：{state.PlanName}"
            : state.PlanName;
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
}
