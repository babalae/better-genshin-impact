using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using Microsoft.Extensions.Logging;
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Events;

/// <summary>把现有服务的状态变化转换为对外事件。实例变化由实例管理服务发布。</summary>
public sealed class ExternalEventPublisher(
    ExternalEventHub events,
    GameRuntimeService runtimeService,
    IPuloniaTaskService tasks,
    SoloTaskExecutionService soloTasks,
    ActivityReader activityReader,
    ILogger<ExternalEventPublisher> logger)
{
    /// <summary>检查任务开始、结束和暂停的间隔；从界面启动的旧任务和暂停状态没有通知，统一用定时检查。</summary>
    private static readonly TimeSpan ActivityInterval = TimeSpan.FromSeconds(1);

    /// <summary>等待读取的计划运行 ID，依次处理以保证事件顺序。</summary>
    private readonly Channel<string> _changedRuns = Channel.CreateUnbounded<string>();

    /// <summary>开始发布事件，直到取消。</summary>
    public void Start(CancellationToken ct)
    {
        runtimeService.StartingChanged += (_, _) => PublishRuntime();
        runtimeService.Started += (_, _) => PublishRuntime();
        runtimeService.Stopped += (_, _) => PublishRuntime();
        tasks.RunChanged += (_, args) => _changedRuns.Writer.TryWrite(args.RunId);
        soloTasks.StatusChanged += (_, args) =>
        {
            if (args.Status.IsActive)
            {
                events.Publish("soloRun.changed", SoloRunDto.From(args.Status));
            }
        };
        soloTasks.RunCompleted += (_, args) => events.Publish("soloRun.changed", SoloRunDto.From(args));
        _ = PublishRunsAsync(ct);
        _ = PublishActivityAsync(ct);
    }

    /// <summary>发布截图器状态。</summary>
    private void PublishRuntime() => events.Publish("runtime.changed", RuntimeDto.From(runtimeService));

    /// <summary>依次读取并发布变化的计划运行。</summary>
    private Task PublishRunsAsync(CancellationToken ct) => RunAsync("计划运行", async () =>
    {
        var runId = await _changedRuns.Reader.ReadAsync(ct).ConfigureAwait(false);
        events.Publish("run.changed", RunDto.From(await tasks.GetRunAsync(runId, ct).ConfigureAwait(false)));
    }, ct);

    /// <summary>定时检查正在运行的任务，变化时发布。</summary>
    private Task PublishActivityAsync(CancellationToken ct)
    {
        ActivityDto? last = null;
        return RunAsync("任务状态", async () =>
        {
            await Task.Delay(ActivityInterval, ct).ConfigureAwait(false);
            var (current, _) = await activityReader.ReadAsync(ct).ConfigureAwait(false);
            if (current != last)
            {
                last = current;
                events.Publish("activity.changed", new { activity = current });
            }
        }, ct);
    }

    /// <summary>重复执行一个步骤直到取消；单次失败只写日志。</summary>
    private async Task RunAsync(string name, Func<Task> step, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await step().ConfigureAwait(false);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogDebug(exception, "发布{Name}事件失败", name);
            }
            catch (OperationCanceledException)
            {
                // 服务停止
            }
        }
    }
}
