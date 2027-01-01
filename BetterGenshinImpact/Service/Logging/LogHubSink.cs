using BetterGenshinImpact.GameTask.QuestVoice.Features.Diagnostics;
using BetterGenshinImpact.Service.Instance;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using System.IO;

namespace BetterGenshinImpact.Service.Logging;

/// <summary>
/// 将现有 Serilog 事件转交给非阻塞的日志分发器。
/// </summary>
/// <param name="logHub">日志分发器。</param>
/// <param name="accountId">当前后台进程所属的账号；主程序为 null。</param>
/// <param name="processIdentity">当前进程标识，与日志文件中的一致。</param>
public sealed class LogHubSink(LogHub logHub, string? accountId, string processIdentity) : ILogEventSink
{
    /// <summary>日志附带的账号：主程序替后台进程中的账号写的日志，记到那个账号下。</summary>
    public const string AccountProperty = "LogAccount";

    /// <summary>正文的格式与遮罩相同：文字参数不加引号。</summary>
    private static readonly MessageTemplateTextFormatter MessageFormatter = new("{Message:lj}");

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        var source = logEvent.Properties.TryGetValue("SourceContext", out var sourceValue)
                     && sourceValue is ScalarValue { Value: string sourceContext }
            ? sourceContext
            : null;

        var account = logEvent.Properties.TryGetValue(AccountProperty, out var accountValue) && accountValue is ScalarValue { Value: string text }
            ? text
            : accountId;

        using var message = new StringWriter();
        MessageFormatter.Format(logEvent, message);

        logHub.Publish(new InstanceLogEntry(
            logEvent.Timestamp.ToUniversalTime(),
            logEvent.Level,
            source,
            message.ToString(),
            logEvent.Exception?.ToString(),
            processIdentity,
            QuestVoiceLog.IsOverlayVisible(logEvent)), account);
    }
}
