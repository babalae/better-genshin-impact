using Serilog.Events;
using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.Service.Instance;

/// <summary>一条日志，由子实例转发给主实例。</summary>
/// <param name="TimestampUtc">日志 UTC 时间。</param>
/// <param name="Level">日志级别。</param>
/// <param name="Source">日志来源。</param>
/// <param name="Message">已渲染的日志正文。</param>
/// <param name="Exception">异常详情。</param>
/// <param name="Process">产生日志的 BetterGI 进程标识，与日志文件中的一致。</param>
/// <param name="IsUserVisible">是否给用户看，与遮罩上的日志范围相同；自动配音的诊断日志等只写入文件。</param>
public sealed record InstanceLogEntry(DateTimeOffset TimestampUtc, LogEventLevel Level, string? Source, string Message, string? Exception,
    string Process, bool IsUserVisible);

/// <summary>子实例一次转发的若干条日志。</summary>
/// <param name="Entries">日志，按时间从旧到新。</param>
public sealed record InstanceLogBatch(IReadOnlyList<InstanceLogEntry> Entries);
