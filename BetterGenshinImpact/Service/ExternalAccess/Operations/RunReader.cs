using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using System.Collections.Concurrent;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>把计划运行转换为对外数据，供查询和事件共用；执行进度由运行开始时固定的任务快照算出。</summary>
public sealed class RunReader
{
    /// <summary>缓存的任务清单数量上限，超过后清空；同时执行的运行不会超过打开的游戏数量。</summary>
    private const int MaxCachedRuns = 16;

    /// <summary>正在执行的运行的任务清单，以运行 ID 索引。</summary>
    private readonly ConcurrentDictionary<string, PuloniaTaskPreparedTask[]> _tasks = new(StringComparer.Ordinal);

    /// <summary>转换一次运行。</summary>
    /// <param name="run">运行视图。</param>
    /// <param name="includesResults">是否包含各任务的结果。</param>
    public RunDto Read(PuloniaTaskRunView run, bool includesResults = false) => new(run.RunId, run.PlanId, run.PlanName, run.Source,
        run.Status, run.Message, run.CurrentTaskAddress, ReadProgress(run), run.AccountId, run.SubmittedAt, run.StartedAt, run.FinishedAt,
        includesResults ? run.NodeResults.Select(RunTaskResultDto.From).ToArray() : null);

    /// <summary>计算执行进度；没有在执行时为 null。</summary>
    private RunProgressDto? ReadProgress(PuloniaTaskRunView run)
    {
        if (run.Status is not (PuloniaTaskRunStatus.Running or PuloniaTaskRunStatus.Cancelling))
        {
            return null;
        }

        if (!_tasks.TryGetValue(run.RunId, out var tasks))
        {
            tasks = ReadTasks(run);
            // 刚开始时可能还没有快照，下次再读
            if (tasks.Length > 0)
            {
                if (_tasks.Count >= MaxCachedRuns)
                {
                    _tasks.Clear();
                }

                _tasks[run.RunId] = tasks;
            }
        }

        var index = Array.FindIndex(tasks, task => task.TaskAddress == run.CurrentTaskAddress);
        var current = index < 0 ? null : tasks[index];
        return new RunProgressDto(current?.Name, current?.TaskType, index + 1, tasks.Length);
    }

    /// <summary>按执行顺序列出本次运行要处理的任务，不含停用的和起始任务之前的。</summary>
    private static PuloniaTaskPreparedTask[] ReadTasks(PuloniaTaskRunView run)
        => PuloniaTaskJson.FindSnapshot(run) is not { } snapshot ? [] : EnumerateTasks(snapshot.RootTask)
            .SkipWhile(task => run.StartTaskAddress is { } start && !PuloniaTaskRunClassifier.IsInSubtree(task.TaskAddress, start))
            .Where(task => task.IsEnabled).ToArray();

    /// <summary>按执行顺序展开分组。</summary>
    private static IEnumerable<PuloniaTaskPreparedTask> EnumerateTasks(PuloniaTaskPreparedTask task)
        => task.TaskType == "group" ? task.Children.SelectMany(EnumerateTasks) : [task];
}
