using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.Instance;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Logging;

/// <summary>
/// 把子实例的日志汇总到主实例。子实例分批转发，主实例收到后与自己的日志一起提供。
/// 转发失败时不写日志，否则失败的记录又会被转发。
/// </summary>
public sealed class ExternalLogForwarder(ExternalLogHub logHub, InstanceService instanceService)
{
    /// <summary>两批之间的间隔，用于合并短时间内的多条日志。</summary>
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>没有连接主实例时重试的间隔。</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    /// <summary>每批最多转发的条数。</summary>
    internal const int BatchSize = 50;

    /// <summary>每段文字最多转发的字数，与 <see cref="BatchSize"/> 一起保证不超过实例通信 1 MB 的限制。</summary>
    internal const int MaxTextLength = 3000;

    /// <summary>主实例开始接收子实例的日志。</summary>
    public void Receive() => instanceService.LogsReceived += (endpoint, entries) =>
    {
        var instanceId = ExternalInstanceIdentity.From(endpoint).Id;
        foreach (var entry in entries)
        {
            logHub.Publish(entry, instanceId);
        }
    };

    /// <summary>子实例持续转发日志，直到取消。</summary>
    /// <param name="ct">取消令牌。</param>
    public async Task ForwardAsync(CancellationToken ct)
    {
        var subscription = logHub.Subscribe(new ExternalLogFilter(LogEventLevel.Debug));
        try
        {
            // 1. 开始之前的日志，包括启动过程
            foreach (var batch in subscription.Snapshot.Chunk(BatchSize))
            {
                await SendAsync(batch, ct).ConfigureAwait(false);
            }

            // 2. 之后的日志；转发过慢时订阅自动丢弃最旧的
            while (true)
            {
                await SendAsync(await subscription.ReadBatchAsync(BatchSize, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                await Task.Delay(BatchInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 软件退出
        }
        finally
        {
            logHub.Unsubscribe(subscription.Id);
        }
    }

    /// <summary>转发一批日志；没有连接主实例时等待，已连接但失败时放弃这一批。</summary>
    private async Task SendAsync(IReadOnlyList<ExternalLogEvent> logs, CancellationToken ct)
    {
        while (!instanceService.IsConnectedToRoot)
        {
            await Task.Delay(RetryInterval, ct).ConfigureAwait(false);
        }

        try
        {
            await instanceService.ForwardLogsAsync(new InstanceLogBatch(logs.Select(log => new InstanceLogEntry(log.TimestampUtc, log.LevelValue,
                log.Source, Truncate(log.Message)!, Truncate(log.Exception), log.Instance)).ToArray()), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // 主实例正在退出或连接刚刚断开，下一批会等待重新连接
        }
    }

    /// <summary>截断过长的文字，完整内容仍在日志文件中。</summary>
    private static string? Truncate(string? text) => text is { Length: > MaxTextLength } ? text[..MaxTextLength] + "……（完整内容见日志文件）" : text;
}
