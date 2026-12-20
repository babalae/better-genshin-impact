using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 运行结束时写入日志窗口的结果说明，快速运行、任务计划与一条龙共用。
/// </summary>
public sealed partial class PuloniaTaskService
{
    /// <summary>
    /// 运行结束时写一行日志：完成、跳过和失败了多少，用了多久，没有全部完成时附上原因。
    /// 运行结果另写入执行记录，但用户在游戏里只能看到日志窗口，没有这一行就不知道已经结束。
    /// </summary>
    /// <param name="state">已经确定最终状态的运行；执行流程已结束，不再追加节点结果。</param>
    private void LogRunResult(RunState state)
    {
        var summary = DescribeRunResult(state);
        switch (state.Status)
        {
            case PuloniaTaskRunStatus.Succeeded:
                _logger.LogInformation("→ {Name} 运行完成：{Summary}", state.PlanName, summary);
                break;
            case PuloniaTaskRunStatus.Cancelled:
                _logger.LogInformation("→ {Name} 已停止：{Summary}", state.PlanName, summary);
                break;
            default:
                _logger.LogWarning("→ {Name} 没有全部完成：{Summary}。{Reason}", state.PlanName, summary, state.Message);
                break;
        }
    }

    /// <summary>概括一次运行，例如“完成 5 条路线，因路线 CD 跳过 1 条，用时 8 分 20 秒”。</summary>
    /// <param name="state">已经结束的运行。</param>
    private static string DescribeRunResult(RunState state)
    {
        // 1. 每个任务只看最后一次尝试；账户准备、未启用和起始任务之前的任务不计入
        var addresses = EnumerateLeafTasks(state.Snapshot.RootTask).Select(task => task.TaskAddress).ToHashSet(StringComparer.Ordinal);
        var results = state.NodeResults
            .Where(result => addresses.Contains(result.TaskAddress) && result.ReasonCode is not
                (PuloniaTaskRunClassifier.DisabledReason or PuloniaTaskRunClassifier.BeforeStartReason))
            .GroupBy(result => result.TaskAddress, StringComparer.Ordinal).Select(group => group.Last()).ToArray();
        if (results.Length == 0) return "没有执行任何任务";

        // 2. 只有地图追踪时按“条路线”说明，其余按“个任务”；随计划停止而中断的任务不算失败
        var (measure, noun) = results.All(result => result.TaskType == "pathing") ? ("条", "路线") : ("个", "任务");
        var cooldown = results.Count(PuloniaRouteCooldown.IsCooldownSkip);
        var skipped = results.Count(result => result.Status == PuloniaTaskNodeStatus.Skipped) - cooldown;
        var failed = results.Count(result => result.Status is not (PuloniaTaskNodeStatus.Succeeded
            or PuloniaTaskNodeStatus.Skipped or PuloniaTaskNodeStatus.Cancelled));
        var parts = new List<string>
        {
            $"完成 {results.Count(result => result.Status == PuloniaTaskNodeStatus.Succeeded)} {measure}{noun}"
        };
        if (cooldown > 0) parts.Add($"因路线 CD 跳过 {cooldown} {measure}");
        if (skipped > 0) parts.Add($"跳过 {skipped} {measure}");
        if (failed > 0) parts.Add($"失败 {failed} {measure}");

        // 3. 用时
        if (state.FinishedAt - state.StartedAt is { } elapsed)
            parts.Add($"用时 {(int)elapsed.TotalMinutes} 分 {elapsed.Seconds} 秒");
        return string.Join("，", parts);
    }
}
