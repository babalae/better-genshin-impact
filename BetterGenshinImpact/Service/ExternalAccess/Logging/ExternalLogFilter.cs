using Serilog.Events;

namespace BetterGenshinImpact.Service.ExternalAccess.Logging;

/// <summary>
/// 客户端要求的日志范围。
/// </summary>
/// <param name="MinimumLevel">最低日志级别。</param>
/// <param name="InstanceId">只要这个实例的日志；为 null 时包括全部实例。</param>
public sealed record ExternalLogFilter(LogEventLevel MinimumLevel, string? InstanceId = null)
{
    /// <summary>
    /// 日志是否在范围内。
    /// </summary>
    /// <param name="logEvent">日志。</param>
    public bool Matches(ExternalLogEvent logEvent)
        => logEvent.LevelValue >= MinimumLevel && (InstanceId is null || logEvent.InstanceId == InstanceId);
}
