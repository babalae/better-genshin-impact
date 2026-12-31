using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>
/// 记录当前进程的独立任务运行，供查询和上报状态共用。界面、快捷键和接口启动的独立任务都经过同一个执行服务，因此都会记录。
/// 只保存在内存中，重启后清空。
/// </summary>
public sealed class SoloRunHistory
{
    /// <summary>保留的已结束运行数量。</summary>
    private const int Capacity = 20;

    /// <summary>独立任务注册表，用于取得任务名称。</summary>
    private readonly SoloTaskRegistry _registry;

    /// <summary>独立任务执行服务。</summary>
    private readonly SoloTaskExecutionService _execution;

    /// <summary>最近结束的运行，最近结束的在前；也是保护本类全部字段的锁。</summary>
    private readonly LinkedList<SoloRunDto> _finished = new();

    /// <summary>最近开始的运行和它的开始时间。</summary>
    private (Guid RunId, DateTimeOffset StartedAt)? _started;

    /// <summary>运行开始、状态变化或结束后触发。</summary>
    public event Action<SoloRunDto>? Changed;

    /// <summary>开始记录。</summary>
    public SoloRunHistory(SoloTaskRegistry registry, SoloTaskExecutionService execution)
    {
        _registry = registry;
        _execution = execution;
        execution.StatusChanged += (_, args) => OnStatusChanged(args.Status);
        execution.RunCompleted += (_, args) => OnCompleted(args);
    }

    /// <summary>列出正在运行和最近结束的运行，最近开始的在前。</summary>
    public IReadOnlyList<SoloRunDto> List()
    {
        // 先看正在运行的，再看已结束的；任务恰好在两次读取之间结束时，以已结束的记录为准
        var active = _execution.GetStatus() is { IsActive: true } status ? Read(status) : null;
        lock (_finished)
        {
            return active is null || _finished.Any(run => run.RunId == active.RunId) ? [.. _finished] : [active, .. _finished];
        }
    }

    /// <summary>转换正在运行的状态。</summary>
    public SoloRunDto Read(SoloTaskStatusSnapshot status) => new(status.RunId!.Value, status.TaskId!, _registry.GetDisplayName(status.TaskId!),
        status.State switch
        {
            SoloTaskRunState.Starting => SoloRunStatus.Starting,
            SoloTaskRunState.Stopping => SoloRunStatus.Stopping,
            _ => SoloRunStatus.Running
        }, GetStartedAt(status.RunId.Value));

    /// <summary>记录开始时间并通知状态变化；空闲状态由运行结束通知表达。</summary>
    private void OnStatusChanged(SoloTaskStatusSnapshot status)
    {
        if (!status.IsActive)
        {
            return;
        }

        if (status.State == SoloTaskRunState.Starting)
        {
            lock (_finished)
            {
                _started = (status.RunId!.Value, DateTimeOffset.Now);
            }
        }

        Changed?.Invoke(Read(status));
    }

    /// <summary>记录结果，只保留最近的若干次。</summary>
    private void OnCompleted(SoloTaskRunCompletedEventArgs args)
    {
        var run = new SoloRunDto(args.RunId, args.TaskId, _registry.GetDisplayName(args.TaskId), args.Result.Outcome switch
        {
            SoloTaskRunOutcome.Completed => SoloRunStatus.Completed,
            SoloTaskRunOutcome.Cancelled => SoloRunStatus.Cancelled,
            SoloTaskRunOutcome.Faulted => SoloRunStatus.Faulted,
            _ => SoloRunStatus.Rejected
        }, GetStartedAt(args.RunId), DateTimeOffset.Now, args.Result.ErrorMessage, args.Result.TaskResult is { } result
            ? new SoloTaskResultDto(result.Kind, result.Message, result.ReasonCode, JsonSerializer.SerializeToNode(result.Data, SoloTaskJson.Options))
            : null);
        lock (_finished)
        {
            _finished.AddFirst(run);
            if (_finished.Count > Capacity)
            {
                _finished.RemoveLast();
            }
        }

        Changed?.Invoke(run);
    }

    /// <summary>取得运行的开始时间；开始记录之前就在运行的任务为 null。</summary>
    private DateTimeOffset? GetStartedAt(Guid runId)
    {
        lock (_finished)
        {
            return _started is { } started && started.RunId == runId ? started.StartedAt : null;
        }
    }
}
