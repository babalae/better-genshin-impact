using BetterGenshinImpact.Service.Instance;
using Serilog.Events;
using System;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Service.Logging;

/// <summary>
/// 一条结构化日志，在软件内分发，也原样通过 WebSocket 对外传输；类名和字段是对外接口的一部分，不要随意改名。
/// </summary>
public sealed class ExternalLogEvent
{
    /// <summary>
    /// 消息类型。
    /// </summary>
    public string Type { get; init; } = "log";

    /// <summary>
    /// 进程内单调递增的日志序号。
    /// </summary>
    public required long Sequence { get; init; }

    /// <summary>
    /// 日志产生的 UTC 时间。
    /// </summary>
    public required DateTimeOffset TimestampUtc { get; init; }

    /// <summary>
    /// 日志级别名称。
    /// </summary>
    public required string Level { get; init; }

    /// <summary>
    /// 日志来源上下文。
    /// </summary>
    public string? Source { get; init; }

    /// <summary>
    /// 已渲染的日志正文。
    /// </summary>
    public required string Message { get; init; }

    /// <summary>
    /// 异常详情；没有异常时为空。
    /// </summary>
    public string? Exception { get; init; }

    /// <summary>
    /// 在哪个账号的桌面分身或网页版云原神中产生；主程序自己的日志为空。
    /// </summary>
    public string? Account { get; init; }

    /// <summary>
    /// 产生该日志的 BetterGI 进程标识，与日志文件中的一致。
    /// </summary>
    public required string Instance { get; init; }

    /// <summary>
    /// 用于服务端过滤的 Serilog 日志级别，不写入外部 JSON；不能标记为 required，否则序列化时会抛出异常。
    /// </summary>
    [JsonIgnore]
    public LogEventLevel LevelValue { get; init; }

    /// <summary>
    /// 是否给用户看，见 <see cref="InstanceLogEntry.IsUserVisible"/>；不写入外部 JSON。
    /// </summary>
    [JsonIgnore]
    public bool IsUserVisible { get; init; }
}
