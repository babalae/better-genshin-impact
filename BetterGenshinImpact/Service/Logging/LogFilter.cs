using Serilog.Events;

namespace BetterGenshinImpact.Service.Logging;

/// <summary>
/// 订阅方要求的日志范围。
/// </summary>
/// <param name="MinimumLevel">最低日志级别。</param>
/// <param name="Account">只要这个账号的后台进程的日志；为 null 时包括全部日志。</param>
/// <param name="UserVisibleOnly">只要给用户看的日志，与遮罩上的日志范围相同。</param>
public sealed record LogFilter(LogEventLevel MinimumLevel, string? Account = null, bool UserVisibleOnly = false)
{
    /// <summary>
    /// 日志是否在范围内。
    /// </summary>
    /// <param name="logEvent">日志。</param>
    public bool Matches(ExternalLogEvent logEvent)
        => logEvent.LevelValue >= MinimumLevel && (Account is null || logEvent.Account == Account)
           && (!UserVisibleOnly || logEvent.IsUserVisible);
}
