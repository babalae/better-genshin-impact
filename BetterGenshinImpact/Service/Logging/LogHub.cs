using BetterGenshinImpact.Service.Instance;
using Serilog.Events;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace BetterGenshinImpact.Service.Logging;

/// <summary>
/// 保存有限历史日志，并向多个订阅方（启动页的日志、WebSocket 客户端）分发实时日志。
/// 后台进程的日志由它们转发过来，因此主程序中有全部进程的日志。
/// </summary>
public sealed class LogHub
{
    /// <summary>
    /// 每个进程保留的历史日志数量，新的订阅方先收到这些。
    /// </summary>
    internal const int ReplayCapacity = 1000;

    /// <summary>
    /// 保护历史日志和订阅集合。
    /// </summary>
    private readonly object _locker = new();

    /// <summary>
    /// 各进程最近产生的日志，键为账号 ID，主程序为空文字。分开保留，避免一个进程的大量日志挤掉其他进程的。
    /// </summary>
    private readonly Dictionary<string, Queue<ExternalLogEvent>> _replayBuffers = new();

    /// <summary>
    /// 当前活动的订阅。
    /// </summary>
    private readonly Dictionary<Guid, LogSubscription> _subscriptions = new();

    /// <summary>
    /// 进程内日志序号。
    /// </summary>
    private long _sequence;

    /// <summary>
    /// 将日志写入回放缓冲并非阻塞地投递给所有订阅方。
    /// </summary>
    /// <param name="entry">日志内容。</param>
    /// <param name="accountId">产生日志的后台进程所属的账号；主程序为 null。</param>
    public void Publish(InstanceLogEntry entry, string? accountId)
    {
        var bufferKey = accountId ?? string.Empty;
        var logEvent = new ExternalLogEvent
        {
            Sequence = Interlocked.Increment(ref _sequence),
            TimestampUtc = entry.TimestampUtc,
            Level = entry.Level.ToString(),
            LevelValue = entry.Level,
            Source = entry.Source,
            Message = entry.Message,
            Exception = entry.Exception,
            Account = accountId,
            Instance = entry.Process,
            IsUserVisible = entry.IsUserVisible
        };

        lock (_locker)
        {
            if (!_replayBuffers.TryGetValue(bufferKey, out var buffer))
            {
                _replayBuffers.Add(bufferKey, buffer = new Queue<ExternalLogEvent>());
            }

            buffer.Enqueue(logEvent);
            while (buffer.Count > ReplayCapacity)
            {
                buffer.Dequeue();
            }

            foreach (var subscription in _subscriptions.Values)
            {
                if (subscription.Filter.Matches(logEvent))
                {
                    subscription.TryPublish(logEvent);
                }
            }
        }
    }

    /// <summary>
    /// 建立订阅，并在同一临界区内取得历史快照，避免遗漏边界日志。
    /// </summary>
    /// <param name="filter">要求的范围。</param>
    /// <returns>包含历史快照的实时日志订阅。</returns>
    public LogSubscription Subscribe(LogFilter filter)
    {
        lock (_locker)
        {
            var id = Guid.NewGuid();
            var subscription = new LogSubscription(id, filter, ReadReplay(filter));
            _subscriptions.Add(id, subscription);
            return subscription;
        }
    }

    /// <summary>
    /// 取得最近的日志，按时间从旧到新。
    /// </summary>
    /// <param name="filter">要求的范围。</param>
    public IReadOnlyList<ExternalLogEvent> GetRecent(LogFilter filter)
    {
        lock (_locker)
        {
            return ReadReplay(filter);
        }
    }

    /// <summary>
    /// 取得一个进程最新的一条给用户看的日志，不含调试信息。
    /// </summary>
    /// <param name="accountId">后台进程所属的账号；主程序为 null。</param>
    /// <param name="since">只要这个时间之后的。</param>
    public ExternalLogEvent? FindLatest(string? accountId, DateTimeOffset since)
    {
        lock (_locker)
        {
            return _replayBuffers.GetValueOrDefault(accountId ?? string.Empty)?.Reverse().TakeWhile(item => item.TimestampUtc >= since)
                .FirstOrDefault(item => item is { IsUserVisible: true, LevelValue: >= LogEventLevel.Information });
        }
    }

    /// <summary>
    /// 合并各进程的历史日志，按时间从旧到新。后台进程的日志稍后才到，不能按序号排列。调用方必须持有锁。
    /// </summary>
    /// <param name="filter">要求的范围。</param>
    private ExternalLogEvent[] ReadReplay(LogFilter filter)
        => _replayBuffers.Values.SelectMany(buffer => buffer).Where(filter.Matches)
            .OrderBy(item => item.TimestampUtc).ThenBy(item => item.Sequence).ToArray();

    /// <summary>
    /// 移除并完成指定订阅。
    /// </summary>
    /// <param name="subscriptionId">订阅唯一标识。</param>
    public void Unsubscribe(Guid subscriptionId)
    {
        LogSubscription? subscription;
        lock (_locker)
        {
            if (!_subscriptions.Remove(subscriptionId, out subscription))
            {
                return;
            }
        }

        subscription.Complete();
    }
}
