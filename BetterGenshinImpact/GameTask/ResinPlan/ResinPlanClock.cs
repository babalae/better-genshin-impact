using System;
using BetterGenshinImpact.Helpers;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 体力计划使用的服务器时间。附加调试器时可以改成任意时间，用来测试不同活动期间的预览与运行。
/// 只影响体力计划，不替换全局 TimeProvider，避免把模拟时间写进运行记录、路线 CD 和缓存；不保存，重启后失效。
/// </summary>
public sealed class ResinPlanClock
{
    /// <summary>真实的服务器时间。</summary>
    private readonly IServerTimeProvider _serverTime;

    /// <summary>当前是否附加了调试器。</summary>
    private readonly Func<bool> _isDebuggerAttached;

    /// <summary>设置的模拟时间；为 null 时使用真实时间。</summary>
    private DateTime? _simulatedTime;

    /// <summary>创建时钟。</summary>
    /// <param name="serverTime">真实的服务器时间。</param>
    public ResinPlanClock(IServerTimeProvider serverTime) : this(serverTime, () => RuntimeHelper.IsDebuggerAttached)
    {
    }

    /// <summary>创建时钟，测试中可以指定是否附加了调试器。</summary>
    /// <param name="serverTime">真实的服务器时间。</param>
    /// <param name="isDebuggerAttached">当前是否附加了调试器。</param>
    internal ResinPlanClock(IServerTimeProvider serverTime, Func<bool> isDebuggerAttached)
    {
        _serverTime = serverTime;
        _isDebuggerAttached = isDebuggerAttached;
    }

    /// <summary>是否允许设置模拟时间；只在附加调试器时为 true。</summary>
    public bool CanSimulate => _isDebuggerAttached();

    /// <summary>生效中的模拟时间；未设置或调试器已分离时为 null。</summary>
    public DateTime? SimulatedTime
    {
        get => CanSimulate ? _simulatedTime : null;
        set => _simulatedTime = value;
    }

    /// <summary>当前服务器时间，不带时区；设置了模拟时间时为模拟时间。</summary>
    public DateTime Now => SimulatedTime ?? _serverTime.GetServerTimeNow().DateTime;
}
