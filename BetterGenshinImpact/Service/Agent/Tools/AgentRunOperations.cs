using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent.Tools;

/// <summary>等待运行结束的参数。</summary>
/// <param name="RunId">运行 ID。</param>
/// <param name="TimeoutMinutes">最长等待时间。</param>
/// <param name="Account">独立任务所属的账号。</param>
public sealed record WaitRunRequest(
    [property: Description("运行 ID，由启动任务的工具返回，或取自 runs_list、solo_runs_list")] string RunId,
    [property: Description("最多等待多少分钟，默认 60，上限 720")] int TimeoutMinutes = 60,
    [property: Description("独立任务在哪个账号上运行，填写它的名称、UID 或 ID；不填则为用户当前查看的账号。计划运行不需要填写")] string? Account = null);

/// <summary>等待任务结束的操作，只供助手使用，等待期间不消耗模型用量。</summary>
/// <param name="operations">对外操作，用来查询运行状态。</param>
public sealed class AgentRunOperations(IExternalOperationInvoker operations)
{
    /// <summary>最长等待时间，单位分钟。</summary>
    private const int MaxTimeoutMinutes = 720;

    /// <summary>查询间隔。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>等待一次运行结束。</summary>
    [ExternalOperation("runs.wait", ExternalAccessLevel.Read, "等待一次任务运行结束并返回结果，计划运行和独立任务都可以；只在用户要求等到跑完时使用")]
    public async Task<object?> WaitAsync(WaitRunRequest request, CancellationToken ct)
    {
        // 独立任务的运行 ID 是 GUID，计划运行的不是
        var isSoloRun = Guid.TryParseExact(request.RunId, "D", out _);
        var (operationId, arguments) = (isSoloRun ? "soloRuns.get" : "runs.get", new JsonObject { ["runId"] = request.RunId });
        if (isSoloRun)
        {
            arguments[ExternalOperationDispatcher.AccountArgument] = request.Account;
        }

        var timeout = TimeSpan.FromMinutes(Math.Clamp(request.TimeoutMinutes, 1, MaxTimeoutMinutes));
        var startedAt = Stopwatch.GetTimestamp();
        while (true)
        {
            var run = await operations.InvokeAsync(operationId, arguments, ct).ConfigureAwait(false);
            if (!IsActive(run) || Stopwatch.GetElapsedTime(startedAt) >= timeout)
            {
                return run;
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>运行是否还没有结束。</summary>
    private static bool IsActive(object? run) => run switch
    {
        RunDto plan => PuloniaTaskRunClassifier.IsActive(plan.Status),
        SoloRunDto solo => solo.Status is SoloRunStatus.Starting or SoloRunStatus.Running or SoloRunStatus.Stopping,
        _ => false
    };
}
