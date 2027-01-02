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
/// 主程序的运行调度：界面、定时、快捷键、命令行和接口发起的计划都从这里开始。
/// 每个“地方”一条队列，不同的地方同时进行；轮到时打开游戏，把整个计划交给操作这个游戏的进程，做完后关闭自己打开的游戏。
/// 见 Docs/design/account-first.md 第 5 节。
/// </summary>
public sealed partial class AccountRunScheduler : IAsyncDisposable
{
    /// <summary>没有新变化时，间隔多久再试一次：安排运行时出错，或者在等其他任务结束后关机、关闭软件。</summary>
    internal TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>计划和运行记录。</summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>账号目录，决定在哪里玩。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>打开、关闭游戏和执行运行。</summary>
    private readonly IAccountRunHost _host;

    /// <summary>通知和关机。</summary>
    private readonly IRunScheduleEffects _effects;

    /// <summary>日志。</summary>
    private readonly ILogger<AccountRunScheduler> _logger;

    /// <summary>时钟。</summary>
    private readonly TimeProvider _clock;

    /// <summary>保护本类的全部可变状态，持有时不等待、不访问磁盘。</summary>
    private readonly object _gate = new();

    /// <summary>需要跨重启保留的状态。</summary>
    private PuloniaRunScheduleState _state = new();

    /// <summary>还没有结束的运行，键为运行 ID。</summary>
    private readonly Dictionary<string, RunExecution> _executions = new(StringComparer.Ordinal);

    /// <summary>由运行调度打开、做完后要关闭游戏的地方。</summary>
    private readonly HashSet<string> _openedSlots = new(StringComparer.Ordinal);

    /// <summary>最近一次读取的账号目录，用于名称和在哪里玩。</summary>
    private IReadOnlyDictionary<string, PuloniaGenshinAccountProfile> _profiles =
        new Dictionary<string, PuloniaGenshinAccountProfile>(StringComparer.Ordinal);

    /// <summary>等全部运行结束后执行的关机或关闭软件；用户停止任务时取消，不跨重启保留。</summary>
    private FinalAction? _finalAction;

    /// <summary>有变化时唤醒调度循环。</summary>
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>保证状态文件按先后顺序写入。</summary>
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    /// <summary>
    /// 已经停止工作，不再写入状态文件；在 <see cref="_saveGate"/> 内读写。
    /// </summary>
    private bool _isDisposed;

    /// <summary>软件退出。</summary>
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>已经读取上次的状态；此前的提交等待它。</summary>
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>调度循环；没有启动时为 null。</summary>
    private Task? _loop;

    /// <summary>
    /// 创建运行调度；<see cref="Start"/> 之后才开始工作。
    /// </summary>
    /// <param name="store">计划和运行记录</param>
    /// <param name="accounts">账号目录</param>
    /// <param name="host">打开、关闭游戏和执行运行</param>
    /// <param name="effects">通知和关机</param>
    /// <param name="logger">日志</param>
    /// <param name="clock">时钟</param>
    public AccountRunScheduler(PuloniaTaskStore store, IPuloniaAccountService accounts, IAccountRunHost host, IRunScheduleEffects effects,
        ILogger<AccountRunScheduler> logger, TimeProvider clock)
    {
        _store = store;
        _accounts = accounts;
        _host = host;
        _effects = effects;
        _logger = logger;
        _clock = clock;
    }

    /// <summary>有运行开始排队、换了进度或已经结束，在任意线程上触发。</summary>
    public event Action? Changed;

    /// <summary>一个账号的运行结束了，在任意线程上触发。</summary>
    public event Action<AccountRunFinished>? Finished;

    /// <summary>上次的状态文件读不出时的说明；正常时为 null。</summary>
    public string? RecoveryNotice { get; private set; }

    /// <summary>没有上次的定时进度，不知道哪些已经做过：定时从现在开始计算，不补做错过的时间。</summary>
    internal bool IsTriggerProgressLost { get; private set; }

    /// <summary>
    /// 读取上次的状态并开始工作：接回仍在后台进程中执行的运行，接着安排定时发起、还没有轮到的账号。
    /// 主程序启动时调用一次。
    /// </summary>
    public void Start() => _loop = Task.Run(RunLoopAsync);

    /// <summary>
    /// 开始运行一个计划。检查计划和账号后立即返回，排队、打开游戏和执行都在后台进行。
    /// </summary>
    /// <param name="request">运行什么、为谁运行</param>
    /// <param name="update">与运行一起保存的状态修改，用于记录定时进度</param>
    /// <param name="ct">取消提交</param>
    /// <returns>每个账号的运行 ID，与账号顺序相同；按 <see cref="AccountRunRequest.UnfinishedPolicy"/> 跳过的账号不在其中</returns>
    /// <exception cref="PuloniaTaskValidationException">计划或账号不存在，信息可以直接展示</exception>
    /// <exception cref="RunUnfinishedException">要求不重复开始，而计划还没有做完</exception>
    public async Task<IReadOnlyList<string>> SubmitAsync(AccountRunRequest request, Action<PuloniaRunScheduleState>? update = null,
        CancellationToken ct = default)
    {
        await _loaded.Task.WaitAsync(ct).ConfigureAwait(false);

        // 1. 计划和账号必须存在
        var plan = request.Plan ?? await _store.LoadPlanAsync(request.Request.PlanId, ct).ConfigureAwait(false)
            ?? throw new PuloniaTaskValidationException(request.Request.PlanId, "要运行的计划不存在。");
        await ReadProfilesAsync(ct).ConfigureAwait(false);
        var accounts = request.Accounts.Count == 0 ? [_profiles.Keys.First()] : request.Accounts.Distinct().ToArray();
        if (accounts.FirstOrDefault(id => !_profiles.ContainsKey(id)) is { } missing)
        {
            throw new PuloniaTaskValidationException(missing, "要运行的账号不存在，可能已被删除，请重新选择。");
        }

        // 2. 为每个账号建立一次运行，归入同一组。已保存的计划只记 ID，内容等轮到时再读取
        var group = new PuloniaRunGroup
        {
            PlanName = plan.Name,
            PlanJson = request.Plan is null ? null : PuloniaTaskJson.WritePlan(plan),
            Request = request.Request,
            Mode = request.Mode,
            IsAttended = request.IsAttended,
            SubmittedAt = _clock.GetUtcNow()
        };
        foreach (var accountId in accounts)
        {
            group.Runs.Add(new PuloniaAccountRun { RunId = CreateRunId(group), AccountId = accountId });
        }

        List<RunExecution> replaced = [];
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_lifetime.IsCancellationRequested, this);

            // 3. 去掉不需要重复开始的账号，与加入队列在同一把锁内，同时提交的几个请求只有一个成功
            group.Runs.RemoveAll(run => IsSkipped(request, run.AccountId));
            accounts = group.Runs.Select(run => run.AccountId).ToArray();
            update?.Invoke(_state);
            if (group.Runs.Count > 0)
            {
                _state.Groups.Add(group);
            }

            foreach (var run in group.Runs)
            {
                _executions.Add(run.RunId, new RunExecution(group, run));
            }

            // 4. 要求停止当前任务的，先停下同一个地方正在做的
            if (request.Request.BusyPolicy == PuloniaTaskBusyPolicy.StopCurrent)
            {
                var slots = accounts.Select(id => Locate(id).Slot).ToHashSet(StringComparer.Ordinal);
                replaced.AddRange(_executions.Values.Where(item => item.Slot is { } slot && slots.Contains(slot)));
                foreach (var execution in replaced)
                {
                    execution.IsReplaced = true;
                }
            }
        }

        await SaveAsync().ConfigureAwait(false);
        if (request.Request.BusyPolicy == PuloniaTaskBusyPolicy.StopCurrent)
        {
            await StopCurrentAsync(accounts, replaced).ConfigureAwait(false);
        }

        Signal();
        RaiseChanged();
        return group.Runs.Select(run => run.RunId).ToArray();
    }

    /// <summary>
    /// 账号的同一计划还没有做完时，按要求判断这次是否跳过它。须在锁内调用。
    /// </summary>
    /// <exception cref="RunUnfinishedException">要求不重复开始</exception>
    private bool IsSkipped(AccountRunRequest request, string accountId)
    {
        RunExecution[] unfinished = request.UnfinishedPolicy == UnfinishedRunPolicy.Queue
            ? []
            : _executions.Values.Where(item => item.Run.Status is null && item.Run.AccountId == accountId
                                               && item.Group.Request.PlanId == request.Request.PlanId).ToArray();
        return request.UnfinishedPolicy switch
        {
            UnfinishedRunPolicy.SkipQueued => unfinished.Any(item => !item.IsSubmitted),
            UnfinishedRunPolicy.Reject when unfinished.Length > 0 => throw new RunUnfinishedException(CreateView(unfinished[0])),
            _ => unfinished.Length > 0
        };
    }

    /// <summary>
    /// 停止一次运行，不等它退出。同一组中还没有开始的账号也不再开始；已经结束时不做任何事。
    /// </summary>
    /// <param name="runId">运行 ID</param>
    public async Task CancelAsync(string runId)
    {
        RunExecution? execution;
        lock (_gate)
        {
            execution = _executions.GetValueOrDefault(runId);
        }

        if (execution is not null)
        {
            await CancelAsync(execution).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 停止一个计划为全部账号的运行。
    /// </summary>
    /// <param name="runId">其中任意一次运行的 ID</param>
    public async Task CancelGroupAsync(string runId)
    {
        RunExecution[] executions;
        lock (_gate)
        {
            executions = _executions.GetValueOrDefault(runId) is { } execution
                ? _executions.Values.Where(item => item.Group == execution.Group).OrderBy(item => item.Slot is null).ToArray()
                : [];
        }

        foreach (var execution in executions)
        {
            await CancelAsync(execution).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 还没有结束的运行，按提交顺序排列。已经交给执行进程的，具体进度以执行进程的记录为准。
    /// </summary>
    public IReadOnlyList<PuloniaTaskRunView> GetUnfinished()
    {
        lock (_gate)
        {
            return _state.Groups.SelectMany(group => group.Runs).Where(run => run.Status is null)
                .Select(run => CreateView(_executions[run.RunId])).ToArray();
        }
    }

    /// <summary>
    /// 一次没有结束的运行属于哪个账号；已经结束时为 null。
    /// </summary>
    /// <param name="runId">运行 ID</param>
    public string? FindAccount(string runId)
    {
        lock (_gate)
        {
            return _executions.GetValueOrDefault(runId)?.Run.AccountId;
        }
    }

    /// <summary>
    /// 与一次运行同时提交、还没有结束的运行，按运行顺序排列；包括它自己。
    /// </summary>
    /// <param name="runId">运行 ID</param>
    public IReadOnlyList<string> GetGroup(string runId)
    {
        lock (_gate)
        {
            return _executions.GetValueOrDefault(runId)?.Group.Runs.Where(run => run.Status is null).Select(run => run.RunId).ToArray() ?? [];
        }
    }

    /// <summary>
    /// 读取当前的定时进度。返回的是副本。
    /// </summary>
    /// <param name="ct">取消令牌</param>
    internal async Task<IReadOnlyList<PuloniaTaskTriggerState>> ReadTriggersAsync(CancellationToken ct)
    {
        await _loaded.Task.WaitAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            return _state.Triggers.Select(item => item.Clone()).ToArray();
        }
    }

    /// <summary>
    /// 修改定时进度并保存。
    /// </summary>
    /// <param name="update">修改</param>
    internal Task UpdateTriggersAsync(Action<List<PuloniaTaskTriggerState>> update)
    {
        lock (_gate)
        {
            update(_state.Triggers);
        }

        return SaveAsync();
    }

    /// <summary>
    /// 用户确认退出软件：还没有开始的运行不再开始，下次启动时也不继续。已经在执行的随后由各进程停止。
    /// </summary>
    public async Task StopAsync()
    {
        RunExecution[] pending;
        lock (_gate)
        {
            pending = _executions.Values.Where(item => !item.IsSubmitted).ToArray();
            _executions.Clear();
            _state.Groups.Clear();
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        foreach (var execution in pending)
        {
            await ArchiveAsync(execution, new PuloniaRunResult(PuloniaTaskRunStatus.Cancelled, "BetterGI 已退出，没有开始。")).ConfigureAwait(false);
        }

        await SaveAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 停止工作。没有经过 <see cref="StopAsync"/> 时（例如 Windows 注销），保留还没有做完的运行，下次启动后继续处理。
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_loop is { } loop)
        {
            await loop.ConfigureAwait(false);
        }

        // 等正在写的状态文件写完，还在收尾的运行之后不再写
        await _saveGate.WaitAsync().ConfigureAwait(false);
        _isDisposed = true;
        _saveGate.Release();
    }

    /// <summary>
    /// 生成没有用过的运行 ID。
    /// </summary>
    private string CreateRunId(PuloniaRunGroup group)
    {
        while (true)
        {
            var runId = PuloniaId.NewRunId(_clock.GetLocalNow());
            lock (_gate)
            {
                if (_executions.ContainsKey(runId) || group.Runs.Any(run => run.RunId == runId))
                {
                    continue;
                }
            }

            if (!_store.HistoryExists(group.Request.PlanId, runId))
            {
                return runId;
            }
        }
    }

    /// <summary>
    /// 停止一次运行。
    /// </summary>
    private async Task CancelAsync(RunExecution execution)
    {
        bool isWaiting;
        lock (_gate)
        {
            isWaiting = execution.Slot is null;
            execution.IsCancelRequested = true;
        }

        if (execution.IsSubmitted)
        {
            await _host.CancelRunAsync(execution.Place!.Value, execution.Run.AccountId, execution.Run.RunId).ConfigureAwait(false);
        }
        else if (isWaiting)
        {
            await FinishAsync(execution, new PuloniaRunResult(PuloniaTaskRunStatus.Cancelled, "已取消，没有开始。")).ConfigureAwait(false);
        }
        else
        {
            await execution.Cancellation.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 停止这些账号所在的地方正在做的任务，让新的运行先做。被停下的那一组中，其他账号照常继续。停不下来时只是继续排队。
    /// </summary>
    /// <param name="accounts">账号</param>
    /// <param name="replaced">正在占用这些地方的运行</param>
    private async Task StopCurrentAsync(IReadOnlyList<string> accounts, IReadOnlyList<RunExecution> replaced)
    {
        try
        {
            foreach (var execution in replaced)
            {
                await CancelAsync(execution).ConfigureAwait(false);
            }

            // 不由运行调度管理的任务，例如独立任务
            foreach (var game in _host.GetAll().Where(game => game.State == GameState.Busy && accounts.Any(id => Locate(id).Slot == GetSlot(game))
                         && replaced.All(item => item.Slot != GetSlot(game))))
            {
                await _host.StopActivityAsync(game.AccountId).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "停止当前任务失败，新的运行等它做完再开始");
        }
    }

    /// <summary>
    /// 账号会在哪里运行：已经打开的在原处，否则在所选的地方。
    /// </summary>
    private (GamePlace Place, string Slot) Locate(string accountId)
    {
        var place = _host.GetAll().FirstOrDefault(game => game.AccountId == accountId && (game.IsOpen || game.IsReconnecting))?.Place
                    ?? _profiles.GetValueOrDefault(accountId)?.Place ?? GamePlace.Local;
        return (place, GetSlot(place, accountId));
    }

    /// <summary>
    /// 队列的键：本机和桌面分身各一条，网页版云原神每个账号一条。
    /// </summary>
    private static string GetSlot(GamePlace place, string accountId) => place == GamePlace.Cloud ? $"{place}:{accountId}" : place.ToString();

    /// <summary>
    /// 一个打开着的游戏占用的队列。
    /// </summary>
    private static string GetSlot(AccountGame game) => GetSlot(game.Place, game.AccountId);

    /// <summary>
    /// 账号名称，用于提示。
    /// </summary>
    private string GetName(string accountId) => _profiles.GetValueOrDefault(accountId)?.Name ?? "已删除的账号";

    /// <summary>
    /// 重新读取账号目录。
    /// </summary>
    private async Task ReadProfilesAsync(CancellationToken ct)
        => _profiles = (await _accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts.ToDictionary(account => account.Id, StringComparer.Ordinal);

    /// <summary>
    /// 保存当前状态。写不进去时只记录：正在进行的运行不受影响，只是意外退出后不能继续。
    /// </summary>
    private async Task SaveAsync()
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isDisposed)
            {
                return;
            }

            string json;
            lock (_gate)
            {
                json = PuloniaTaskJson.Write(_state);
            }

            await _store.SaveRunScheduleAsync(json).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "保存运行调度状态失败");
        }
        finally
        {
            _saveGate.Release();
        }
    }

    /// <summary>
    /// 唤醒调度循环；已经唤醒过时合并。
    /// </summary>
    private void Signal()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // 已经唤醒，还没有开始处理
        }
    }

    /// <summary>
    /// 通知状态变化。
    /// </summary>
    private void RaiseChanged() => Changed?.Invoke();

    /// <summary>
    /// 还没有结束的运行对外显示的内容。须在锁内调用。
    /// </summary>
    private PuloniaTaskRunView CreateView(RunExecution execution)
    {
        var accountId = execution.Run.AccountId;
        var place = execution.Place ?? Locate(accountId).Place;
        return new PuloniaTaskRunView(new PuloniaTaskRunRecord
        {
            Instance = GetInstanceKey(place, accountId),
            AccountId = accountId,
            RunId = execution.Run.RunId,
            Request = execution.Group.Request,
            PlanName = execution.Group.PlanName,
            Status = execution.IsSubmitted ? PuloniaTaskRunStatus.Running : PuloniaTaskRunStatus.Queued,
            Message = execution.IsSubmitted ? "正在执行。" : execution.Message,
            SubmittedAt = execution.Group.SubmittedAt
        }, isHistorical: false);
    }

    /// <summary>
    /// 执行记录中标明在哪里运行的键。
    /// </summary>
    private static string GetInstanceKey(GamePlace place, string accountId) => place switch
    {
        GamePlace.Desktop => PuloniaInstanceKey.ChildSession,
        GamePlace.Cloud => PuloniaInstanceKey.ForWebView(accountId),
        _ => PuloniaInstanceKey.Primary
    };

    /// <summary>
    /// 全部运行结束后要做的事。
    /// </summary>
    /// <param name="PlanId">计划 ID，执行前用它确认用户没有改主意</param>
    /// <param name="PlanName">计划名称，用于日志</param>
    /// <param name="Action">关机、关闭软件</param>
    private sealed record FinalAction(string PlanId, string PlanName, PuloniaCompletionAction Action);

    /// <summary>
    /// 一次没有结束的运行，只在内存中。除构造时确定的内容外都在 <see cref="_gate"/> 内修改。
    /// </summary>
    /// <param name="group">所属的一组运行</param>
    /// <param name="run">跨重启保留的内容</param>
    private sealed class RunExecution(PuloniaRunGroup group, PuloniaAccountRun run)
    {
        /// <summary>所属的一组运行。</summary>
        public PuloniaRunGroup Group { get; } = group;

        /// <summary>跨重启保留的内容。</summary>
        public PuloniaAccountRun Run { get; } = run;

        /// <summary>取消打开游戏或提交；已经交出的运行由执行进程停止。</summary>
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>正在等什么。</summary>
        public string Message { get; set; } = "正在排队。";

        /// <summary>占用的队列；还没有轮到时为 null。</summary>
        public string? Slot { get; set; }

        /// <summary>在哪里运行；还没有轮到时为 null。</summary>
        public GamePlace? Place { get; set; }

        /// <summary>执行进程已经接受，此后由它写执行记录。</summary>
        public bool IsSubmitted { get; set; }

        /// <summary>用户要求停止。</summary>
        public bool IsCancelRequested { get; set; }

        /// <summary>被要求“停止当前任务”的定时或快捷键停下，不是用户停止。</summary>
        public bool IsReplaced { get; set; }

        /// <summary>从什么时候开始等待用户登录；不需要登录时为 null。</summary>
        public DateTimeOffset? LoginSince { get; set; }
    }
}
