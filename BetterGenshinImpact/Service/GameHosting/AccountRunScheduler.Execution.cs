using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 轮到一次运行之后的步骤：复核、打开游戏、交给执行进程、等待结束、关闭游戏，以及重新启动后接着处理。
/// </summary>
public sealed partial class AccountRunScheduler
{
    /// <summary>检查游戏状态的间隔。</summary>
    internal TimeSpan CheckInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>没有补做时限时，等待用户登录的上限。</summary>
    internal TimeSpan LoginTimeout { get; init; } = TimeSpan.FromHours(1);

    /// <summary>软件重新启动后，等待仍在运行的后台进程连接的上限。</summary>
    internal TimeSpan ReattachTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 恢复上次的状态，然后在每次有变化时开始可以开始的运行，直到软件退出。
    /// </summary>
    private async Task RunLoopAsync()
    {
        var ct = _lifetime.Token;
        try
        {
            await RestoreAsync(ct).ConfigureAwait(false);
            while (true)
            {
                try
                {
                    await StartReadyAsync(ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogError(exception, "安排运行失败，稍后重试");
                }

                var isWaiting = await TryFinishAllAsync().ConfigureAwait(false);
                await _signal.WaitAsync(isWaiting ? FinalActionRetryInterval : Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 软件退出
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "运行调度没有启动");
            _loaded.TrySetException(exception);
        }
    }

    /// <summary>
    /// 开始每条空闲队列中的下一个运行。同一个账号不会同时在两处运行；依次运行的一组，前一个账号结束后才轮到下一个。
    /// </summary>
    private async Task StartReadyAsync(CancellationToken ct)
    {
        await ReadProfilesAsync(ct).ConfigureAwait(false);
        List<RunExecution> started = [];
        lock (_gate)
        {
            var active = _executions.Values.Where(item => item.Slot is not null).ToList();
            foreach (var group in _state.Groups.OrderByDescending(item => item.Request.BusyPolicy == PuloniaTaskBusyPolicy.StopCurrent))
            {
                var isBlocked = false;
                foreach (var execution in group.Runs.Where(run => run.Status is null).Select(run => _executions[run.RunId]))
                {
                    if (execution.Slot is null)
                    {
                        var (place, slot) = Locate(execution.Run.AccountId);
                        var blocker = active.FirstOrDefault(item => item.Slot == slot || item.Run.AccountId == execution.Run.AccountId);
                        if (isBlocked || blocker is not null)
                        {
                            execution.Message = blocker is null || blocker.Run.AccountId == execution.Run.AccountId
                                ? "正在排队。"
                                : $"正在排队，等待“{GetName(blocker.Run.AccountId)}”做完。";
                        }
                        else
                        {
                            (execution.Place, execution.Slot, execution.Message) = (place, slot, "正在准备。");
                            active.Add(execution);
                            started.Add(execution);
                        }
                    }

                    isBlocked |= group.Mode == PuloniaAccountRunMode.Sequential;
                }
            }
        }

        foreach (var execution in started)
        {
            _ = Task.Run(() => RunAsync(execution), CancellationToken.None);
        }

        RaiseChanged();
    }

    /// <summary>
    /// 执行一次已经轮到的运行，直到结束。
    /// </summary>
    private async Task RunAsync(RunExecution execution)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(execution.Cancellation.Token, _lifetime.Token);
        PuloniaRunResult result;
        try
        {
            result = await CheckTriggerAsync(execution, cancellation.Token).ConfigureAwait(false)
                     ?? await RunInGameAsync(execution, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            result = new PuloniaRunResult(PuloniaTaskRunStatus.Cancelled, "已停止，没有开始。");
        }
        catch (RunSkippedException exception)
        {
            result = new PuloniaRunResult(PuloniaTaskRunStatus.NeedsAttention, exception.Message);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "运行 {RunId} 没有开始", execution.Run.RunId);
            result = new PuloniaRunResult(PuloniaTaskRunStatus.Failed, exception.GetBaseException().Message);
        }

        try
        {
            await FinishAsync(execution, result).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "结束运行 {RunId} 时出错", execution.Run.RunId);
        }
    }

    /// <summary>
    /// 定时和快捷键发起的运行，在真正开始前复核：配置已经改动或错过了补做时限的不再开始。
    /// 同一组中已经有账号开始时不再检查时限，后面的账号只是在等前面的做完。
    /// </summary>
    /// <returns>不能开始时的结果；可以开始时为 null</returns>
    private async Task<PuloniaRunResult?> CheckTriggerAsync(RunExecution execution, CancellationToken ct)
    {
        var request = execution.Group.Request;
        lock (_gate)
        {
            if (request.TriggerId is null || execution.Group.Runs.Any(run => run.Place is not null))
            {
                return null;
            }
        }

        var plan = await _store.LoadPlanAsync(request.PlanId, ct).ConfigureAwait(false);
        if (plan?.Triggers.FirstOrDefault(item => item.Id == request.TriggerId && item.Enabled) is not { } trigger
            || trigger.ActivatedAtUtc != request.TriggerActivatedAtUtc)
        {
            return new PuloniaRunResult(PuloniaTaskRunStatus.Cancelled, "触发器已经删除、停用或修改，没有开始。");
        }

        return request.DeadlineUtc <= _clock.GetUtcNow()
            ? new PuloniaRunResult(PuloniaTaskRunStatus.Expired, "已经超过允许延迟的时间，没有开始。")
            : null;
    }

    /// <summary>
    /// 打开游戏，把整个计划交给操作它的进程，并等到结束。
    /// </summary>
    private async Task<PuloniaRunResult> RunInGameAsync(RunExecution execution, CancellationToken ct)
    {
        var (accountId, place) = (execution.Run.AccountId, execution.Place!.Value);

        // 1. 原来没有打开的，做完后关闭；用户只为一个账号点“开始”时留着，方便接着玩
        var wasOpen = _host.GetAll().Any(game => GetSlot(game) == execution.Slot && game.IsOpen)
                      || (place == GamePlace.Local && _host.IsLocalGameRunning);
        var isKeptOpen = execution.Group.IsWatched;
        lock (_gate)
        {
            if (isKeptOpen)
            {
                _openedSlots.Remove(execution.Slot!);
            }
            else if (!wasOpen)
            {
                _openedSlots.Add(execution.Slot!);
            }

            execution.Run.ClosesGame = _openedSlots.Contains(execution.Slot!);
        }

        // 2. 本机的运行自己会打开游戏，其他地方要先打开。别的账号也在玩时，本机同样先打开，进入游戏前先换好账号
        if (place != GamePlace.Local
            || (!wasOpen && IsOtherPlaying(accountId) && _profiles.GetValueOrDefault(accountId) is { CanSwitchTo: true }))
        {
            await OpenGameAsync(execution, ct).ConfigureAwait(false);
        }

        // 3. 交给执行进程
        SetMessage(execution, "正在开始。");
        lock (_gate)
        {
            execution.Run.Place = place;
        }

        await SaveAsync().ConfigureAwait(false);
        // 开始提交后不再取消，避免执行进程已经接受而这里不知道；提交期间点的停止在接受后处理
        await _host.SubmitRunAsync(place, new RunSubmission(execution.Group.Request, execution.Group.PlanJson, new PuloniaRunContext
        {
            RunId = execution.Run.RunId,
            AccountId = accountId,
            IsAttended = execution.Group.IsAttended
        }), _lifetime.Token).ConfigureAwait(false);
        bool isCancelRequested;
        lock (_gate)
        {
            execution.IsSubmitted = true;
            isCancelRequested = execution.IsCancelRequested;
        }

        if (isCancelRequested)
        {
            await _host.CancelRunAsync(place, accountId, execution.Run.RunId).ConfigureAwait(false);
        }

        RaiseChanged();
        return await _host.WaitRunAsync(place, accountId, execution.Run.RunId, _lifetime.Token).ConfigureAwait(false) ?? ReadArchivedResult(execution);
    }

    /// <summary>
    /// 是否有别的账号正在玩，包括已经轮到、还在打开的。
    /// </summary>
    private bool IsOtherPlaying(string accountId)
    {
        lock (_gate)
        {
            return _executions.Values.Any(item => item.Slot is not null && item.Run.AccountId != accountId)
                   || _host.GetAll().Any(game => game.IsOpen && game.AccountId != accountId);
        }
    }

    /// <summary>
    /// 执行进程已经不在时，从执行记录中读取结果；没有记录说明它意外结束了。
    /// </summary>
    private PuloniaRunResult ReadArchivedResult(RunExecution execution)
        => _store.ReadHistoryRecord(execution.Group.Request.PlanId, execution.Run.RunId) is { } record
            ? new PuloniaRunResult(record.Status, record.Message)
            : new PuloniaRunResult(PuloniaTaskRunStatus.Interrupted, "游戏或 BetterGI 在运行期间关闭了。");

    /// <summary>
    /// 打开账号的游戏。别的账号正在用桌面分身时，等它做完再换。
    /// </summary>
    private async Task OpenGameAsync(RunExecution execution, CancellationToken ct)
    {
        var accountId = execution.Run.AccountId;
        while (true)
        {
            var current = _host.GetAll().FirstOrDefault(game => GetSlot(game) == execution.Slot && (game.IsOpen || game.IsReconnecting || game.IsClosing));
            if (current is null || (current.AccountId == accountId && current is { State: GameState.Lost, IsReconnecting: false, IsClosing: false }))
            {
                await OpenAsync(execution, ct).ConfigureAwait(false);
                return;
            }

            // 1. 正在关闭、断线重连，或用户自己正在打开
            if (current.IsClosing || current.IsReconnecting || current.State is GameState.Opening or GameState.NeedsLogin)
            {
                SetMessage(execution, current.State == GameState.NeedsLogin ? "需要登录。" : "正在等待游戏打开。");
                CheckLogin(execution, current.State);
                await Task.Delay(CheckInterval, ct).ConfigureAwait(false);
                continue;
            }

            if (current.AccountId == accountId)
            {
                return;
            }

            // 2. 桌面分身里是别的账号：没有任务时换过来，分身本身保留
            if (current.State == GameState.Busy)
            {
                SetMessage(execution, $"正在排队，等待“{GetName(current.AccountId)}”做完。");
                await Task.Delay(CheckInterval, ct).ConfigureAwait(false);
                continue;
            }

            if (!execution.Group.IsAttended && _profiles.GetValueOrDefault(accountId) is { CanSwitchTo: false })
            {
                throw new RunSkippedException($"桌面分身登录的是“{GetName(current.AccountId)}”，“{GetName(accountId)}”没有填写登录资料，不能自动换过去。");
            }

            SetMessage(execution, "正在换账号。");
            await _host.CloseAsync(current.AccountId, keepsDesktop: true).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 打开游戏并等到能够操作。云原神排队时一直等；需要登录时通知用户，超过时限后跳过。
    /// </summary>
    private async Task OpenAsync(RunExecution execution, CancellationToken ct)
    {
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var place = execution.Place switch
        {
            GamePlace.Desktop => "桌面分身",
            GamePlace.Cloud => "云原神",
            _ => "原神"
        };
        SetMessage(execution, $"正在打开{place}。");
        var open = _host.OpenAsync(execution.Run.AccountId, IsOtherPlaying(execution.Run.AccountId), opening.Token);
        RunSkippedException? skipped = null;
        while (await Task.WhenAny(open, Task.Delay(CheckInterval, CancellationToken.None)).ConfigureAwait(false) != open)
        {
            var state = _host.GetAll().FirstOrDefault(game => game.AccountId == execution.Run.AccountId)?.State;
            SetMessage(execution, state == GameState.NeedsLogin ? "需要登录。" : $"正在打开{place}。");
            try
            {
                CheckLogin(execution, state);
            }
            catch (RunSkippedException exception)
            {
                skipped ??= exception;
                await opening.CancelAsync().ConfigureAwait(false);
            }
        }

        try
        {
            await open.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (skipped is not null)
        {
            throw skipped;
        }
    }

    /// <summary>
    /// 需要登录时立即通知一次；没有人在操作的，等到时限后放弃这个账号。
    /// </summary>
    /// <param name="execution">运行</param>
    /// <param name="state">游戏现在的状态</param>
    /// <exception cref="RunSkippedException">等待登录超时</exception>
    private void CheckLogin(RunExecution execution, GameState? state)
    {
        // 用户正在等的，登录画面已经在眼前
        if (execution.Group.IsWatched || state != GameState.NeedsLogin)
        {
            return;
        }

        var now = _clock.GetUtcNow();
        var name = GetName(execution.Run.AccountId);
        if (execution.LoginSince is not { } since)
        {
            execution.LoginSince = now;
            _effects.NotifyAttention($"“{name}”需要登录云原神，登录后会自动开始“{execution.Group.PlanName}”。");
            return;
        }

        if (execution.Group.IsAttended)
        {
            return;
        }

        // 补做时限已经不多时，仍然留出登录的时间
        var deadline = since + LoginTimeout;
        if (execution.Group.Request.DeadlineUtc is { } limit && limit > deadline)
        {
            deadline = limit;
        }

        if (now >= deadline)
        {
            throw new RunSkippedException($"“{name}”一直没有登录云原神，已跳过。");
        }
    }

    /// <summary>
    /// 记录结果，关闭自己打开的游戏，让出队列。
    /// </summary>
    private async Task FinishAsync(RunExecution execution, PuloniaRunResult result)
    {
        var (group, run) = (execution.Group, execution.Run);
        lock (_gate)
        {
            // 已经由停止或退出处理过
            if (run.Status is not null || !_executions.ContainsKey(run.RunId))
            {
                return;
            }

            run.Status = result.Status;
        }

        // 1. 没有交给执行进程的，由这里写执行记录
        if (!execution.IsSubmitted)
        {
            await ArchiveAsync(execution, result).ConfigureAwait(false);
        }

        // 2. 用户停止了其中一个账号时，还没有开始的也不再开始。游戏断线和被其他任务顶替不算用户停止
        var isStopped = result.Status == PuloniaTaskRunStatus.Cancelled && !execution.IsReplaced
                        && _host.GetAll().All(game => game.AccountId != run.AccountId || game.State != GameState.Lost);
        RunExecution[] dropped = [];
        if (isStopped)
        {
            lock (_gate)
            {
                dropped = group.Runs.Where(item => item.Status is null).Select(item => _executions[item.RunId])
                    .Where(item => item.Slot is null).ToArray();
                foreach (var item in dropped)
                {
                    item.Run.Status = PuloniaTaskRunStatus.Cancelled;
                }
            }

            foreach (var item in dropped)
            {
                await ArchiveAsync(item, new PuloniaRunResult(PuloniaTaskRunStatus.Cancelled, "已停止，没有开始。")).ConfigureAwait(false);
            }
        }

        // 3. 用户没有在等时，需要处理的情况发通知
        if (!group.IsWatched && (result.Status is PuloniaTaskRunStatus.NeedsAttention
                                  || (!execution.IsSubmitted && result.Status is (PuloniaTaskRunStatus.Failed or PuloniaTaskRunStatus.Expired))))
        {
            _effects.NotifyAttention($"“{GetName(run.AccountId)}”没有做“{group.PlanName}”：{result.Message}");
        }

        // 4. 关闭游戏后再让出队列，避免下一个运行用到正在关闭的游戏
        await CloseGameAsync(execution, isStopped).ConfigureAwait(false);
        lock (_gate)
        {
            _executions.Remove(run.RunId);
            foreach (var item in dropped)
            {
                _executions.Remove(item.Run.RunId);
            }

            if (isStopped)
            {
                _finalAction = null;
            }

            if (group.Runs.All(item => item.Status is not null))
            {
                _state.Groups.Remove(group);
                var action = group.CompletionAction & ~PuloniaCompletionAction.CloseGame;
                if (!isStopped && action != PuloniaCompletionAction.None && group.Runs.Any(item => IsExecuted(item.Status)))
                {
                    _finalAction = (group.PlanName, action);
                }
            }
        }

        await SaveAsync().ConfigureAwait(false);
        foreach (var item in dropped.Prepend(execution))
        {
            item.Cancellation.Dispose();
        }

        Signal();
        RaiseChanged();
        Finished?.Invoke(new AccountRunFinished(run.RunId, run.AccountId, group.PlanName, group.IsWatched, execution.IsSubmitted, result));
    }

    /// <summary>
    /// 这个地方后面没有别的运行时，关闭自己打开的游戏；计划要求关闭游戏的，用户自己打开的也关闭。
    /// </summary>
    private async Task CloseGameAsync(RunExecution execution, bool isStopped)
    {
        bool closes;
        lock (_gate)
        {
            // 后面还要用，由最后一个运行关闭
            if (execution.Slot is not { } slot || _executions.Values.Any(item => item.Run.Status is null && item.Slot is null
                    && Locate(item.Run.AccountId).Slot == slot))
            {
                return;
            }

            // 用户在电脑前停止了任务，留着游戏
            var wasOpened = _openedSlots.Remove(slot);
            closes = !isStopped && (wasOpened || (execution.Group.CompletionAction.HasFlag(PuloniaCompletionAction.CloseGame)
                                                  && IsExecuted(execution.Run.Status)));
        }

        // 断开的留着，用户可以重新连接并继续
        if (!closes || _host.GetAll().FirstOrDefault(game => GetSlot(game) == execution.Slot && game.IsOpen && game.State != GameState.Lost) is not { } opened)
        {
            return;
        }

        try
        {
            await _host.CloseAsync(opened.AccountId, keepsDesktop: false).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "做完任务后关闭游戏失败");
        }
    }

    /// <summary>
    /// 是否实际做过任务，不论是否全部成功。需要人工处理的不执行“完成后”，避免关机后错过问题。
    /// </summary>
    private static bool IsExecuted(PuloniaTaskRunStatus? status) => status is PuloniaTaskRunStatus.Succeeded or PuloniaTaskRunStatus.Failed;

    /// <summary>
    /// 全部运行结束后，关闭桌面分身、关机或关闭软件。
    /// </summary>
    /// <returns>是否还在等其他任务结束；为 true 时稍后再次检查</returns>
    private async Task<bool> TryFinishAllAsync()
    {
        (string PlanName, PuloniaCompletionAction Action) pending;
        lock (_gate)
        {
            if (_finalAction is not { } action)
            {
                return false;
            }

            // 运行调度管理之外的任务，例如独立任务，也要等它结束
            if (_executions.Count > 0 || _host.GetAll().Any(game => game.State == GameState.Busy))
            {
                return true;
            }

            pending = action;
            _finalAction = null;
        }

        try
        {
            if (pending.Action.HasFlag(PuloniaCompletionAction.Shutdown))
            {
                _logger.LogWarning("→ {Name} 已经做完，电脑将在 60 秒后关机，需要取消时按 Win + R 运行 shutdown /a", pending.PlanName);
            }

            await _effects.FinishAsync(pending.Action).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "执行“{Name}”的完成后操作失败", pending.PlanName);
        }

        return false;
    }

    /// <summary>
    /// 读取上次的状态：已经交给后台进程的接着等它结束；定时发起、还没有开始的继续排队；
    /// 用户手动发起、又没有账号还在运行的不再继续，避免下次启动时突然开始。
    /// </summary>
    private async Task RestoreAsync(CancellationToken ct)
    {
        // 1. 读取
        var (state, problem) = await _store.LoadRunScheduleAsync(ct).ConfigureAwait(false);
        if (state is not null)
        {
            _state = state;
        }
        else
        {
            // 第一次使用，或正式文件和备份都读不出。立即写入，下次启动就能补做错过的时间
            IsTriggerProgressLost = true;
            await SaveAsync().ConfigureAwait(false);
        }

        if (state is null && problem is not null)
        {
            RecoveryNotice = "定时进度无法读取，从现在开始重新计算，不补做错过的时间。";
            _logger.LogWarning("运行调度状态无法读取：{Message}", problem);
        }

        await ReadProfilesAsync(ct).ConfigureAwait(false);
        List<RunExecution> submitted = [];
        List<RunExecution> abandoned = [];
        lock (_gate)
        {
            foreach (var group in _state.Groups)
            {
                foreach (var run in group.Runs.Where(run => run.Status is null))
                {
                    _executions[run.RunId] = new RunExecution(group, run);
                }

                foreach (var execution in group.Runs.Where(run => run is { Status: null, Place: not null }).Select(run => _executions[run.RunId]))
                {
                    var place = execution.Run.Place!.Value;
                    (execution.Place, execution.Slot, execution.IsSubmitted) = (place, GetSlot(place, execution.Run.AccountId), true);
                    if (execution.Run.ClosesGame)
                    {
                        _openedSlots.Add(execution.Slot);
                    }

                    submitted.Add(execution);
                }

                if (group.Request.TriggerId is null && group.Runs.All(run => run.Status is not null || run.Place is null or GamePlace.Local))
                {
                    abandoned.AddRange(group.Runs.Where(run => run is { Status: null, Place: null }).Select(run => _executions[run.RunId]));
                }
            }
        }

        _loaded.TrySetResult();

        // 2. 不再继续的写入执行记录
        foreach (var execution in abandoned)
        {
            await FinishAsync(execution, new PuloniaRunResult(PuloniaTaskRunStatus.Interrupted, "BetterGI 在开始之前关闭了。")).ConfigureAwait(false);
        }

        // 3. 接回还在运行的
        foreach (var execution in submitted)
        {
            _ = Task.Run(() => ReattachAsync(execution), CancellationToken.None);
        }
    }

    /// <summary>
    /// 接回重新启动前已经交出的一次运行；它的进程已经不在时，以执行记录为准。
    /// </summary>
    private async Task ReattachAsync(RunExecution execution)
    {
        try
        {
            var (place, accountId) = (execution.Place!.Value, execution.Run.AccountId);
            var isAlive = false;

            // 本机的运行随主程序一起结束，不用等
            for (var waited = TimeSpan.Zero; place != GamePlace.Local && !isAlive && waited < ReattachTimeout; waited += CheckInterval)
            {
                await Task.Delay(CheckInterval, _lifetime.Token).ConfigureAwait(false);
                isAlive = _host.GetAll().Any(game => game.AccountId == accountId && game.Place == place && !game.IsReconnecting);
            }

            var result = isAlive
                ? await _host.WaitRunAsync(place, accountId, execution.Run.RunId, _lifetime.Token).ConfigureAwait(false)
                : null;
            await FinishAsync(execution, result ?? ReadArchivedResult(execution)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 软件退出
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "接回运行 {RunId} 失败", execution.Run.RunId);
            await FinishAsync(execution, new PuloniaRunResult(PuloniaTaskRunStatus.Interrupted, "BetterGI 在运行期间关闭了。")).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 为没有交给执行进程的运行写执行记录，说明为什么没有开始。
    /// </summary>
    private async Task ArchiveAsync(RunExecution execution, PuloniaRunResult result)
    {
        var (group, run) = (execution.Group, execution.Run);
        try
        {
            await _store.ArchiveRunAsync(new PuloniaTaskRunRecord
            {
                Instance = GetInstanceKey(execution.Place ?? Locate(run.AccountId).Place, run.AccountId),
                AccountId = run.AccountId,
                RunId = run.RunId,
                Request = group.Request,
                PlanName = group.PlanName,
                // 没有准备过运行快照
                SnapshotJson = PuloniaTaskJson.EmptySnapshot,
                Status = result.Status,
                Message = result.Message,
                SubmittedAt = group.SubmittedAt,
                FinishedAt = _clock.GetUtcNow()
            }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "写入运行 {RunId} 的执行记录失败", run.RunId);
        }
    }

    /// <summary>
    /// 更新正在等什么；没有变化时不通知。
    /// </summary>
    private void SetMessage(RunExecution execution, string message)
    {
        lock (_gate)
        {
            if (execution.Message == message)
            {
                return;
            }

            execution.Message = message;
        }

        RaiseChanged();
    }

    /// <summary>
    /// 没有人在操作、又不能自动处理，跳过这个账号。
    /// </summary>
    /// <param name="message">可以直接展示的原因</param>
    private sealed class RunSkippedException(string message) : Exception(message);
}
