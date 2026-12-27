using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Patching;

/// <summary>
/// 延后输出的日志。补丁插件加载时日志还没有创建，先把写入操作存在内存里，
/// <see cref="Attach"/> 之后按原顺序补写，再转为直接输出。
/// </summary>
internal sealed class DeferredLoggerFactory
{
    /// <summary>
    /// 保护 <see cref="_pending"/> 和 <see cref="_target"/>。
    /// </summary>
    private readonly object _lock = new();

    /// <summary>
    /// 等待补写的日志。
    /// </summary>
    private readonly List<Action<ILoggerFactory>> _pending = [];

    /// <summary>
    /// 实际的日志，创建之前为 null。
    /// </summary>
    private ILoggerFactory? _target;

    /// <summary>
    /// 创建指定类别的日志，可以在 <see cref="Attach"/> 之前使用。
    /// </summary>
    /// <param name="category">日志类别。</param>
    public ILogger CreateLogger(string category) => new DeferredLogger(this, category);

    /// <summary>
    /// 日志创建后调用：补写已有内容，之后直接输出。
    /// </summary>
    /// <param name="target">实际的日志。</param>
    public void Attach(ILoggerFactory target)
    {
        lock (_lock)
        {
            foreach (var write in _pending)
            {
                write(target);
            }

            _pending.Clear();
            _target = target;
        }
    }

    /// <summary>
    /// 日志已经创建时返回它；否则登记写入操作并返回 null。
    /// </summary>
    private ILoggerFactory? GetTargetOrDefer(Action<ILoggerFactory> write)
    {
        lock (_lock)
        {
            if (_target is null)
            {
                _pending.Add(write);
            }

            return _target;
        }
    }

    /// <summary>
    /// 单个类别的日志。
    /// </summary>
    /// <param name="owner">所属的日志工厂。</param>
    /// <param name="category">日志类别。</param>
    private sealed class DeferredLogger(DeferredLoggerFactory owner, string category) : ILogger
    {
        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            void Write(ILoggerFactory target) => target.CreateLogger(category).Log(logLevel, eventId, state, exception, formatter);

            if (owner.GetTargetOrDefer(Write) is { } target)
            {
                Write(target);
            }
        }
    }
}
