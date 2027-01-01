using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.Logging;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 助手与账号的日志：把助手做的事写进对应账号的日志，用户在启动页能同时看到操作和游戏的反应；运行卡片显示其中最新的一条。
/// </summary>
/// <param name="logHub">全部进程的日志。</param>
/// <param name="isLocal">账号的游戏是否在本机；本机的日志由主程序产生，不带账号。</param>
/// <param name="logger">日志。</param>
public sealed class AgentGameLog(LogHub logHub, Func<string, bool> isLocal, ILogger<AgentGameLog> logger)
{
    /// <summary>一条日志中操作内容的最大长度。</summary>
    private const int MaxLength = 150;

    /// <summary>记录一次操作，写明实际做了什么。</summary>
    /// <param name="approval">将要执行的操作。</param>
    public void Write(AgentApproval approval)
    {
        // 键鼠动作本身就说明了在做什么，不用再写名称
        var details = string.Join("，", approval.Rows.Where(row => row.Name != AgentApprovalDescriber.AccountRowName)
            .Select(row => row.OldValue is { } oldValue ? $"{row.Name} {oldValue} → {row.NewValue}" : $"{row.Name} {row.NewValue}".Trim()));
        var text = details.Length == 0 ? approval.Title
            : approval.OperationId == AgentApprovalDescriber.PerformInputId ? details
            : $"{approval.Title}（{details}）";
        Write(approval.AccountId, text.Length > MaxLength ? text[..MaxLength] + "…" : text);
    }

    /// <summary>记录一次操作。</summary>
    /// <param name="accountId">针对的账号；与账号无关时为 null。</param>
    /// <param name="text">做了什么。</param>
    public void Write(string? accountId, string text)
    {
        using var scope = GetLogAccount(accountId) is { } account
            ? logger.BeginScope(new Dictionary<string, object> { [LogHubSink.AccountProperty] = account }) : null;
        logger.LogInformation("AI 助手：{Text}", text);
    }

    /// <summary>取得账号最新的一条日志。</summary>
    /// <param name="accountId">账号；不知道时为 null。</param>
    /// <param name="since">只要这个时间之后的。</param>
    public string? FindLatest(string? accountId, DateTimeOffset since)
        => logHub.FindLatest(GetLogAccount(accountId), since) is { } log ? $"{log.TimestampUtc.ToLocalTime():HH:mm:ss}  {log.Message}" : null;

    /// <summary>日志记在哪个账号下；主程序的为 null。</summary>
    private string? GetLogAccount(string? accountId) => accountId is null || isLocal(accountId) ? null : accountId;
}
