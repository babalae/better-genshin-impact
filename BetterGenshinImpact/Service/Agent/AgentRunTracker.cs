using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>运行卡片：找出助手启动的运行，持续更新进度直到结束。</summary>
/// <param name="getOperations">取得执行对外操作的入口。</param>
/// <param name="gameLog">账号的日志。</param>
public sealed class AgentRunTracker(Func<ExternalOperationDispatcher> getOperations, AgentGameLog gameLog)
{
    /// <summary>启动独立任务的操作。</summary>
    private const string StartSoloRunId = "soloRuns.start";

    /// <summary>启动运行的操作。</summary>
    private static readonly HashSet<string> StartOperations = ["runs.start", "quickRun.start", "scripts.run", StartSoloRunId];

    /// <summary>查询间隔。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>这个操作是否会启动运行。</summary>
    /// <param name="operationId">操作 ID。</param>
    public static bool IsStart(string operationId) => StartOperations.Contains(operationId);

    /// <summary>从启动操作的结果中取出各次运行；一个计划为几个账号运行时有多次。</summary>
    /// <param name="approval">已完成的操作。</param>
    /// <param name="result">操作的结果。</param>
    public static IReadOnlyList<AgentRun> ReadRuns(AgentApproval approval, string result)
    {
        if (!IsStart(approval.OperationId))
        {
            return [];
        }

        try
        {
            var root = JsonNode.Parse(result) as JsonObject;
            IEnumerable<JsonNode?> runs = root?["runs"] as JsonArray is { } items ? items : [root];
            return runs.Where(run => run?["runId"] is not null).Select(run => new AgentRun
            {
                RunId = run!["runId"]!.ToString(),
                AccountId = run["accountId"]?.ToString() ?? approval.AccountId,
                IsSolo = approval.OperationId == StartSoloRunId,
                Title = run["taskName"]?.ToString() ?? approval.Title
            }).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>每秒更新一次卡片，直到运行结束。在界面线程调用。</summary>
    /// <param name="run">运行。</param>
    /// <param name="ct">不再显示这个对话时取消。</param>
    public async Task FollowAsync(AgentRun run, CancellationToken ct)
    {
        run.AccountName ??= await FindAccountNameAsync(run.AccountId, ct);
        while (true)
        {
            try
            {
                Update(run, await InvokeAsync(run, run.IsSolo ? "soloRuns.get" : "runs.get", ct));
            }
            catch (ExternalAccessException exception) when (exception.Code is ExternalErrorCodes.NotFound or ExternalErrorCodes.RuntimeNotRunning)
            {
                // 独立任务的结果只保存在执行它的进程中，游戏关闭或软件重启后就查不到了
                (run.State, run.Detail) = (AgentRunState.Unknown, "游戏已关闭或软件重启过，查不到结果。");
            }
            catch (ExternalAccessException)
            {
                // 其他错误多半是暂时的，下次再查
            }

            if (!run.IsActive)
            {
                run.Log = null;
                return;
            }

            run.Log = gameLog.FindLatest(run.AccountId, run.CreatedAt) ?? run.Log;
            await Task.Delay(PollInterval, ct);
        }
    }

    /// <summary>停止一次运行，不等待它退出。</summary>
    /// <param name="run">运行。</param>
    public async Task StopAsync(AgentRun run)
    {
        try
        {
            await InvokeAsync(run, run.IsSolo ? "soloRuns.stop" : "runs.cancel", CancellationToken.None);
        }
        catch (ExternalAccessException exception)
        {
            // 恰好已经结束时，卡片随后会显示结果
            run.Detail = exception.Message;
        }
    }

    /// <summary>执行针对这次运行的操作。</summary>
    private Task<object?> InvokeAsync(AgentRun run, string operationId, CancellationToken ct)
    {
        var arguments = new JsonObject { ["runId"] = run.RunId };
        if (run.IsSolo)
        {
            arguments[ExternalOperationDispatcher.AccountArgument] = run.AccountId;
        }

        return Task.Run(() => getOperations().InvokeAsync(operationId, arguments, ct), ct);
    }

    /// <summary>账号名称；只有一个账号，或查不到时为 null。</summary>
    private async Task<string?> FindAccountNameAsync(string? accountId, CancellationToken ct)
    {
        try
        {
            var result = await Task.Run(() => getOperations().InvokeAsync("accounts.list", new JsonObject(), ct), ct);
            return JsonSerializer.SerializeToNode(result, ExternalAccessJson.WriteOptions) is JsonArray { Count: > 1 } accounts
                ? (string?)accounts.FirstOrDefault(account => (string?)account?["id"] == accountId)?["name"] : null;
        }
        catch (ExternalAccessException)
        {
            return null;
        }
    }

    /// <summary>把查询结果写到卡片上。</summary>
    private static void Update(AgentRun run, object? result)
    {
        switch (result)
        {
            case RunDto plan:
                run.Title = plan.PlanName;
                run.State = plan.Status switch
                {
                    PuloniaTaskRunStatus.Queued => AgentRunState.Waiting,
                    PuloniaTaskRunStatus.Running => AgentRunState.Running,
                    PuloniaTaskRunStatus.Cancelling => AgentRunState.Stopping,
                    PuloniaTaskRunStatus.Succeeded => AgentRunState.Completed,
                    PuloniaTaskRunStatus.Failed or PuloniaTaskRunStatus.Interrupted or PuloniaTaskRunStatus.NeedsAttention => AgentRunState.Failed,
                    _ => AgentRunState.Stopped
                };
                run.Detail = run.IsActive ? DescribeProgress(plan) : run.State == AgentRunState.Failed ? plan.Message : string.Empty;
                break;
            case SoloRunDto solo:
                run.Title = solo.TaskName;
                run.State = solo.Status switch
                {
                    SoloRunStatus.Starting => AgentRunState.Waiting,
                    SoloRunStatus.Running => AgentRunState.Running,
                    SoloRunStatus.Stopping => AgentRunState.Stopping,
                    SoloRunStatus.Completed when solo.Result?.Kind != SoloTaskResultKind.Failed => AgentRunState.Completed,
                    SoloRunStatus.Cancelled => AgentRunState.Stopped,
                    _ => AgentRunState.Failed
                };
                run.Detail = run.IsActive ? string.Empty : solo.Message ?? solo.Result?.Message ?? string.Empty;
                break;
        }
    }

    /// <summary>正在执行的任务；还没有开始时为等待的原因。</summary>
    private static string DescribeProgress(RunDto plan) => plan.Progress switch
    {
        { TaskName: { } name, Total: > 1 } progress => $"第 {progress.Index}/{progress.Total} 个：{name}",
        { TaskName: { } name } => name == plan.PlanName ? string.Empty : name,
        _ => plan.Message
    };
}
