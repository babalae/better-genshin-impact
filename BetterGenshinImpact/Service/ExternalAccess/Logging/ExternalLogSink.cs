using BetterGenshinImpact.Service.Instance;
using Serilog.Core;
using Serilog.Events;

namespace BetterGenshinImpact.Service.ExternalAccess.Logging;

/// <summary>
/// 将现有 Serilog 事件转交给非阻塞外部日志分发器。
/// </summary>
/// <param name="logHub">日志分发器。</param>
/// <param name="accountId">当前后台进程所属的账号；主程序为 null。</param>
/// <param name="processIdentity">当前进程标识，与日志文件中的一致。</param>
public sealed class ExternalLogSink(ExternalLogHub logHub, string? accountId, string processIdentity) : ILogEventSink
{
    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        var source = logEvent.Properties.TryGetValue("SourceContext", out var sourceValue)
                     && sourceValue is ScalarValue { Value: string sourceContext }
            ? sourceContext
            : null;

        logHub.Publish(new InstanceLogEntry(
            logEvent.Timestamp.ToUniversalTime(),
            logEvent.Level,
            source,
            logEvent.RenderMessage(),
            logEvent.Exception?.ToString(),
            processIdentity), accountId);
    }
}
