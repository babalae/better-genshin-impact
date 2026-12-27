using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>把计划运行转换为对外数据，供查询和事件共用；执行进度由运行开始时固定的任务快照算出。</summary>
public sealed class RunReader
{
    /// <summary>最近一次读取的任务清单。同一实例的运行依次执行，只需要保留一份。</summary>
    private volatile RunTasks? _cache;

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

        if (_cache is not { } cache || cache.RunId != run.RunId)
        {
            _cache = cache = new RunTasks(run.RunId, ReadTasks(run));
        }

        var index = Array.FindIndex(cache.Tasks, task => task.TaskAddress == run.CurrentTaskAddress);
        var current = index < 0 ? null : cache.Tasks[index];
        return new RunProgressDto(current?.Name, current?.TaskType, index + 1, cache.Tasks.Length);
    }

    /// <summary>按执行顺序列出本次运行要处理的任务，不含停用的和起始任务之前的。</summary>
    private static PuloniaTaskPreparedTask[] ReadTasks(PuloniaTaskRunView run)
        => EnumerateTasks(PuloniaTaskJson.ReadSnapshot(run.SnapshotJson).RootTask)
            .SkipWhile(task => run.StartTaskAddress is { } start && !PuloniaTaskRunClassifier.IsInSubtree(task.TaskAddress, start))
            .Where(task => task.IsEnabled).ToArray();

    /// <summary>按执行顺序展开分组。</summary>
    private static IEnumerable<PuloniaTaskPreparedTask> EnumerateTasks(PuloniaTaskPreparedTask task)
        => task.TaskType == "group" ? task.Children.SelectMany(EnumerateTasks) : [task];

    /// <summary>一次运行的任务清单。</summary>
    private sealed record RunTasks(string RunId, PuloniaTaskPreparedTask[] Tasks);
}
