using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 界面对账号的游戏发起的操作：需要用户决定时询问，失败时提示。启动页、账号切换器、计划和独立任务都经过这里，
/// 因此同一种情况在各处的询问和提示相同。方法都在 UI 线程上调用。
/// </summary>
public sealed class AccountGameActions
{
    /// <summary>各账号的游戏。</summary>
    private readonly AccountGameService _games;

    /// <summary>计划的排队和执行。</summary>
    private readonly AccountRunScheduler _scheduler;

    /// <summary>账号目录，询问时显示账号名称。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>当前账号。</summary>
    private readonly IAccountConfigService _configs;

    /// <summary>日志。</summary>
    private readonly ILogger<AccountGameActions> _logger;

    /// <summary>
    /// 创建实例，并开始关注界面发起的运行有没有开始。
    /// </summary>
    /// <param name="games">各账号的游戏</param>
    /// <param name="scheduler">计划的排队和执行</param>
    /// <param name="accounts">账号目录</param>
    /// <param name="configs">当前账号</param>
    /// <param name="logger">日志</param>
    public AccountGameActions(AccountGameService games, AccountRunScheduler scheduler, IPuloniaAccountService accounts,
        IAccountConfigService configs, ILogger<AccountGameActions> logger)
    {
        _games = games;
        _scheduler = scheduler;
        _accounts = accounts;
        _configs = configs;
        _logger = logger;
        scheduler.Finished += OnRunFinished;
    }

    /// <summary>
    /// 有账号的游戏状态变化，或计划开始排队、轮到和结束，在任意线程上触发。
    /// </summary>
    public event Action? Changed
    {
        add
        {
            _games.Changed += value;
            _scheduler.Changed += value;
        }
        remove
        {
            _games.Changed -= value;
            _scheduler.Changed -= value;
        }
    }

    /// <summary>
    /// 当前账号变化，在任意线程上触发。
    /// </summary>
    public event EventHandler? CurrentAccountChanged
    {
        add => _accounts.CurrentAccountChanged += value;
        remove => _accounts.CurrentAccountChanged -= value;
    }

    /// <summary>
    /// 当前账号 ID。
    /// </summary>
    public string CurrentAccountId => _configs.CurrentAccountId;

    /// <summary>
    /// 一个账号打开着的游戏；没有打开时为 null。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public AccountGame? Find(string accountId) => _games.Find(accountId);

    /// <summary>
    /// 执行一个按钮对应的操作。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="action">操作</param>
    public Task ExecuteAsync(string accountId, GameActionKind action) => action switch
    {
        GameActionKind.Open => OpenAsync(accountId),
        GameActionKind.CancelOpen => RunAsync(() =>
        {
            _games.CancelOpen(accountId);
            return Task.CompletedTask;
        }),
        GameActionKind.StopActivity => RunAsync(() => _games.InvokeAsync(accountId, "activity.stop")),
        GameActionKind.Detach => RunAsync(_games.StopLocalAsync),
        GameActionKind.Login or GameActionKind.Show => RunAsync(() => _games.SetWindowVisibleAsync(accountId, true)),
        GameActionKind.Hide => RunAsync(() => _games.SetWindowVisibleAsync(accountId, false)),
        GameActionKind.Close => RunAsync(() => _games.CloseAsync(accountId)),
        GameActionKind.Reconnect => ReconnectAsync(accountId),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };

    /// <summary>
    /// 用户自己打开账号的游戏，等到能够操作；网页版云原神会直接显示窗口。启动页会显示失败原因，所以失败时不弹窗。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <returns>是否已经打开</returns>
    public Task<bool> OpenAsync(string accountId) => OpenAsync(accountId, null, () => _games.OpenAndShowAsync(accountId));

    /// <summary>
    /// 重新打开断开的游戏；断开时正在执行计划的，从当时的任务继续。
    /// </summary>
    private Task ReconnectAsync(string accountId)
        // 快速运行每次重新生成任务，没有可以继续的位置
        => _games.Find(accountId)?.Report.Interrupted is { PlanId: { } planId } interrupted && planId != PuloniaId.QuickRunPlanId
            ? StartRunAsync([accountId], interrupted.Name ?? T("任务"),
                new PuloniaTaskRequest { PlanId = planId, StartTaskAddress = interrupted.TaskAddress, Source = "ui" })
            : OpenAsync(accountId);

    /// <summary>
    /// 开始运行一个计划，没有打开的游戏会自动打开。只为一个账号运行时，有冲突先询问；
    /// 为多个账号运行可能需要很久，不询问，轮到时再切换。
    /// </summary>
    /// <param name="accountIds">账号 ID，按运行顺序排列</param>
    /// <param name="name">计划名称，用于询问和提示</param>
    /// <param name="request">运行请求</param>
    /// <param name="mode">多个账号的先后关系</param>
    /// <param name="plan">不保存的计划；为 null 时运行请求中指定的已保存计划</param>
    /// <returns>第一个账号的运行 ID；用户取消或失败时为 null，失败已经提示过</returns>
    public async Task<string?> StartRunAsync(IReadOnlyList<string> accountIds, string name, PuloniaTaskRequest request,
        PuloniaAccountRunMode mode = PuloniaAccountRunMode.Parallel, PuloniaTaskPlan? plan = null)
    {
        string? runId = null;
        await OpenAsync(accountIds[0], name, async () =>
        {
            if (accountIds.Count == 1)
            {
                await _games.PrepareAsync(accountIds[0]);
            }

            var runs = await _scheduler.SubmitAsync(new AccountRunRequest(request, accountIds) { Plan = plan, Mode = mode, IsAttended = true });
            runId = runs[0];
        });
        return runId;
    }

    /// <summary>
    /// 用户正在等的运行没有开始，例如游戏打不开时，弹窗说明原因。
    /// </summary>
    private void OnRunFinished(AccountRunFinished run)
    {
        if (run is { IsWatched: true, HasStarted: false } && run.Result.Status != PuloniaTaskRunStatus.Cancelled)
        {
            ExternalDispatch.RunInBackground(_logger, "提示运行没有开始", () => ExternalDispatch.OnUiAsync(() =>
                ThemedMessageBox.WarningAsync(run.Result.Message, string.Format(T("没有开始{0}"), run.PlanName))));
        }
    }

    /// <summary>
    /// 为账号做一件事：没有打开就先打开，有冲突时先询问。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="name">要做的事的名称，用于询问和提示</param>
    /// <param name="operation">操作 ID，与对外接口相同</param>
    /// <param name="arguments">操作的参数</param>
    /// <returns>是否已经开始；用户取消或失败时为 false，失败已经提示过</returns>
    public async Task<bool> StartAsync(string accountId, string name, string operation, object arguments)
        => await StartAsync(accountId, name, async () =>
        {
            await _games.InvokeAsync(accountId, operation, arguments);
            return operation;
        }) is not null;

    /// <summary>
    /// 打开游戏后开始做一件事。
    /// </summary>
    /// <typeparam name="T">结果类型</typeparam>
    /// <returns>开始后的结果；用户取消或失败时为 null</returns>
    private async Task<T?> StartAsync<T>(string accountId, string name, Func<Task<T>> start) where T : class
    {
        T? result = null;
        await OpenAsync(accountId, name, async () =>
        {
            // 本机的任务自己会在开始时打开游戏，这里只处理冲突
            await _games.PrepareToStartAsync(accountId);
            result = await start();
        });
        return result;
    }

    /// <summary>
    /// 停止一次运行，不论它在哪里执行；同时提交、还没有开始的其他账号也不再开始。
    /// </summary>
    /// <param name="runId">运行 ID</param>
    public Task CancelRunAsync(string runId) => RunAsync(() => _scheduler.CancelAsync(runId));

    /// <summary>
    /// 停止一次运行和与它同时提交的其他账号的运行。
    /// </summary>
    /// <param name="runId">其中任意一次运行的 ID</param>
    public Task CancelGroupAsync(string runId) => RunAsync(() => _scheduler.CancelGroupAsync(runId));

    /// <summary>
    /// 找到没有结束的运行所属的账号。
    /// </summary>
    /// <param name="runId">运行 ID</param>
    /// <returns>已经结束时为 null</returns>
    public string? FindOwner(string runId) => _scheduler.FindAccount(runId);

    /// <summary>
    /// 与一次运行同时提交的运行中，还有几个没有结束，包括它自己。
    /// </summary>
    /// <param name="runId">运行 ID</param>
    public int CountGroup(string runId) => _scheduler.GetGroup(runId).Count;

    /// <summary>
    /// 眼前的游戏所属的账号；焦点不在任何游戏上时为当前账号。
    /// </summary>
    public string GetFocusedAccountId() => GetFocusedGameAccountId() ?? CurrentAccountId;

    /// <summary>
    /// 键盘焦点所在的游戏属于哪个账号；焦点不在任何游戏上时为 null。
    /// </summary>
    public string? GetFocusedGameAccountId() => _games.FindFocusedAccountId();

    /// <summary>
    /// 启动停止快捷键：没有打开时打开，正在打开时取消，正在做任务时停止；本机同时不再操作游戏。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public Task ToggleAsync(string accountId)
    {
        var game = Find(accountId);
        return ExecuteAsync(accountId, game?.State switch
        {
            null or GameState.Closed => GameActionKind.Open,
            GameState.Opening or GameState.NeedsLogin => GameActionKind.CancelOpen,
            GameState.Lost => GameActionKind.Reconnect,
            _ => game.Place == GamePlace.Local ? GameActionKind.Detach : GameActionKind.StopActivity
        });
    }

    /// <summary>
    /// 暂停或继续账号正在做的任务；没有任务时不做任何事。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public Task TogglePauseAsync(string accountId) => Find(accountId)?.Report.Activity is { } activity
        ? RunAsync(() => _games.InvokeAsync(accountId, activity.IsPaused ? "activity.resume" : "activity.pause"))
        : Task.CompletedTask;

    /// <summary>
    /// 为账号运行旧调度器的配置组。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="names">配置组名称，按顺序执行</param>
    /// <param name="loop">是否循环执行</param>
    /// <param name="runLocally">账号在本机玩时的执行方法</param>
    public async Task RunScriptGroupsAsync(string accountId, IReadOnlyList<string> names, bool loop, Func<Task> runLocally)
    {
        var isLocal = false;
        var isReady = await OpenAsync(accountId, names.Count == 1 ? names[0] : T("配置组"), async () =>
        {
            isLocal = await _games.PrepareAsync(accountId) == GamePlace.Local;
            if (!isLocal)
            {
                await _games.OpenAsync(accountId);
                await _games.StartScriptGroupsAsync(accountId, new ScriptGroupRunRequest(names, loop));
            }
        });
        if (isReady && isLocal)
        {
            await runLocally();
        }
    }

    /// <summary>
    /// 截取账号的游戏画面，用于预览。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="maxWidth">图片最大宽度</param>
    /// <returns>JPEG 图片；现在不能截图时为 null</returns>
    public async Task<byte[]?> CaptureAsync(string accountId, int maxWidth)
    {
        try
        {
            return (await _games.InvokeAsync<ExternalImage>(accountId, "runtime.screenshot", new ScreenshotRequest(maxWidth)))?.Bytes;
        }
        catch (Exception exception)
        {
            // 刚关闭、正在切换画面等，下一次再截
            _logger.LogTrace(exception, "截取预览画面失败");
            return null;
        }
    }

    /// <summary>
    /// 打开网页版云原神的视频流画面，用于预览。
    /// </summary>
    /// <param name="accountId">在网页版云原神玩的账号 ID</param>
    /// <returns>画面，由调用方释放；现在没有视频流时为 null</returns>
    public async Task<WebPageVideoView?> OpenVideoAsync(string accountId)
    {
        try
        {
            return await _games.OpenVideoAsync(accountId);
        }
        catch (Exception exception)
        {
            // 刚关闭、正在换页面等，下一次再打开
            _logger.LogTrace(exception, "打开网页版云原神的视频流画面失败");
            return null;
        }
    }

    /// <summary>
    /// 本机的游戏窗口是否已最小化。
    /// </summary>
    public bool IsLocalGameMinimized => _games.IsLocalGameMinimized;

    /// <summary>
    /// 执行需要占用一个地方的操作，有冲突时询问用户，处理后重试。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="name">要做的事的名称；只是打开游戏时为 null</param>
    /// <param name="open">操作</param>
    /// <returns>是否成功</returns>
    private async Task<bool> OpenAsync(string accountId, string? name, Func<Task> open)
    {
        while (true)
        {
            try
            {
                await open();
                return true;
            }
            catch (GameConflictException conflict)
            {
                if (!await ResolveConflictAsync(accountId, conflict, name))
                {
                    return false;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "打开游戏或开始任务失败");
                if (name is not null || exception is not InvalidOperationException)
                {
                    await ThemedMessageBox.WarningAsync(exception.GetBaseException().Message,
                        name is null ? T("没有打开成功") : string.Format(T("没有开始{0}"), name));
                }

                return false;
            }
        }
    }

    /// <summary>
    /// 询问并处理冲突。
    /// </summary>
    /// <returns>是否已经让出位置；用户取消时为 false</returns>
    private async Task<bool> ResolveConflictAsync(string accountId, GameConflictException conflict, string? name)
    {
        var occupant = conflict.Occupant;
        var names = await GetNamesAsync();
        var target = names.GetValueOrDefault(accountId, "");
        var place = GamePlaceText.GetName(conflict.Place);

        // 1. 同一个账号开在别处
        if (occupant.AccountId == accountId)
        {
            var current = GamePlaceText.GetName(occupant.Place);
            var title = names.Count > 1 ? string.Format(T("{0}正在{1}玩"), target, current) : string.Format(T("正在{0}玩"), current);
            if (!await ThemedMessageBox.ConfirmAsync(string.Format(T("同一个账号不能在两处登录，改到{0}会关闭{1}。"), place, current), title,
                    string.Format(T("改到{0}"), place)))
            {
                return false;
            }

            await _games.CloseAsync(accountId);
            return true;
        }

        // 2. 别的账号占着这个地方
        var occupantName = names.GetValueOrDefault(occupant.AccountId, "");
        var question = occupant.Report.Activity is { Name: { } running }
            ? string.Format(T("{0}正在做{1}，换成{2}会停止它。"), occupantName, running, target)
            : name is null
                ? string.Format(T("要换成{0}吗？"), target)
                : string.Format(T("要换成{0}，再开始{1}吗？"), target, name);
        if (!await ThemedMessageBox.ConfirmAsync(question, string.Format(T("{0}登录的是{1}"), place, occupantName),
                string.Format(name is null ? T("换成{0}") : T("换成{0}并开始"), target)))
        {
            return false;
        }

        // 本机的游戏不用关闭，任务开始时按登录资料切换账号；桌面分身留给换上的账号用
        await (occupant.Place == GamePlace.Local ? _games.StopLocalAsync() : _games.CloseAsync(occupant.AccountId, keepsDesktop: true));
        return true;
    }

    /// <summary>
    /// 各账号的名称，键为账号 ID。
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> GetNamesAsync()
        => (await _accounts.LoadAccountsAsync()).Accounts.ToDictionary(account => account.Id, account => account.Name);

    /// <summary>
    /// 执行操作，失败时提示。
    /// </summary>
    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 用户已经取消或关闭
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "操作游戏失败");
            await ThemedMessageBox.WarningAsync(exception.GetBaseException().Message, T("操作没有完成"));
        }
    }

    /// <summary>翻译界面文字。</summary>
    private static string T(string text) => I18nService.Instance.Translate(text);
}
