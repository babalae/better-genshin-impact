using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 计划的定时和快捷键：到点或按下后，为触发器选择的账号开始运行。只在主程序中使用，
/// 定时进度与运行一起由 <see cref="AccountRunScheduler"/> 保存。
/// </summary>
/// <param name="store">计划</param>
/// <param name="scheduler">运行调度</param>
/// <param name="accounts">账号目录</param>
/// <param name="tasks">启动时已读取的执行记录，用于显示最近一次结果</param>
/// <param name="clock">时钟</param>
public sealed class PlanTriggerService(PuloniaTaskStore store, AccountRunScheduler scheduler, IPuloniaAccountService accounts,
    IPuloniaTaskService tasks, TimeProvider clock)
{
    /// <summary>首轮检查（程序刚启动或调度中断后）仍按准点处理的最大迟到。</summary>
    private static readonly TimeSpan OnTimeTolerance = TimeSpan.FromSeconds(5);

    /// <summary>两轮检查之间允许的最大空档；超过视为系统睡眠或调度停顿，期间到点的日程按离线遗漏处理。</summary>
    private static readonly TimeSpan MaxPollingGap = TimeSpan.FromSeconds(30);

    /// <summary>同一快捷键两次触发的最小间隔，毫秒。</summary>
    private const long HotkeyDebounceMilliseconds = 1000;

    /// <summary>串行处理定时与快捷键，避免重复处理同一时刻；也是定时进度的唯一写入路径。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 各触发器最近一次处理的反馈，只在内存中维护；由持有 <see cref="_gate"/> 的代码写入，读写字典本身时锁定该字典。
    /// </summary>
    private readonly Dictionary<TriggerKey, Feedback> _feedback = [];

    /// <summary>各快捷键最近一次被接受时的单调计时（<see cref="Environment.TickCount64"/>），只在 <see cref="_gate"/> 内访问。</summary>
    private readonly Dictionary<TriggerKey, long> _hotkeyAcceptedAt = [];

    /// <summary>启动时执行记录中各触发配置最近一次发起的运行；首次检查时读取。</summary>
    private IReadOnlyDictionary<(TriggerKey Key, DateTimeOffset? ActivatedAt), PuloniaTaskRunView[]>? _previousRuns;

    /// <summary>上一轮成功完成的定时检查所用的检查时刻；还没有完成过检查时为 null。</summary>
    private DateTimeOffset? _lastScanAt;

    /// <summary>上一轮定时检查结束时的时钟读数，用于判断两轮之间是否持续检查。</summary>
    private DateTimeOffset _lastScanEndedAt;

    /// <summary>
    /// 各启用触发器最近一次的处理结果；关联的运行以当前状态为准，为多个账号运行时合并成一个结果。
    /// </summary>
    public IReadOnlyList<PuloniaTaskTriggerStatus> GetStatuses()
    {
        Feedback[] feedback;
        lock (_feedback)
        {
            feedback = _feedback.Values.ToArray();
        }

        var unfinished = scheduler.GetUnfinished().ToDictionary(run => run.RunId, StringComparer.Ordinal);
        return Array.ConvertAll(feedback, item => ResolveRuns(item, unfinished));
    }

    /// <summary>
    /// 检查全部定时。每次恢复只处理仍可延迟启动的最新一次，不补做整段离线期间的历史。
    /// </summary>
    /// <param name="plans">当前全部可读取的计划；不在其中的触发器的进度会被剔除，不能只传部分计划</param>
    /// <param name="unreadablePlanIds">读取失败的计划 ID；它们的进度与反馈保留不动，修复后不会重放已处理的时刻</param>
    /// <param name="ct">取消令牌</param>
    public async Task CheckAsync(IReadOnlyList<PuloniaTaskPlan> plans, IReadOnlyCollection<string>? unreadablePlanIds = null,
        CancellationToken ct = default)
    {
        var unreadable = (unreadablePlanIds ?? []).ToHashSet(StringComparer.Ordinal);
        // 在等待门之前记录请求时刻：快捷键占用门的时间属于在线忙碌，不算调度空档
        var requestedAt = clock.GetUtcNow();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 1. 与上一轮之间持续检查时，上一轮之后才到点的日程发生在程序在线期间，本轮因忙碌晚到也不算遗漏
            var now = clock.GetUtcNow();
            var observedSince = _lastScanAt is { } lastScan && requestedAt - _lastScanEndedAt <= MaxPollingGap ? lastScan : (DateTimeOffset?)null;
            var cursors = (await scheduler.ReadTriggersAsync(ct).ConfigureAwait(false)).ToDictionary(item => new TriggerKey(item.PlanId, item.TriggerId));
            await PruneCursorsAsync(plans, unreadable, cursors).ConfigureAwait(false);
            await SyncFeedbackAsync(plans, unreadable, ct).ConfigureAwait(false);

            // 2. 逐个处理。停用期间的时间不能误用于重新启用后的配置，配置修改后从生效时间重新开始
            foreach (var plan in plans)
            {
                foreach (var trigger in plan.Triggers.Where(item => item is { Enabled: true, Kind: PuloniaTaskTriggerKind.Schedule }))
                {
                    if (!cursors.TryGetValue(new TriggerKey(plan.Id, trigger.Id), out var cursor)
                        || cursor.TriggerActivatedAtUtc != trigger.ActivatedAtUtc)
                    {
                        cursor = new PuloniaTaskTriggerState
                        {
                            PlanId = plan.Id, TriggerId = trigger.Id, TriggerActivatedAtUtc = trigger.ActivatedAtUtc
                        };
                        if (_lastScanAt is null && scheduler.IsTriggerProgressLost)
                        {
                            // 不知道哪些已经做过，从现在开始
                            await AdvanceAsync(cursor, now).ConfigureAwait(false);
                        }
                    }

                    await CheckScheduleAsync(plan, trigger, cursor, now, observedSince, ct).ConfigureAwait(false);
                }
            }

            _lastScanAt = now;
            _lastScanEndedAt = clock.GetUtcNow();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 处理一次快捷键：忙碌策略与定时相同，1 秒内重复按下只算一次。
    /// </summary>
    /// <param name="planId">计划 ID</param>
    /// <param name="triggerId">触发器 ID</param>
    /// <param name="accountId">没有指定账号的快捷键为谁运行：按下时眼前的游戏所属的账号</param>
    /// <param name="ct">取消令牌</param>
    public async Task FireHotkeyAsync(string planId, string triggerId, string accountId, CancellationToken ct = default)
    {
        // 按单调计时去抖，时钟回拨不会吞掉快捷键
        var pressedAt = Environment.TickCount64;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = new TriggerKey(planId, triggerId);
            if (_hotkeyAcceptedAt.TryGetValue(key, out var last) && pressedAt - last < HotkeyDebounceMilliseconds)
            {
                return;
            }

            var plan = await store.LoadPlanAsync(planId, ct).ConfigureAwait(false);
            if (plan?.Triggers.FirstOrDefault(item => item.Id == triggerId && item is { Enabled: true, Kind: PuloniaTaskTriggerKind.Hotkey })
                is not { } trigger)
            {
                return;
            }

            _hotkeyAcceptedAt[key] = pressedAt;
            await SubmitAsync(plan, trigger, null, clock.GetUtcNow(), accountId, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 判断没有打开“补做”时，这个时刻是否算错过：检查晚于它不超过容差，或它发生在持续检查的上一轮之后，都按准点处理。
    /// </summary>
    /// <param name="due">发现的时刻</param>
    /// <param name="now">本轮检查时刻</param>
    /// <param name="observedSince">持续检查时上一轮的检查时刻；首轮或调度中断（例如系统睡眠）后为 null</param>
    internal static bool IsMissedWithoutCatchUp(DateTimeOffset due, DateTimeOffset now, DateTimeOffset? observedSince)
        => now - due > OnTimeTolerance && !(observedSince is { } since && due > since);

    /// <summary>
    /// 检查一个定时是否到点。
    /// </summary>
    private async Task CheckScheduleAsync(PuloniaTaskPlan plan, PuloniaTaskTrigger trigger, PuloniaTaskTriggerState cursor,
        DateTimeOffset now, DateTimeOffset? observedSince, CancellationToken ct)
    {
        var floor = cursor.LastOccurrenceUtc ?? trigger.ActivatedAtUtc.AddTicks(-1);
        if (PuloniaTaskSchedule.Latest(trigger, now, floor) is not { } due)
        {
            // 长时间离线只推进到现在；下次时间始终严格晚于已处理的时刻
            var next = PuloniaTaskSchedule.Next(trigger, floor);
            if (next <= now)
            {
                await AdvanceAsync(cursor, now).ConfigureAwait(false);
                SetFeedback(plan, trigger, PuloniaTaskTriggerOutcome.Missed, "错过的时间已超过允许延迟的时间，没有开始。", PuloniaTaskSchedule.Next(trigger, now));
            }
            else
            {
                SetNextOccurrence(plan, trigger, next);
            }
        }
        else if (!trigger.CatchUp && IsMissedWithoutCatchUp(due, now, observedSince))
        {
            // 不补做离线期间错过的，但程序在线期间到点的仍会提交
            await AdvanceAsync(cursor, due).ConfigureAwait(false);
            SetFeedback(plan, trigger, PuloniaTaskTriggerOutcome.Missed, "没有打开补做，已跳过错过的时间。", PuloniaTaskSchedule.Next(trigger, due));
        }
        else
        {
            await SubmitAsync(plan, trigger, cursor, due, null, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 按忙碌策略选出要运行的账号，把运行和定时进度一起提交。
    /// </summary>
    /// <param name="plan">计划</param>
    /// <param name="trigger">触发器</param>
    /// <param name="cursor">定时进度；快捷键没有进度，为 null</param>
    /// <param name="occurrence">到点或按下的时刻</param>
    /// <param name="focusedAccountId">触发器没有指定账号时为谁运行；为空时为账号列表中的第一个</param>
    /// <param name="ct">取消令牌</param>
    private async Task SubmitAsync(PuloniaTaskPlan plan, PuloniaTaskTrigger trigger, PuloniaTaskTriggerState? cursor,
        DateTimeOffset occurrence, string? focusedAccountId, CancellationToken ct)
    {
        var next = PuloniaTaskSchedule.Next(trigger, occurrence);
        try
        {
            // 1. 已删除的账号不再运行
            var known = (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts.Select(account => account.Id).ToArray();
            var selected = trigger.Accounts.Count > 0 ? trigger.Accounts.Intersect(known).ToArray() : [focusedAccountId ?? known[0]];
            if (selected.Length == 0)
            {
                throw new InvalidOperationException("选择的账号都已经删除，请重新选择为谁运行。");
            }

            // 2. 这个账号的同一计划还没做完时跳过，或最多再排一个
            var unfinished = scheduler.GetUnfinished().Where(run => run.PlanId == plan.Id).ToLookup(run => run.AccountId);
            var targets = selected.Where(id => trigger.BusyPolicy == PuloniaTaskBusyPolicy.Skip
                ? !unfinished.Contains(id)
                : unfinished[id].All(run => run.Status != PuloniaTaskRunStatus.Queued)).ToArray();
            if (targets.Length == 0)
            {
                await AdvanceAsync(cursor, occurrence).ConfigureAwait(false);
                SetFeedback(plan, trigger, PuloniaTaskTriggerOutcome.Merged, "同一计划还没有做完，按忙碌时的设置跳过。", next);
                return;
            }

            // 3. 进度与运行在同一次写盘中提交，重启和时钟回拨都不会重复运行同一时刻
            var isHotkey = trigger.Kind == PuloniaTaskTriggerKind.Hotkey;
            if (cursor is not null)
            {
                cursor.LastOccurrenceUtc = occurrence;
            }

            var runIds = await scheduler.SubmitAsync(new AccountRunRequest(new PuloniaTaskRequest
            {
                PlanId = plan.Id, TargetTaskId = trigger.TargetTaskId, Source = isHotkey ? "hotkey" : "schedule",
                TriggerId = trigger.Id, TriggerActivatedAtUtc = trigger.ActivatedAtUtc, OccurrenceUtc = occurrence,
                DeadlineUtc = occurrence.AddMinutes(trigger.WindowMinutes), BusyPolicy = trigger.BusyPolicy
            }, targets) { Mode = trigger.RunMode, IsAttended = isHotkey }, cursor is null ? null : state => Put(state.Triggers, cursor), ct)
                .ConfigureAwait(false);
            SetFeedback(plan, trigger, PuloniaTaskTriggerOutcome.Submitted, "", next, runIds);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or ObjectDisposedException))
        {
            await AdvanceAsync(cursor, occurrence).ConfigureAwait(false);
            SetFeedback(plan, trigger, PuloniaTaskTriggerOutcome.PrepareFailed, exception.Message, next);
        }
    }

    /// <summary>
    /// 推进定时进度并写盘；快捷键没有进度，直接返回。
    /// </summary>
    private Task AdvanceAsync(PuloniaTaskTriggerState? cursor, DateTimeOffset occurrence)
    {
        if (cursor is null)
        {
            return Task.CompletedTask;
        }

        cursor.LastOccurrenceUtc = occurrence;
        return scheduler.UpdateTriggersAsync(triggers => Put(triggers, cursor));
    }

    /// <summary>
    /// 替换同一触发器的进度。
    /// </summary>
    private static void Put(List<PuloniaTaskTriggerState> triggers, PuloniaTaskTriggerState cursor)
    {
        triggers.RemoveAll(item => item.PlanId == cursor.PlanId && item.TriggerId == cursor.TriggerId);
        triggers.Add(cursor.Clone());
    }

    /// <summary>
    /// 剔除已删除的计划和触发器的进度，只在确有多余时写盘。停用的定时保留进度，撤销编辑恢复旧配置时仍能防止重放；
    /// 读取失败的计划无法判断，一律保留。
    /// </summary>
    private async Task PruneCursorsAsync(IReadOnlyList<PuloniaTaskPlan> plans, IReadOnlySet<string> unreadablePlanIds,
        Dictionary<TriggerKey, PuloniaTaskTriggerState> cursors)
    {
        var valid = plans.SelectMany(plan => plan.Triggers.Where(trigger => trigger.Kind == PuloniaTaskTriggerKind.Schedule)
            .Select(trigger => new TriggerKey(plan.Id, trigger.Id))).ToHashSet();
        var orphans = cursors.Keys.Where(key => !valid.Contains(key) && !unreadablePlanIds.Contains(key.PlanId)).ToHashSet();
        if (orphans.Count == 0)
        {
            return;
        }

        await scheduler.UpdateTriggersAsync(triggers => triggers.RemoveAll(item => orphans.Contains(new TriggerKey(item.PlanId, item.TriggerId))))
            .ConfigureAwait(false);
        foreach (var key in orphans)
        {
            cursors.Remove(key);
        }
    }

    /// <summary>
    /// 让反馈与当前配置一致：删除已删除或停用的触发器；新触发器或修改后的配置从执行记录中找最近一次运行，
    /// 没有时定时显示等待，快捷键没有反馈。读取失败的计划保留原有反馈。
    /// </summary>
    private async Task SyncFeedbackAsync(IReadOnlyList<PuloniaTaskPlan> plans, IReadOnlySet<string> unreadablePlanIds, CancellationToken ct)
    {
        _previousRuns ??= await ReadPreviousRunsAsync(ct).ConfigureAwait(false);
        lock (_feedback)
        {
            var enabled = plans.SelectMany(plan => plan.Triggers.Where(trigger => trigger.Enabled)
                .Select(trigger => (Key: new TriggerKey(plan.Id, trigger.Id), Trigger: trigger))).ToDictionary(item => item.Key, item => item.Trigger);
            foreach (var (key, feedback) in _feedback.ToArray())
            {
                if (enabled.TryGetValue(key, out var trigger)
                        ? feedback.Status.TriggerActivatedAtUtc != trigger.ActivatedAtUtc
                        : !unreadablePlanIds.Contains(key.PlanId))
                {
                    _feedback.Remove(key);
                }
            }

            foreach (var (key, trigger) in enabled.Where(item => !_feedback.ContainsKey(item.Key)))
            {
                var status = new PuloniaTaskTriggerStatus
                {
                    PlanId = key.PlanId, TriggerId = key.TriggerId, TriggerActivatedAtUtc = trigger.ActivatedAtUtc,
                    Outcome = PuloniaTaskTriggerOutcome.Waiting, Message = "配置已生效。"
                };
                if (_previousRuns.TryGetValue((key, trigger.ActivatedAtUtc), out var runs))
                {
                    _feedback.Add(key, new Feedback(status with { Outcome = PuloniaTaskTriggerOutcome.Submitted }, runs.Select(run => run.RunId).ToArray()));
                }
                else if (trigger.Kind == PuloniaTaskTriggerKind.Schedule)
                {
                    _feedback.Add(key, new Feedback(status, []));
                }
            }
        }
    }

    /// <summary>
    /// 从启动时已有的执行记录和接回的运行中，找出各触发配置最近一次发起的运行。
    /// </summary>
    private async Task<IReadOnlyDictionary<(TriggerKey Key, DateTimeOffset? ActivatedAt), PuloniaTaskRunView[]>> ReadPreviousRunsAsync(CancellationToken ct)
    {
        var runs = (await tasks.ListRunsAsync(ct).ConfigureAwait(false)).Concat(scheduler.GetUnfinished()).DistinctBy(run => run.RunId);
        return runs.Where(run => run.TriggerId is not null)
            .GroupBy(run => (new TriggerKey(run.PlanId, run.TriggerId!), run.Request.TriggerActivatedAtUtc))
            .ToDictionary(group => group.Key, group => group.GroupBy(run => run.OccurrenceUtc).MaxBy(item => item.Key)!.ToArray());
    }

    /// <summary>
    /// 记录触发器最近一次处理结果，替换旧反馈。
    /// </summary>
    private void SetFeedback(PuloniaTaskPlan plan, PuloniaTaskTrigger trigger, PuloniaTaskTriggerOutcome outcome, string message,
        DateTimeOffset? next, IReadOnlyList<string>? runIds = null)
    {
        lock (_feedback)
        {
            _feedback[new TriggerKey(plan.Id, trigger.Id)] = new Feedback(new PuloniaTaskTriggerStatus
            {
                PlanId = plan.Id, TriggerId = trigger.Id, TriggerActivatedAtUtc = trigger.ActivatedAtUtc,
                Outcome = outcome, Message = message, NextOccurrenceUtc = next
            }, runIds ?? []);
        }
    }

    /// <summary>
    /// 只更新下次时间，保留最近一次处理结果。
    /// </summary>
    private void SetNextOccurrence(PuloniaTaskPlan plan, PuloniaTaskTrigger trigger, DateTimeOffset? next)
    {
        lock (_feedback)
        {
            if (_feedback.TryGetValue(new TriggerKey(plan.Id, trigger.Id), out var feedback) && feedback.Status.NextOccurrenceUtc != next)
            {
                feedback.Status = feedback.Status with { NextOccurrenceUtc = next };
            }
        }
    }

    /// <summary>
    /// 用关联运行的当前状态补全反馈：还有账号没做完时显示它的进度，全部结束后显示最需要注意的那个结果。
    /// </summary>
    private PuloniaTaskTriggerStatus ResolveRuns(Feedback feedback, IReadOnlyDictionary<string, PuloniaTaskRunView> unfinished)
    {
        PuloniaTaskRunView? shown = null;
        foreach (var runId in feedback.RunIds)
        {
            if (!unfinished.TryGetValue(runId, out var run) && !feedback.Finished.TryGetValue(runId, out run))
            {
                run = ReadFinished(feedback.Status.PlanId, runId);
                if (run is null)
                {
                    continue;
                }

                feedback.Finished[runId] = run;
            }

            if (shown is null || GetPriority(run.Status) > GetPriority(shown.Status))
            {
                shown = run;
            }
        }

        return shown is null
            ? feedback.Status
            : feedback.Status with { RunId = shown.RunId, RunStatus = shown.Status, Message = shown.Message };
    }

    /// <summary>
    /// 读取一次已经结束的运行；文件不存在或读不出时为 null。
    /// </summary>
    private PuloniaTaskRunView? ReadFinished(string planId, string runId)
    {
        try
        {
            return store.ReadHistoryRecord(planId, runId) is { } record
                ? new PuloniaTaskRunView(record.WithSnapshotJson(""), isHistorical: true)
                : null;
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
            return null;
        }
    }

    /// <summary>
    /// 多个账号的结果合并显示时的优先级，越大越优先。
    /// </summary>
    private static int GetPriority(PuloniaTaskRunStatus status) => status switch
    {
        PuloniaTaskRunStatus.Running or PuloniaTaskRunStatus.Cancelling => 7,
        PuloniaTaskRunStatus.Queued => 6,
        PuloniaTaskRunStatus.NeedsAttention => 5,
        PuloniaTaskRunStatus.Failed => 4,
        PuloniaTaskRunStatus.Interrupted => 3,
        PuloniaTaskRunStatus.Expired => 2,
        PuloniaTaskRunStatus.Cancelled => 1,
        _ => 0
    };

    /// <summary>
    /// 一个触发器。
    /// </summary>
    /// <param name="PlanId">计划 ID</param>
    /// <param name="TriggerId">触发器 ID</param>
    private readonly record struct TriggerKey(string PlanId, string TriggerId);

    /// <summary>
    /// 一个触发器最近一次的处理结果。
    /// </summary>
    /// <param name="status">处理结果</param>
    /// <param name="runIds">发起的运行，每个账号一次</param>
    private sealed class Feedback(PuloniaTaskTriggerStatus status, IReadOnlyList<string> runIds)
    {
        /// <summary>处理结果，不含运行的状态。</summary>
        public PuloniaTaskTriggerStatus Status { get; set; } = status;

        /// <summary>发起的运行。</summary>
        public IReadOnlyList<string> RunIds { get; } = runIds;

        /// <summary>已经结束的运行，避免每秒读取文件。</summary>
        public ConcurrentDictionary<string, PuloniaTaskRunView> Finished { get; } = [];
    }
}
