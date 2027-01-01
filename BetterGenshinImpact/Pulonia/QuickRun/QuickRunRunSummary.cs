using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>一次快速运行所处的阶段或结果，决定运行条的颜色和按钮。</summary>
public enum QuickRunRunState
{
    /// <summary>排队中。</summary>
    Queued,

    /// <summary>正在运行。</summary>
    Running,

    /// <summary>正在停止。</summary>
    Stopping,

    /// <summary>完成。</summary>
    Completed,

    /// <summary>队伍不对：切换失败，或部分路线因缺少角色没有执行。</summary>
    TeamProblem,

    /// <summary>其他失败。</summary>
    Failed,

    /// <summary>用户停止。</summary>
    Stopped
}

/// <summary>把运行状态整理成界面文字：做到第几条、结束后完成了什么、没完成的原因。</summary>
public sealed class QuickRunRunSummary
{
    /// <summary>运行 ID。</summary>
    public required string RunId { get; init; }

    /// <summary>运行的条目；条目已经不在索引中时为 null。</summary>
    public QuickRunItem? Item { get; init; }

    /// <summary>运行名称。</summary>
    public required string Name { get; init; }

    /// <summary>所处阶段或结果。</summary>
    public required QuickRunRunState State { get; init; }

    /// <summary>进度、结果或原因。</summary>
    public required string Detail { get; init; }

    /// <summary>已经结束的路线条数，包括没刷新而跳过的。</summary>
    public int Finished { get; init; }

    /// <summary>路线总条数；秘境、首领和脚本为 1。</summary>
    public int Total { get; init; }

    /// <summary>是否还没有结束。</summary>
    public bool IsActive => State is QuickRunRunState.Queued or QuickRunRunState.Running or QuickRunRunState.Stopping;

    /// <summary>根据运行视图生成说明。</summary>
    /// <param name="run">运行状态。</param>
    /// <param name="snapshot">开始时固定的快照，提供路线清单；还没有开始时为 null。</param>
    /// <param name="item">运行的条目。</param>
    /// <returns>说明。</returns>
    public static QuickRunRunSummary Create(PuloniaTaskRunView run, PuloniaTaskSnapshot? snapshot, QuickRunItem? item)
    {
        var tasks = snapshot is null ? [] : EnumerateTasks(snapshot.RootTask).ToArray();
        // 同一条路线可能有多次尝试，只看最后一次
        var results = run.NodeResults.GroupBy(result => result.TaskAddress).Select(group => group.Last())
            .Where(result => tasks.Any(task => task.TaskAddress == result.TaskAddress)).ToArray();
        var state = run.Status switch
        {
            PuloniaTaskRunStatus.Queued => QuickRunRunState.Queued,
            PuloniaTaskRunStatus.Running => QuickRunRunState.Running,
            PuloniaTaskRunStatus.Cancelling => QuickRunRunState.Stopping,
            PuloniaTaskRunStatus.Succeeded => QuickRunRunState.Completed,
            PuloniaTaskRunStatus.Cancelled => QuickRunRunState.Stopped,
            _ => results.Any(IsTeamProblem) ? QuickRunRunState.TeamProblem : QuickRunRunState.Failed
        };
        return new QuickRunRunSummary
        {
            RunId = run.RunId, Item = item, Name = run.PlanName, State = state, Finished = results.Length, Total = tasks.Length,
            Detail = state switch
            {
                QuickRunRunState.Queued => run.Message,
                QuickRunRunState.Running => DescribeProgress(run, tasks, results),
                QuickRunRunState.Stopping => "正在停止…",
                _ => DescribeResult(run, state, tasks, results)
            }
        };
    }

    /// <summary>运行中：第几条、当前路线、跳过了几条。只有一个任务时显示任务自己的状态。</summary>
    private static string DescribeProgress(PuloniaTaskRunView run, PuloniaTaskPreparedTask[] tasks, PuloniaTaskNodeResult[] results)
    {
        var index = Array.FindIndex(tasks, task => task.TaskAddress == run.CurrentTaskAddress);
        if (tasks.Length <= 1 || index < 0) return run.Message;
        var skipped = results.Count(PuloniaRouteCooldown.IsCooldownSkip);
        return $"第 {index + 1}/{tasks.Length} 条 · {tasks[index].Name}" + (skipped > 0 ? $" · 没刷新的 {skipped} 条已跳过" : "");
    }

    /// <summary>结束后：跑完几条、约多少个、用时，以及没完成的原因。</summary>
    private static string DescribeResult(PuloniaTaskRunView run, QuickRunRunState state, PuloniaTaskPreparedTask[] tasks,
        PuloniaTaskNodeResult[] results)
    {
        // 1. 完成了什么
        var done = results.Where(result => result.Status == PuloniaTaskNodeStatus.Succeeded).ToArray();
        var parts = new List<string>();
        if (tasks.Length > 1)
        {
            parts.Add($"跑完 {done.Length} 条路线");
            if (done.Length > 0 && done.All(result => QuickRunRouteOption.ReadCount(result.TaskName) is not null))
                parts.Add($"约 {done.Sum(result => QuickRunRouteOption.ReadCount(result.TaskName)!.Value)} 个");
        }

        if (run is { StartedAt: { } started, FinishedAt: { } finished }) parts.Add("用时 " + FormatElapsed(finished - started));
        var summary = string.Join("，", parts);
        if (state is QuickRunRunState.Completed or QuickRunRunState.Stopped) return summary;

        // 2. 切换队伍失败时整次运行已经停止；缺少角色时只跳过了对应的路线
        var failed = results.Where(result => result.Status is not (PuloniaTaskNodeStatus.Succeeded or PuloniaTaskNodeStatus.Skipped)).ToArray();
        if (failed.FirstOrDefault(result => result.ReasonCode == PathingResult.ReasonPartySwitchFailed) is { } switchFailed)
        {
            var party = (string?)tasks.First(task => task.TaskAddress == switchFailed.TaskAddress).Parameters["party_name"];
            return (string.IsNullOrEmpty(party) ? "切换队伍失败" : $"没有切换到“{party}”，请确认游戏里有同名队伍")
                   + (tasks.Length > 1 ? "。其余路线没有继续" : "");
        }

        // 3. 其他原因取第一条失败的说明，全部原因在执行记录里
        var reason = (failed.FirstOrDefault(IsTeamProblem) ?? failed.FirstOrDefault())?.Message ?? run.Message;
        return tasks.Length > 1 ? $"跑完 {done.Length} 条，{failed.Length} 条没跑完：{reason}" : reason;
    }

    /// <summary>是否因为队伍不对而没有执行。</summary>
    private static bool IsTeamProblem(PuloniaTaskNodeResult result)
        => result.ReasonCode is PathingResult.ReasonPartySwitchFailed or PathingResult.ReasonCharacterMissing;

    /// <summary>按执行顺序列出实际执行的任务，不含分组和禁用的节点。</summary>
    private static IEnumerable<PuloniaTaskPreparedTask> EnumerateTasks(PuloniaTaskPreparedTask task)
        => !task.IsEnabled ? [] : task.Children.Count > 0 ? task.Children.SelectMany(EnumerateTasks) : task.TaskType == "group" ? [] : [task];

    /// <summary>用时的简短写法。</summary>
    private static string FormatElapsed(TimeSpan elapsed)
        => elapsed.TotalMinutes < 1 ? $"{Math.Max(1, (int)elapsed.TotalSeconds)} 秒"
            : elapsed.TotalHours < 1 ? $"{(int)elapsed.TotalMinutes} 分钟" : $"{(int)elapsed.TotalHours} 小时 {elapsed.Minutes} 分钟";
}
