using System;
using System.Collections.Immutable;
using System.Threading.Channels;

namespace BetterGenshinImpact.Service.ExternalAccess.Events;

/// <summary>一条对外事件。</summary>
/// <param name="Type">事件类型，例如 <c>run.changed</c>。</param>
/// <param name="Time">发生时间。</param>
/// <param name="Account">与事件有关的账号 ID；与账号无关时为 null。</param>
/// <param name="Data">事件内容。</param>
public sealed record ExternalEvent(string Type, DateTimeOffset Time, string? Account, object? Data);

/// <summary>对外事件中心：把事件分发给全部订阅方，与传输方式无关。没有订阅方时事件直接丢弃。</summary>
public sealed class ExternalEventHub
{
    /// <summary>每个订阅方最多积压的事件数；处理过慢时丢弃最旧的事件。</summary>
    private const int QueueCapacity = 256;

    /// <summary>当前订阅方。</summary>
    private ImmutableList<Subscription> _subscriptions = [];

    /// <summary>发布一条事件，不等待订阅方处理。</summary>
    /// <param name="type">事件类型。</param>
    /// <param name="data">事件内容。</param>
    /// <param name="accountId">与事件有关的账号；与账号无关时为 null。</param>
    public void Publish(string type, object? data, string? accountId = null)
    {
        var item = new ExternalEvent(type, DateTimeOffset.Now, accountId, data);
        foreach (var subscription in _subscriptions)
        {
            subscription.Queue.Writer.TryWrite(item);
        }
    }

    /// <summary>订阅此后发生的事件，释放返回值时取消订阅。</summary>
    public Subscription Subscribe()
    {
        var subscription = new Subscription(this);
        ImmutableInterlocked.Update(ref _subscriptions, list => list.Add(subscription));
        return subscription;
    }

    /// <summary>一个订阅方的事件队列。</summary>
    /// <param name="hub">所属的事件中心。</param>
    public sealed class Subscription(ExternalEventHub hub) : IDisposable
    {
        /// <summary>等待处理的事件。</summary>
        internal Channel<ExternalEvent> Queue { get; } = Channel.CreateBounded<ExternalEvent>(
            new BoundedChannelOptions(QueueCapacity) { FullMode = BoundedChannelFullMode.DropOldest });

        /// <summary>读取事件。</summary>
        public ChannelReader<ExternalEvent> Reader => Queue.Reader;

        /// <inheritdoc />
        public void Dispose() => ImmutableInterlocked.Update(ref hub._subscriptions, list => list.Remove(this));
    }
}
