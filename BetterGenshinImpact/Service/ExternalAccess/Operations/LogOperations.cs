using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Logging;
using System.Threading.Tasks;
using System.Threading;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>查询日志的参数。</summary>
/// <param name="MinimumLevel">最低级别。</param>
/// <param name="Limit">最多返回的条数。</param>
/// <param name="Account">账号的名称、UID 或 ID。</param>
public sealed record ListLogsRequest(
    [property: Description("最低级别：Debug、Information、Warning、Error，默认 Information")] string? MinimumLevel = null,
    [property: Description("最多返回最近多少条，默认 200；主程序和每个后台进程各保留 1000 条")] int Limit = 200,
    [property: Description("账号的名称、UID 或 ID，只返回它在桌面分身或网页版云原神中产生的日志；不填则返回全部")] string? Account = null);

/// <summary>主程序和全部后台进程的日志。</summary>
public sealed class LogOperations(LogHub logs, ExternalAccountFinder accounts) : IExternalOperations
{
    /// <summary>查询最近的日志。</summary>
    [ExternalOperation("logs.list", ExternalEffect.Read, "查询 BetterGI 最近的日志，按时间从旧到新，包括桌面分身和网页版云原神中产生的", Permission = ExternalPermission.Software)]
    public async Task<IReadOnlyList<ExternalLogEvent>> ListAsync(ListLogsRequest request, CancellationToken ct)
    {
        if (!ExternalLogWebSocketHandler.TryParseMinimumLevel(request.MinimumLevel, out var minimumLevel))
        {
            throw new ArgumentException("minimumLevel 不是有效的日志级别。");
        }

        var accountId = await accounts.FindFilterAsync(request.Account, ct).ConfigureAwait(false);
        return logs.GetRecent(new LogFilter(minimumLevel, accountId)).TakeLast(request.Limit).ToArray();
    }
}
