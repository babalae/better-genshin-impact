using BetterGenshinImpact.GameTask.SoloTask.Execution;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.SmallDisplay;

/// <summary>记录已进入执行体的任务，由网络发送器读取最新状态。</summary>
public sealed class SmallDisplayActivity
{
    /// <summary>保护任务栈及独立任务版本。</summary>
    private readonly object _gate = new();

    /// <summary>保留尚未结束的执行作用域，嵌套任务结束后恢复外层任务。</summary>
    private readonly List<SmallDisplayWork> _scopes = [];

    /// <summary>合并不需要逐条排队的状态信号。</summary>
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>独立任务最近一次有效运行状态。</summary>
    private SmallDisplayWork? _solo;

    /// <summary>独立任务事件的单调版本。</summary>
    private long _soloVersion = -1;

    /// <summary>独立任务的运行标识。</summary>
    private Guid? _soloRun;

    /// <summary>自动拾取等没有持续执行体的实时动作。</summary>
    private SmallDisplayWork? _moment;

    /// <summary>实时动作的屏幕展示时长，足够播放短动画。</summary>
    private static readonly TimeSpan MomentLength = TimeSpan.FromMilliseconds(1250);

    /// <summary>最近一次实际触发实时动作的单调时刻。</summary>
    private long _momentAt;

    /// <summary>开始一个具体的执行作用域，结束或异常退出时均由调用方释放。</summary>
    public IDisposable Begin(string? taskId, string title, string? source = null, string? category = null,
        string? resourcePath = null)
    {
        var work = CreateWork(taskId, title, source, category, resourcePath);
        lock (_gate)
        {
            _moment = null;
            _scopes.Add(work);
            Signal();
        }
        return new ActivityScope(this, work);
    }

    /// <summary>供原有直接构造的任务从进程容器发布执行状态。</summary>
    internal static IDisposable? Show(string? taskId, string title, string? source = null, string? category = null,
        string? resourcePath = null)
        => App.GetService<SmallDisplayActivity>()?.Begin(taskId, title, source, category, resourcePath);

    /// <summary>真实输入或识别事件发生后短暂显示动作，不抢占独立任务或调度器项目。</summary>
    internal static void Observe(string actionId, string title) =>
        App.GetService<SmallDisplayActivity>()?.SetMoment(actionId, title);

    /// <summary>连续触发同一实时动作时延长当前画面，不反复重开动画或唤醒发送器。</summary>
    private void SetMoment(string actionId, string title)
    {
        lock (_gate)
        {
            if (_scopes.Count > 0 || _solo is not null) return;
            var wasVisible = _moment is not null && Stopwatch.GetElapsedTime(_momentAt) < MomentLength;
            _momentAt = Stopwatch.GetTimestamp();
            if (wasVisible && _moment!.ActionId == actionId) return;
            _moment = new SmallDisplayWork(actionId, title, "实时任务", _momentAt);
            Signal();
        }
    }

    /// <summary>独立任务只有进入 Running 才显示；停止请求后等待实际结束。</summary>
    internal void UpdateSolo(SoloTaskStatusSnapshot status, string? title)
    {
        lock (_gate)
        {
            if (status.Version <= _soloVersion) return;
            _soloVersion = status.Version;
            if (status.State == SoloTaskRunState.Running && status.RunId != _soloRun && title is not null)
            {
                _solo = CreateWork(status.TaskId, title, "独立任务");
                _soloRun = status.RunId;
                _moment = null;
            }
            else if (status.State == SoloTaskRunState.Idle || status.RunId != _soloRun)
            {
                _solo = null;
                _soloRun = null;
            }
            Signal();
        }
    }

    /// <summary>读取当前最内层任务；并发独立任务以最近一次进入执行体的状态为准。</summary>
    internal SmallDisplayWork? Snapshot()
    {
        lock (_gate)
        {
            var scope = _scopes.Count > 0 ? _scopes[^1] : null;
            var work = scope is null || (_solo is not null && _solo.StartedAt > scope.StartedAt) ? _solo : scope;
            if (work is not null) return work;
            if (_moment is not null && Stopwatch.GetElapsedTime(_momentAt) >= MomentLength)
                _moment = null;
            return _moment;
        }
    }

    /// <summary>配对、暂停或任务变化时提前唤醒下一次发送。</summary>
    internal void Signal()
    {
        lock (_gate)
        {
            if (_wake.CurrentCount == 0) _wake.Release();
        }
    }

    /// <summary>等待任务变化或下一次时钟与状态心跳。</summary>
    internal Task<bool> WaitAsync(TimeSpan interval, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_moment is not null)
            {
                var remaining = MomentLength - Stopwatch.GetElapsedTime(_momentAt);
                if (remaining <= TimeSpan.Zero)
                {
                    _moment = null;
                    return Task.FromResult(true);
                }
                if (remaining < interval) interval = remaining;
            }
            return _wake.WaitAsync(interval, ct);
        }
    }

    /// <summary>统一解析动作标识并记录单调运行时间。</summary>
    private static SmallDisplayWork CreateWork(string? taskId, string title, string? source, string? category = null,
        string? resourcePath = null)
    {
        var displayTitle = string.IsNullOrWhiteSpace(title) ? "运行任务" : title;
        return new SmallDisplayWork(SmallDisplayActions.Find(taskId, displayTitle, category, resourcePath),
            displayTitle, source ?? "", Stopwatch.GetTimestamp());
    }

    /// <summary>从栈中移除已结束的任务，较早结束的任务不覆盖新的任务。</summary>
    private void End(SmallDisplayWork work)
    {
        lock (_gate)
        {
            _scopes.Remove(work);
            Signal();
        }
    }

    /// <summary>对应一次执行的可释放状态。</summary>
    private sealed class ActivityScope(SmallDisplayActivity owner, SmallDisplayWork work) : IDisposable
    {
        /// <summary>释放任务状态。</summary>
        public void Dispose() => owner.End(work);
    }
}

/// <summary>小屏幕当前任务，包括动画、名称、来源和起始时刻。</summary>
internal sealed record SmallDisplayWork(string? ActionId, string Title, string Source, long StartedAt);
