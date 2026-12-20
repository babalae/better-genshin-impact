using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Win32;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>把 CLI 控制参数映射到本实例的 Pulonia 队列，运行状态和历史均由任务服务维护。</summary>
public sealed class PuloniaCliRunner(IPuloniaTaskService tasks, PuloniaTaskStore store, ILogger<PuloniaCliRunner> logger)
{
    /// <summary>列举计划不依赖应用宿主，保留存储层的顺序，只输出调用方需要的元数据。</summary>
    internal static async Task WritePlansAsync(PuloniaTaskStore store, string? outputPath)
    {
        var plans = await store.ListPlansAsync().ConfigureAwait(false);
        var json = JsonConvert.SerializeObject(new
        {
            plans = plans.Select(plan => new { id = plan.Id, name = plan.Name, revision = plan.Revision })
        });
        if (outputPath is null)
            ConsoleHelper.WriteCommandOutput(json);
        else
            AtomicFile.WriteAllText(outputPath, json);
    }

    /// <summary>只等待本次提交的运行。是否退出应用由启动进程决定，转发请求不能关闭接收方。</summary>
    public async Task<int> RunAsync(CommandLineOptions options, CancellationToken ct = default)
    {
        try
        {
            using var cancel = options.CancelEventName is { } name ? EventWaitHandle.OpenExisting(name) : null;
            // 预先发出的停止信号必须在入队之前消费，不能让第一个节点抢先开始。
            if (cancel?.WaitOne(0) == true)
            {
                WriteResult(options.ResultPath, options.PuloniaPlanId, "cancelled");
                return 130;
            }

            var runId = await tasks.EnqueueAsync(new PuloniaTaskRequest
            {
                PlanId = options.PuloniaPlanId!,
                Source = "cli",
                NoPowerAction = options.NoPowerAction
            }, ct).ConfigureAwait(false);

            if (options.ResultPath is not null)
            {
                var current = await tasks.GetRunAsync(runId).ConfigureAwait(false);
                if (PuloniaTaskRunClassifier.IsActive(current.Status))
                {
                    // 进度写入失败也必须继续监听取消、等待归档并尝试写入最终结果。
                    try { WriteSnapshot(options.ResultPath, current); }
                    catch (Exception ex) { logger.LogWarning(ex, "无法写入 Pulonia 初始运行状态"); }
                }
            }

            var run = await WaitAsync(runId, cancel, ct).ConfigureAwait(false);
            return WriteSnapshot(options.ResultPath, run);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Pulonia 命令行运行失败");
            return ReportFailure(options.ResultPath, options.PuloniaPlanId, ex);
        }
    }

    /// <summary>事件只唤醒一次等待，取消和完成都在调用链内等待，完成后撤销后台注册。</summary>
    private async Task<PuloniaTaskRunView> WaitAsync(string runId, EventWaitHandle? cancel, CancellationToken ct)
    {
        var completion = tasks.WaitForCompletionAsync(runId, ct);
        if (cancel is null)
            return await completion.ConfigureAwait(false);

        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(cancel, (_, _) => signal.TrySetResult(),
            null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            if (await Task.WhenAny(completion, signal.Task).ConfigureAwait(false) == signal.Task)
            {
                try { await tasks.RequestCancelAsync(runId).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "请求取消 Pulonia 运行 {RunId} 时发生异常，继续等待运行结束", runId);
                }
            }
            return await completion.ConfigureAwait(false);
        }
        finally { registration.Unregister(null); }
    }

    /// <summary>参数校验失败时尚无解析结果，只取计划 ID 和结果路径用于报告，不把非法 ID 用作文件名。</summary>
    internal static int ReportInvalidArguments(string[] args, Exception exception)
    {
        // 缺值的选项不能将相邻开关当作文件名。
        string? ValueAfter(string option)
        {
            var index = Array.FindIndex(args, arg => arg.Trim().Equals(option, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= args.Length) return null;
            var value = args[index + 1].Trim();
            return value.Length == 0 || value.StartsWith("--", StringComparison.Ordinal) ? null : value;
        }

        var path = args.Contains("--pulonia-run", StringComparer.OrdinalIgnoreCase) ? ValueAfter("--result") : null;
        return ReportFailure(path, ValueAfter("--pulonia-run"), exception);
    }

    /// <summary>启动、计划读取或提交失败时也生成终态；结果路径不可写时仍返回非零退出码。</summary>
    internal static int ReportFailure(string? path, string? planId, Exception exception)
    {
        Console.Error.WriteLine(exception.Message);
        try { WriteResult(path, planId, "failed", error: exception.Message); }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        return 1;
    }

    /// <summary>只公布已归档的历史路径，使用相对程序目录的路径，避免依赖调用方工作目录。</summary>
    private int WriteSnapshot(string? path, PuloniaTaskRunView run)
    {
        var (status, exitCode) = run.Status switch
        {
            PuloniaTaskRunStatus.Queued => ("queued", 0),
            PuloniaTaskRunStatus.Running or PuloniaTaskRunStatus.Cancelling => ("running", 0),
            PuloniaTaskRunStatus.Succeeded => ("completed", 0),
            PuloniaTaskRunStatus.Cancelled => ("cancelled", 130),
            _ => ("failed", 1)
        };
        var historyPath = run.IsHistorical
            ? Path.GetRelativePath(Global.StartUpPath, store.GetHistoryPath(run.PlanId, run.RunId))
            : null;
        WriteResult(path, run.PlanId, status, run, historyPath, status == "failed" ? run.Message : null);
        return exitCode;
    }

    /// <summary>同一节点重试只统计最后一次尝试。使用完整节点地址区分计划引用与重复轮次。</summary>
    private static void WriteResult(string? path, string? planId, string status, PuloniaTaskRunView? run = null,
        string? historyPath = null, string? error = null)
    {
        if (path is null) return;
        var nodes = run?.NodeResults.GroupBy(node => node.TaskAddress).Select(group => group.Last()).ToArray() ?? [];
        var failures = nodes.Where(node => node.Status is PuloniaTaskNodeStatus.Failed
            or PuloniaTaskNodeStatus.TimedOut or PuloniaTaskNodeStatus.NeedsAttention).ToArray();
        AtomicFile.WriteAllText(path, JsonConvert.SerializeObject(new
        {
            runId = run?.RunId,
            planId,
            status,
            historyPath,
            nodeSummary = new
            {
                total = nodes.Length,
                succeeded = nodes.Count(node => node.Status == PuloniaTaskNodeStatus.Succeeded),
                failed = failures.Length,
                skipped = nodes.Count(node => node.Status == PuloniaTaskNodeStatus.Skipped),
                cancelled = nodes.Count(node => node.Status == PuloniaTaskNodeStatus.Cancelled)
            },
            failedNodeId = failures.LastOrDefault()?.TaskAddress,
            error
        }));
    }
}
