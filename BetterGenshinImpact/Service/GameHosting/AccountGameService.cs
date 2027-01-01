using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Instance.MessageHandlers;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;
using ActivityKind = BetterGenshinImpact.Service.ExternalAccess.Operations.ActivityKind;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 主程序中各账号的游戏：打开、关闭、重新连接、执行操作，并汇总状态。
/// 界面、对外接口和 AI 助手都只说“哪个账号做什么”，由这里决定在本机直接执行，还是转给后台进程，
/// 见 Docs/design/account-first.md 第 3 节。
/// </summary>
/// <param name="accounts">账号目录，决定在哪里玩</param>
/// <param name="configs">当前账号与设置落盘通知</param>
/// <param name="runtime">本机游戏</param>
/// <param name="entry">打开并进入本机游戏</param>
/// <param name="localReporter">本机游戏的状态</param>
/// <param name="tasks">本机的任务计划</param>
/// <param name="operations">本机执行的操作；操作类很多，首次使用时才创建</param>
/// <param name="settings">设置，在后台进程开始做事之前保存</param>
/// <param name="processes">与后台进程的通信</param>
/// <param name="childSession">桌面分身的会话和窗口</param>
/// <param name="logger">日志</param>
public sealed class AccountGameService(IPuloniaAccountService accounts, IAccountConfigService configs, GameRuntimeService runtime, GameEntryService entry,
    GameReporter localReporter, IPuloniaTaskService tasks, Lazy<ExternalOperationRegistry> operations, IConfigService settings, BackgroundProcessHub processes,
    ChildSessionService childSession, ILogger<AccountGameService> logger) : IAccountRunHost, IAccountOperationHost
{
    /// <summary>
    /// 等待后台进程启动并连接的上限。
    /// </summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 等待后台进程正常退出的上限，超过后强制结束。
    /// </summary>
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// 桌面分身转交计划快捷键时使用的名称前缀，完整形式为 <c>plan/计划 ID/触发器 ID</c>。
    /// </summary>
    internal const string PlanHotkeyPrefix = "plan";

    /// <summary>
    /// 检查进程是否已经退出的间隔。
    /// </summary>
    private static readonly TimeSpan ExitCheckInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 保护 <see cref="_games"/> 和 <see cref="_local"/>。
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// 在桌面分身和网页版云原神中打开的游戏，键为账号 ID。
    /// </summary>
    private readonly Dictionary<string, RemoteGame> _games = new(StringComparer.Ordinal);

    /// <summary>
    /// 本机的游戏；没有打开时为 null。
    /// </summary>
    private AccountGame? _local;

    /// <summary>
    /// 上次在本机游戏里认出的账号，用于发现用户换了账号。
    /// </summary>
    private string? _localLoginAccountId;

    /// <summary>
    /// 正在打开的本机游戏，用于取消。
    /// </summary>
    private CancellationTokenSource? _localOpening;

    /// <summary>
    /// 有账号的游戏状态变化，在任意线程上触发。
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// 桌面分身里按下了某个计划的快捷键，参数依次为计划 ID、触发器 ID 和分身里的账号；在通信线程上触发。
    /// </summary>
    public event Action<string, string, string>? PlanHotkeyPressed;

    /// <summary>
    /// 桌面分身窗口是否显示着。
    /// </summary>
    private bool _isDesktopVisible;

    /// <summary>
    /// 桌面分身是否停在输入 Windows 密码的界面。
    /// </summary>
    private bool _isDesktopLocked;

    /// <summary>
    /// 开始监听本机、后台进程和设置的变化。主程序启动时调用一次。
    /// </summary>
    public void Start()
    {
        localReporter.Changed += OnLocalChanged;
        processes.Connected += OnConnected;
        processes.Disconnected += OnDisconnected;
        processes.StateReceived += OnStateReceived;
        processes.HotkeyReceived += OnHotkeyReceived;
        childSession.StateChanged += OnDesktopStateChanged;
        childSession.SessionClosing += OnDesktopClosing;
        configs.Saved += () => _ = processes.NotifySettingsChangedAsync();
        accounts.AccountsChanged += OnAccountsChanged;
        OnLocalChanged();
        foreach (var endpoint in processes.GetConnected())
        {
            OnConnected(endpoint);
        }
    }

    /// <summary>
    /// 打开着的全部游戏，包括连接断开、可以重新连接的。
    /// </summary>
    public IReadOnlyList<AccountGame> GetAll()
    {
        lock (_gate)
        {
            var games = _games.Values.Select(game => game.Snapshot);
            return _local is null ? [.. games] : [_local, .. games];
        }
    }

    /// <summary>
    /// 一个账号打开着的游戏。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <returns>没有打开时为 null；打开失败时保留失败原因，直到再次打开</returns>
    public AccountGame? Find(string accountId)
    {
        lock (_gate)
        {
            return _local?.AccountId == accountId ? _local : _games.GetValueOrDefault(accountId)?.Snapshot;
        }
    }

    /// <summary>
    /// 键盘焦点所在的游戏属于哪个账号。桌面分身获得焦点时，按键由分身里的后台进程处理，不会用到这里。
    /// </summary>
    /// <returns>焦点不在本机原神和网页版云原神窗口上时为 null</returns>
    public string? FindFocusedAccountId()
    {
        var foreground = User32.GetForegroundWindow();
        if (runtime.Current is { } current && current.Window.Handle == foreground.DangerousGetHandle())
        {
            lock (_gate)
            {
                return _local?.AccountId;
            }
        }

        User32.GetWindowThreadProcessId(foreground, out var processId);
        lock (_gate)
        {
            return _games.Values.FirstOrDefault(game => game.Snapshot.Place == GamePlace.Cloud && game.Endpoint?.ProcessId == processId)?.AccountId;
        }
    }

    /// <summary>
    /// 确认账号可以在所选的地方打开，不做任何改变。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>账号所选的地方</returns>
    /// <exception cref="GameConflictException">账号正开在别处，或这个地方被别的账号占着</exception>
    public async Task<GamePlace> PrepareAsync(string accountId, CancellationToken ct = default)
    {
        var place = await GetPlaceAsync(accountId, ct).ConfigureAwait(false);
        RequireNoConflict(accountId, place);
        return place;
    }

    /// <summary>
    /// 在账号所选的地方打开游戏，等到能够操作后返回。已经打开时直接返回。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="ct">取消打开</param>
    /// <exception cref="GameConflictException">账号正开在别处，或这个地方被别的账号占着</exception>
    /// <exception cref="InvalidOperationException">打开失败，信息可以直接展示</exception>
    /// <exception cref="OperationCanceledException">用户取消，或打开期间被关闭</exception>
    public Task OpenAsync(string accountId, CancellationToken ct = default)
        => OpenAsync(accountId, IsOtherOpen(accountId), ct);

    /// <summary>
    /// 用户自己点了“启动”：与 <see cref="OpenAsync(string, CancellationToken)"/> 相同，并在网页版云原神打开时直接显示它的窗口。
    /// 任务和对外接口打开的留在后台，不打断用户。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public Task OpenAndShowAsync(string accountId) => OpenAsync(accountId, IsOtherOpen(accountId), showsCloudWindow: true, CancellationToken.None);

    /// <inheritdoc />
    public Task OpenAsync(string accountId, bool isOtherPlaying, CancellationToken ct)
        => OpenAsync(accountId, isOtherPlaying, showsCloudWindow: false, ct);

    /// <summary>
    /// 是否有别的账号正开着游戏。
    /// </summary>
    private bool IsOtherOpen(string accountId) => GetAll().Any(game => game.IsOpen && game.AccountId != accountId);

    /// <summary>
    /// 打开游戏，等到能够操作后返回。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="isOtherPlaying">是否有别的账号正在另一处玩</param>
    /// <param name="showsCloudWindow">新打开网页版云原神时是否显示它的窗口</param>
    /// <param name="ct">取消打开</param>
    private async Task OpenAsync(string accountId, bool isOtherPlaying, bool showsCloudWindow, CancellationToken ct)
    {
        var place = await PrepareAsync(accountId, ct).ConfigureAwait(false);
        if (Find(accountId) is { State: GameState.Ready or GameState.Busy, IsReconnecting: false })
        {
            return;
        }

        // 没有登录资料时不能提前换账号，照常进入，之后再核对。网页版云原神各登录各的，不需要换
        var switchTo = isOtherPlaying && place != GamePlace.Cloud
                       && (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts
                       .Any(account => account.Id == accountId && account.CanSwitchTo)
            ? accountId
            : null;
        if (place == GamePlace.Local)
        {
            await OpenLocalAsync(accountId, switchTo, ct).ConfigureAwait(false);
            return;
        }

        RemoteGame game;
        lock (_gate)
        {
            if (_games.TryGetValue(accountId, out var existing) && existing.Snapshot is { State: GameState.Opening or GameState.NeedsLogin })
            {
                throw new InvalidOperationException("正在打开游戏。");
            }

            if (existing is { Snapshot.IsReconnecting: true })
            {
                throw new InvalidOperationException("正在重新连接后台进程，请稍候。");
            }

            // 桌面分身已改由这个账号使用，不再保留别的账号断开时的记录
            foreach (var other in _games.Values.Where(item => item.AccountId != accountId && place == GamePlace.Desktop
                                                              && item.Snapshot.Place == place).ToArray())
            {
                _games.Remove(other.AccountId);
            }

            // 连接断开的网页版云原神沿用原来的进程，由它换一个新页面
            game = existing ?? new RemoteGame(accountId, place);
            _games[accountId] = game;
            game.BeginOpen(ct);
        }

        RaiseChanged();
        try
        {
            await OpenRemoteAsync(game, switchTo, showsCloudWindow).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await CloseRemoteAsync(game, closeDesktop: true).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "打开游戏失败");
            var message = exception.GetBaseException().Message;
            await CloseRemoteAsync(game, closeDesktop: false).ConfigureAwait(false);
            lock (_gate)
            {
                game.EndOpen();
                game.Snapshot = new AccountGame(accountId, place, GameReport.Closed with { Error = message });
                _games.TryAdd(accountId, game);
            }

            RaiseChanged();
            throw new InvalidOperationException(message, exception);
        }
        finally
        {
            lock (_gate)
            {
                game.EndOpen();
            }

            RaiseChanged();
        }
    }

    /// <summary>
    /// 取消正在进行的打开；没有时不做任何事。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public void CancelOpen(string accountId)
    {
        CancellationTokenSource? opening;
        bool isLocal;
        lock (_gate)
        {
            isLocal = _local?.AccountId == accountId;
            opening = isLocal ? _localOpening : _games.GetValueOrDefault(accountId)?.Opening;
        }

        if (opening is not null)
        {
            opening.Cancel();
        }
        else if (isLocal && (runtime.IsStarting || runtime.Current is { IsEntering: true }))
        {
            // 由任务或手动选择窗口发起的打开，没有经过这里
            _ = runtime.StopAsync();
        }
    }

    /// <summary>
    /// 关闭账号的游戏，正在做的任务随之停止；没有打开时不做任何事。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="keepsDesktop">在桌面分身里玩时，只结束后台进程，保留分身给下一个账号用；否则一并注销</param>
    public async Task CloseAsync(string accountId, bool keepsDesktop = false)
    {
        CancelOpen(accountId);
        RemoteGame? game;
        lock (_gate)
        {
            game = _games.GetValueOrDefault(accountId);
        }

        if (game is not null)
        {
            await CloseRemoteAsync(game, closeDesktop: !keepsDesktop).ConfigureAwait(false);
        }
        else if (Find(accountId) is not null)
        {
            if (runtime.IsRunning)
            {
                await ExternalDispatch.OnUiAsync(() => runtime.CloseGameAsync()).ConfigureAwait(false);
            }

            await StopLocalAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 本机停止截图和任务，但不关闭游戏。
    /// </summary>
    public async Task StopLocalAsync()
    {
        await runtime.StopAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _local = null;
        }

        ApplyLocalSettings();
        OnLocalChanged();
    }

    /// <summary>
    /// 显示或收起游戏画面。本机没有单独的画面窗口，显示时把游戏切到前台。在 UI 线程上调用。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="isVisible">是否显示</param>
    public async Task SetWindowVisibleAsync(string accountId, bool isVisible)
    {
        RemoteGame? game;
        lock (_gate)
        {
            game = _games.GetValueOrDefault(accountId);
        }

        if (game is null)
        {
            if (isVisible && runtime.Current is { } current)
            {
                SystemControl.RestoreWindow(current.Window.Handle);
                SystemControl.ActivateWindow(current.Window.Handle);
            }
        }
        else if (game.Snapshot.Place == GamePlace.Desktop)
        {
            if (isVisible)
            {
                childSession.ShowWindow();
            }
            else
            {
                childSession.HideWindow();
            }
        }
        else if (game.Endpoint is { } endpoint)
        {
            // 用户刚点了按钮，本进程有权把前台交给网页版云原神窗口
            User32.AllowSetForegroundWindow((uint)endpoint.ProcessId);
            await processes.SetWindowVisibleAsync(endpoint, isVisible).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 本机的游戏窗口是否已最小化，此时取不到画面。
    /// </summary>
    public bool IsLocalGameMinimized => runtime.Current?.Window.IsMinimized == true;

    /// <summary>
    /// 打开网页版云原神的视频流画面，用于预览。画面直接从共享内存读取，后台进程不需要逐帧处理。
    /// </summary>
    /// <param name="accountId">在网页版云原神玩的账号 ID，它的游戏必须已经打开</param>
    /// <returns>画面，由调用方释放；改用 WGC 截图等没有视频流时为 null</returns>
    /// <exception cref="ExternalAccessException">没有打开，或后台进程无法提供</exception>
    public async Task<WebPageVideoView?> OpenVideoAsync(string accountId)
    {
        var response = await InvokeRemoteAsync(accountId, BackgroundGameHost.ShareVideoOperation,
            JsonSerializer.Serialize(Environment.ProcessId, ExternalAccessJson.WriteOptions), CancellationToken.None).ConfigureAwait(false);
        var section = JsonSerializer.Deserialize<long>(response.Result!, ExternalAccessJson.WriteOptions);
        return section == 0 ? null : new WebPageVideoView((nint)section);
    }

    /// <inheritdoc />
    public bool IsLocalGameRunning => runtime.IsRunning || SystemControl.FindGenshinImpactHandle() != 0;

    /// <inheritdoc />
    public Task SubmitRunAsync(GamePlace place, RunSubmission submission, CancellationToken ct)
        => place == GamePlace.Local
            ? tasks.EnqueueAsync(submission.Request, submission.Context, submission.ReadPlan(), ct)
            : InvokeRemoteAsync(submission.Context.AccountId!, BackgroundGameHost.RunOperation,
                JsonSerializer.Serialize(submission, ExternalAccessJson.WriteOptions), ct);

    /// <inheritdoc />
    public async Task<PuloniaRunResult?> WaitRunAsync(GamePlace place, string accountId, string runId, CancellationToken ct)
    {
        if (place == GamePlace.Local)
        {
            var run = await tasks.WaitForCompletionAsync(runId, ct).ConfigureAwait(false);
            return new PuloniaRunResult(run.Status, run.Message);
        }

        while (true)
        {
            try
            {
                var response = await InvokeRemoteAsync(accountId, BackgroundGameHost.WaitRunOperation,
                    JsonSerializer.Serialize(runId, ExternalAccessJson.WriteOptions), ct).ConfigureAwait(false);
                return JsonSerializer.Deserialize<PuloniaRunResult>(response.Result!, ExternalAccessJson.WriteOptions);
            }
            catch (ExternalAccessException exception) when (exception.InnerException is InstanceRequestException)
            {
                // 后台进程没有这次运行，说明它已经重新启动过
                logger.LogDebug(exception, "后台进程没有运行 {RunId}", runId);
                return null;
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                // 连接断开不等于运行中断，进程还在时等它重新连接
                logger.LogDebug(exception, "等待运行 {RunId} 时连接断开", runId);
                await Task.Delay(ExitCheckInterval, ct).ConfigureAwait(false);
                if (Find(accountId) is null or { IsReconnecting: false, State: GameState.Closed or GameState.Lost })
                {
                    return null;
                }
            }
        }
    }

    /// <inheritdoc />
    public Task CancelRunAsync(GamePlace place, string accountId, string runId)
        => place == GamePlace.Local
            ? tasks.RequestCancelAsync(runId)
            : InvokeRemoteAsync(accountId, BackgroundGameHost.CancelRunOperation,
                JsonSerializer.Serialize(runId, ExternalAccessJson.WriteOptions), CancellationToken.None);

    /// <inheritdoc />
    public Task StopActivityAsync(string accountId) => InvokeAsync(accountId, "activity.stop");

    /// <summary>
    /// 让账号的后台进程开始执行旧调度器的配置组，不等待执行完。
    /// </summary>
    /// <param name="accountId">不在本机玩的账号 ID，它的游戏必须已经打开</param>
    /// <param name="request">要执行的配置组</param>
    /// <exception cref="ExternalAccessException">提交失败，信息可以直接展示</exception>
    public Task StartScriptGroupsAsync(string accountId, ScriptGroupRunRequest request)
        => InvokeRemoteAsync(accountId, BackgroundGameHost.RunScriptGroupsOperation,
            JsonSerializer.Serialize(request, ExternalAccessJson.WriteOptions), CancellationToken.None);

    /// <summary>
    /// 对账号的游戏执行一个操作，不关心结果。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="operation">操作 ID，与对外接口相同</param>
    /// <param name="arguments">参数对象；没有参数时为 null</param>
    /// <param name="ct">取消等待</param>
    public Task InvokeAsync(string accountId, string operation, object? arguments = null, CancellationToken ct = default)
        => InvokeAsync<object>(accountId, operation, arguments, ct);

    /// <summary>
    /// 对账号的游戏执行一个操作并取得结果。在本机玩的账号直接在主程序执行，其他账号转给它的后台进程。
    /// </summary>
    /// <typeparam name="T">结果类型；图片为 <see cref="ExternalImage"/></typeparam>
    /// <param name="accountId">账号 ID</param>
    /// <param name="operation">操作 ID，与对外接口相同</param>
    /// <param name="arguments">参数对象；没有参数时为 null</param>
    /// <param name="ct">取消等待；已经开始的操作不会因此停止</param>
    /// <returns>操作的结果；操作没有返回数据时为 null</returns>
    /// <exception cref="ExternalAccessException">操作失败，信息可以直接展示</exception>
    public async Task<T?> InvokeAsync<T>(string accountId, string operation, object? arguments = null, CancellationToken ct = default)
        where T : class
    {
        var json = arguments is null ? [] : JsonSerializer.SerializeToNode(arguments, arguments.GetType(), ExternalAccessJson.WriteOptions)!.AsObject();
        return await InvokeAsync(accountId, operation, typeof(T), json, ct).ConfigureAwait(false) as T;
    }

    /// <inheritdoc />
    Task<object?> IAccountOperationHost.InvokeAsync(string accountId, ExternalOperation operation, JsonObject arguments, CancellationToken ct)
        => InvokeAsync(accountId, operation.Id, operation.ResultType, arguments, ct);

    /// <inheritdoc />
    public bool IsOpen(string accountId) => Find(accountId) is { IsOpen: true };

    /// <inheritdoc />
    public async Task PrepareToStartAsync(string accountId, CancellationToken ct = default)
    {
        if (await PrepareAsync(accountId, ct).ConfigureAwait(false) != GamePlace.Local)
        {
            await OpenAsync(accountId, ct).ConfigureAwait(false);
            return;
        }

        // 本机的任务自己会在开始时打开游戏，但使用的是窗口当前账号的设置
        if (accountId == configs.CurrentAccountId || Find(accountId) is { State: GameState.Ready or GameState.Busy })
        {
            return;
        }

        // 接口和命令行可能指定窗口没有显示的账号：先打开并换好登录，设置也随之换成它的
        await OpenAsync(accountId, isOtherPlaying: true, ct).ConfigureAwait(false);
        if (!IsOpen(accountId))
        {
            throw new InvalidOperationException("本机的游戏登录的是别的账号，请先换成这个账号。");
        }
    }

    /// <summary>
    /// 在账号的游戏所在的地方执行一个操作。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="resultType">结果类型；没有返回数据时为 null</param>
    /// <param name="arguments">参数</param>
    /// <param name="ct">取消等待</param>
    private async Task<object?> InvokeAsync(string accountId, string operation, Type? resultType, JsonObject arguments, CancellationToken ct)
    {
        if (await GetActualPlaceAsync(accountId, ct).ConfigureAwait(false) == GamePlace.Local)
        {
            return await operations.Value.InvokeAsync(operation, arguments, new ExternalAccount(accountId), ct).ConfigureAwait(false);
        }

        var response = await InvokeRemoteAsync(accountId, operation, arguments.ToJsonString(), ct).ConfigureAwait(false);
        if (response.Image is { } image)
        {
            return new ExternalImage(image, response.ImageType!, response.ImageDescription);
        }

        return response.Result is null || resultType is null ? null : JsonSerializer.Deserialize(response.Result, resultType, ExternalAccessJson.WriteOptions);
    }

    /// <summary>
    /// 让账号的后台进程执行一个操作。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="arguments">参数的 JSON</param>
    /// <param name="ct">取消等待</param>
    /// <exception cref="ExternalAccessException">没有打开，或操作失败</exception>
    private async Task<InvokeResponse> InvokeRemoteAsync(string accountId, string operation, string arguments, CancellationToken ct)
    {
        InstanceEndpoint? endpoint;
        lock (_gate)
        {
            endpoint = _games.GetValueOrDefault(accountId)?.Endpoint;
        }

        if (endpoint is null)
        {
            throw new ExternalAccessException(ExternalErrorCodes.RuntimeNotRunning, "游戏没有打开。");
        }

        if (BackgroundGameHost.IsStartOperation(operation))
        {
            settings.Flush();
        }

        try
        {
            return await processes.InvokeAsync(endpoint, operation, arguments, ct).ConfigureAwait(false);
        }
        catch (InstanceRequestException exception)
        {
            throw new ExternalAccessException(exception.Code, exception.Message, innerException: exception);
        }
    }

    /// <summary>
    /// 是否有账号正在桌面分身里玩。
    /// </summary>
    public bool HasDesktopGame => GetAll().Any(game => game.Place == GamePlace.Desktop);

    /// <summary>
    /// 说明哪些账号还有没做完的任务，例如“大号和小号还在运行”；只有一个账号时不出现账号名称。
    /// </summary>
    /// <param name="waitingAccounts">还有运行没有开始的账号</param>
    /// <returns>没有任务时为 null</returns>
    public async Task<string?> DescribeRunningAsync(IEnumerable<string> waitingAccounts)
    {
        var running = GetAll().Where(game => game.State == GameState.Busy).Select(game => game.AccountId).Union(waitingAccounts).ToArray();
        if (running.Length == 0)
        {
            return null;
        }

        var names = (await accounts.LoadAccountsAsync().ConfigureAwait(false)).Accounts.ToDictionary(account => account.Id, account => account.Name);
        return names.Count > 1
            ? string.Format(I18nService.Instance.Translate("{0}还在运行"),
                string.Join(I18nService.Instance.Translate("和"), running.Select(id => names.GetValueOrDefault(id))))
            : I18nService.Instance.Translate("还有任务在运行");
    }

    /// <summary>
    /// 退出软件前关闭全部后台进程。
    /// </summary>
    public async Task CloseAllRemoteAsync()
    {
        RemoteGame[] games;
        lock (_gate)
        {
            games = [.. _games.Values];
        }

        await Task.WhenAll(games.Select(game => CloseRemoteAsync(game, closeDesktop: true))).ConfigureAwait(false);
    }

    /// <summary>
    /// 游戏打开着时为实际所在的地方，否则为账号所选的地方。
    /// </summary>
    private async Task<GamePlace> GetActualPlaceAsync(string accountId, CancellationToken ct)
        => Find(accountId) is { IsOpen: true } opened ? opened.Place : await GetPlaceAsync(accountId, ct).ConfigureAwait(false);

    /// <summary>
    /// 账号所选的地方。
    /// </summary>
    private async Task<GamePlace> GetPlaceAsync(string accountId, CancellationToken ct)
        => (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts.FirstOrDefault(account => account.Id == accountId)?.Place
           ?? throw new InvalidOperationException("账号不存在，可能已被删除。");

    /// <summary>
    /// 同一个账号只在一处打开；本机和桌面分身各只有一个，不能同时给两个账号用。
    /// </summary>
    private void RequireNoConflict(string accountId, GamePlace place)
    {
        foreach (var game in GetAll().Where(game => game.IsOpen || game.IsReconnecting))
        {
            var isSameAccountElsewhere = game.AccountId == accountId && game.Place != place;
            var isPlaceTaken = game.AccountId != accountId && game.Place == place && place != GamePlace.Cloud
                               && game.State != GameState.Lost;
            if (isSameAccountElsewhere || isPlaceTaken)
            {
                throw new GameConflictException(game, place);
            }
        }
    }

    /// <summary>
    /// 打开本机游戏。
    /// </summary>
    private async Task OpenLocalAsync(string accountId, string? switchTo, CancellationToken ct)
    {
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate)
        {
            _localOpening = opening;
            _local = new AccountGame(accountId, GamePlace.Local, GameReport.Closed with { IsStarting = true });
        }

        ApplyLocalSettings();
        RaiseChanged();

        // 状态汇总稍后才会更新，先写入结果，避免界面短暂显示成没有打开
        AccountGame? result = null;
        try
        {
            await entry.OpenAsync(switchTo, opening.Token).ConfigureAwait(false);
            result = new AccountGame(accountId, GamePlace.Local, GameReport.Closed with { IsRunning = true });
        }
        catch (InvalidOperationException exception)
        {
            result = new AccountGame(accountId, GamePlace.Local, GameReport.Closed with { Error = exception.Message });
            throw;
        }
        finally
        {
            lock (_gate)
            {
                _localOpening = null;
                // 进入后可能已经认出是别的账号
                _local = result is not null && _local is { IsOpen: true } identified ? result with { AccountId = identified.AccountId } : result;
            }

            ApplyLocalSettings();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 启动后台进程，再让它打开游戏。
    /// </summary>
    private async Task OpenRemoteAsync(RemoteGame game, string? switchTo, bool showsCloudWindow)
    {
        var ct = game.Opening!.Token;
        if (game.Endpoint is null)
        {
            var connected = game.WaitConnectedAsync();
            if (game.Snapshot.Place == GamePlace.Desktop)
            {
                await StartDesktopAsync(ct).ConfigureAwait(false);
                await ExternalDispatch.OnUiAsync(() => childSession.LaunchBackgroundProcessAsync(game.AccountId)).ConfigureAwait(false);
            }
            else
            {
                StartCloudProcess(game.AccountId);
            }

            try
            {
                await connected.WaitAsync(ConnectTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException exception)
            {
                throw new InvalidOperationException("后台进程没有在规定时间内启动，详情见日志。", exception);
            }

            // 重新连接时沿用原来的进程，不会走到这里，窗口保持断开前是否显示
            if (showsCloudWindow && game.Snapshot.Place == GamePlace.Cloud)
            {
                // 与打开同时进行：显示失败不影响进入游戏，用户还可以点“显示画面”
                ExternalDispatch.RunInBackground(logger, "显示网页版云原神窗口", () => SetWindowVisibleAsync(game.AccountId, true));
            }
        }

        await processes.InvokeAsync(game.Endpoint!, BackgroundGameHost.OpenOperation,
            JsonSerializer.Serialize(switchTo, ExternalAccessJson.WriteOptions), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 启动并连接桌面分身。
    /// </summary>
    private async Task StartDesktopAsync(CancellationToken ct)
    {
        await ExternalDispatch.OnUiAsync(() => childSession.StartAsync(hideAfterLogin: true)).WaitAsync(ct).ConfigureAwait(false);
        if (childSession is not { ConnectedState: 1, ChildSessionId: not null })
        {
            throw new InvalidOperationException(childSession.LastConnectionError ?? "没有连接到桌面分身。");
        }
    }

    /// <summary>
    /// 启动网页版云原神的后台进程。
    /// </summary>
    private static void StartCloudProcess(string accountId)
    {
        var (fileName, arguments) = BackgroundProcessArguments.Create(BetterGiInstanceType.WebView, accountId);
        var startInfo = new ProcessStartInfo(fileName) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("启动网页版云原神失败。");
    }

    /// <summary>
    /// 结束后台进程并等到它退出，之后才允许再次打开同一个账号。
    /// </summary>
    /// <param name="game">要关闭的游戏</param>
    /// <param name="closeDesktop">是否同时注销桌面分身；打开失败时保留，方便查看原因和重试</param>
    private async Task CloseRemoteAsync(RemoteGame game, bool closeDesktop)
    {
        InstanceEndpoint? endpoint;
        lock (_gate)
        {
            game.Snapshot = game.Snapshot with { IsClosing = true };
            endpoint = game.Endpoint;
        }

        RaiseChanged();
        if (endpoint is not null)
        {
            try
            {
                await processes.ExitAsync(endpoint).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
            {
                logger.LogDebug(exception, "请求后台进程退出失败，等待后强制结束");
            }

            await WaitExitAsync(endpoint.ProcessId).ConfigureAwait(false);
        }

        if (closeDesktop && game.Snapshot.Place == GamePlace.Desktop)
        {
            // 还在连接时同样要停止连接；只会注销由本程序创建的会话
            await ExternalDispatch.OnUiAsync(() => childSession.LogoffAndHideAsync()).ConfigureAwait(false);
        }

        Remove(game);
    }

    /// <summary>
    /// 等待后台进程退出，超时后强制结束。
    /// </summary>
    private async Task WaitExitAsync(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            using var timeout = new CancellationTokenSource(ExitTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("后台进程 {ProcessId} 没有按时退出，强制结束", processId);
                process.Kill();
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 进程已经退出
        }
    }

    /// <summary>
    /// 移除已经关闭的游戏。
    /// </summary>
    private void Remove(RemoteGame game)
    {
        lock (_gate)
        {
            game.Endpoint = null;
            game.Snapshot = new AccountGame(game.AccountId, game.Snapshot.Place, GameReport.Closed);
            if (_games.GetValueOrDefault(game.AccountId) == game)
            {
                _games.Remove(game.AccountId);
            }
        }

        RaiseChanged();
    }

    /// <summary>
    /// 本机状态变化。从快捷键、对外接口等入口启动时没有指定账号，先算作当前账号的游戏，认出来后以游戏里登录的为准。
    /// </summary>
    private void OnLocalChanged()
    {
        var report = localReporter.Current;
        string? switchedTo = null;
        lock (_gate)
        {
            // 没有可以继续的计划时，本机游戏退出就是普通的关闭
            if (report is { IsLost: true, Interrupted: null })
            {
                report = report with { IsLost = false };
            }

            if (report.GetState() == GameState.Closed && report.Error is null)
            {
                // 正在打开，状态还没有更新
                if (_localOpening is null)
                {
                    _local = null;
                }
            }
            else
            {
                // 计划可以指定账号，开始时会切换登录，以正在运行的为准；其他时候，只在认出的账号有变化时更换，
                // 计划换过账号以后，下一次读取之前的结果是旧的
                var accountId = _local?.AccountId ?? configs.CurrentAccountId;
                var login = report.LoginAccountId is { } identified && identified != _localLoginAccountId ? identified : null;
                if (report.Activity?.AccountId is null && login is not null && login != accountId && configs.CurrentAccountId == accountId)
                {
                    // 窗口正显示着原来以为的账号，跟着换过去；用户在看别的账号时不打扰
                    switchedTo = login;
                }

                _local = new AccountGame(report.Activity?.AccountId ?? login ?? accountId, GamePlace.Local, report);
            }

            _localLoginAccountId = report.LoginAccountId;
        }

        if (switchedTo is not null)
        {
            accounts.SelectAccount(switchedTo);
        }

        ApplyLocalSettings();
        RaiseChanged();
    }

    /// <summary>
    /// 没有任务时，触发器使用本机游戏所属账号的设置；没有打开时跟随窗口当前的账号。
    /// </summary>
    private void ApplyLocalSettings()
    {
        string? accountId;
        lock (_gate)
        {
            accountId = _local?.AccountId;
        }

        configs.SetGameAccount(accountId);
    }

    /// <summary>
    /// 本机的游戏所属的账号被删除（撤销了刚认出的新账号）后，改算作当前账号的。
    /// </summary>
    private void OnAccountsChanged(object? sender, EventArgs e) => ExternalDispatch.RunInBackground(logger, "核对本机游戏的账号", async () =>
    {
        var ids = (await accounts.LoadAccountsAsync().ConfigureAwait(false)).Accounts.Select(account => account.Id).ToArray();
        lock (_gate)
        {
            if (_local is null || ids.Contains(_local.AccountId))
            {
                return;
            }

            _local = _local with { AccountId = configs.CurrentAccountId };
        }

        ApplyLocalSettings();
        RaiseChanged();
    });

    /// <summary>
    /// 后台进程已连接：可能是刚启动的、断线后恢复的，或主程序重新启动前就在运行的。
    /// </summary>
    private void OnConnected(InstanceEndpoint endpoint)
    {
        var isAdopted = false;
        lock (_gate)
        {
            if (!_games.TryGetValue(endpoint.AccountId!, out var game))
            {
                isAdopted = true;
                game = new RemoteGame(endpoint.AccountId!,
                    endpoint.InstanceType == BetterGiInstanceType.ChildSession ? GamePlace.Desktop : GamePlace.Cloud);
                _games[game.AccountId] = game;
            }

            game.Endpoint = endpoint;
            game.Snapshot = game.Snapshot with { IsReconnecting = false };
            game.CompleteConnected();
        }

        if (isAdopted && endpoint.InstanceType == BetterGiInstanceType.ChildSession)
        {
            // 远程桌面断开后分身里的画面可能停止更新，接回会话后立即重新连接
            ExternalDispatch.RunInBackground(logger, "接回桌面分身", () => ExternalDispatch.OnUiAsync(async () =>
            {
                childSession.AdoptSession((uint)endpoint.WindowsSessionId);
                await childSession.StartAsync(hideAfterLogin: true);
            }));
        }

        RaiseChanged();
    }

    /// <summary>
    /// 后台进程上报了状态。
    /// </summary>
    private void OnStateReceived(InstanceEndpoint endpoint, GameReport report)
    {
        lock (_gate)
        {
            if (FindByEndpoint(endpoint) is not { } game)
            {
                return;
            }

            game.IsExiting = report.IsExiting;
            // 后台进程刚连接、还没有开始打开游戏时上报的是“没有打开”
            if (game.Opening is not null && report.GetState() == GameState.Closed)
            {
                return;
            }

            game.Snapshot = game.Snapshot with { Report = AddDesktopState(game.Snapshot.Place, report) };
        }

        RaiseChanged();
    }

    /// <summary>
    /// 桌面分身里按下了需要主程序处理的快捷键：开始计划，或切换设置并保存到它的账号，保存后会通知各后台进程。
    /// </summary>
    private void OnHotkeyReceived(InstanceEndpoint endpoint, string hotkeyName, bool isEnabled)
    {
        if (hotkeyName.Split('/') is [PlanHotkeyPrefix, var planId, var triggerId])
        {
            PlanHotkeyPressed?.Invoke(planId, triggerId, endpoint.AccountId!);
            return;
        }

        ExternalDispatch.RunInBackground(logger, "保存设置",
            () => ExternalDispatch.OnUiAsync(() => SettingHotkeys.Set(configs.GetFor(endpoint.AccountId!), hotkeyName, isEnabled)));
    }

    /// <summary>
    /// 与后台进程的连接断开。正常退出时移除；否则等待恢复，进程已经不在时算作失去游戏。
    /// </summary>
    private void OnDisconnected(InstanceEndpoint endpoint)
    {
        RemoteGame game;
        lock (_gate)
        {
            if (FindByEndpoint(endpoint) is not { } found || found.Snapshot.IsClosing)
            {
                return;
            }

            game = found;
            game.Snapshot = game.Snapshot with { IsReconnecting = !game.IsExiting, IsClosing = game.IsExiting };
        }

        RaiseChanged();
        ExternalDispatch.RunInBackground(logger, "检查后台进程", () => game.IsExiting
            ? CloseRemoteAsync(game, closeDesktop: true)
            : WaitReconnectAsync(game, endpoint));
    }

    /// <summary>
    /// 等到后台进程重新连接或退出。退出时保留正在执行的计划，供用户重新连接后继续。
    /// </summary>
    private async Task WaitReconnectAsync(RemoteGame game, InstanceEndpoint endpoint)
    {
        while (IsProcessAlive(endpoint))
        {
            await Task.Delay(ExitCheckInterval).ConfigureAwait(false);
            lock (_gate)
            {
                if (!game.Snapshot.IsReconnecting || game.Snapshot.IsClosing)
                {
                    return;
                }
            }
        }

        logger.LogWarning("账号 {AccountId} 的后台进程 {ProcessId} 意外退出", game.AccountId, endpoint.ProcessId);
        lock (_gate)
        {
            if (game.Endpoint?.ProcessId != endpoint.ProcessId)
            {
                return;
            }

            var activity = game.Snapshot.Report.Activity ?? game.Snapshot.Report.Interrupted;
            game.Endpoint = null;
            game.Snapshot = new AccountGame(game.AccountId, game.Snapshot.Place, new GameReport
            {
                IsLost = true,
                Interrupted = activity is { Kind: ActivityKind.Run } ? activity : null
            });
        }

        RaiseChanged();
    }

    /// <summary>
    /// 桌面分身窗口显示或收起，或需要输入密码；服务定时触发，只处理有变化的。
    /// </summary>
    private void OnDesktopStateChanged(object? sender, EventArgs e)
    {
        var (isVisible, isLocked) = (childSession.IsDesktopVisible, childSession.IsWaitingForPassword);
        lock (_gate)
        {
            if (_isDesktopVisible == isVisible && _isDesktopLocked == isLocked)
            {
                return;
            }

            (_isDesktopVisible, _isDesktopLocked) = (isVisible, isLocked);
            foreach (var game in _games.Values.Where(game => game.Snapshot.Place == GamePlace.Desktop))
            {
                game.Snapshot = game.Snapshot with { Report = AddDesktopState(GamePlace.Desktop, game.Snapshot.Report) };
            }
        }

        RaiseChanged();
    }

    /// <summary>
    /// 桌面分身即将注销，其中的后台进程随之结束，不算失去连接。
    /// </summary>
    private void OnDesktopClosing(object? sender, EventArgs e)
    {
        RemoteGame? game;
        lock (_gate)
        {
            game = _games.Values.FirstOrDefault(item => item.Snapshot is { Place: GamePlace.Desktop, IsClosing: false });
        }

        if (game is null)
        {
            return;
        }

        // 用户直接在分身窗口中关闭
        game.Opening?.Cancel();
        ExternalDispatch.RunInBackground(logger, "关闭桌面分身", () => CloseRemoteAsync(game, closeDesktop: false));
    }

    /// <summary>
    /// 后台进程不知道桌面分身窗口是否显示、是否停在输入密码的界面，由主程序补上。
    /// </summary>
    private GameReport AddDesktopState(GamePlace place, GameReport report)
        => place == GamePlace.Desktop ? report with { IsWindowVisible = _isDesktopVisible, NeedsLogin = _isDesktopLocked } : report;

    /// <summary>
    /// 按后台进程查找游戏；已经被新进程取代时为 null。须在锁内调用。
    /// </summary>
    private RemoteGame? FindByEndpoint(InstanceEndpoint endpoint)
        => _games.GetValueOrDefault(endpoint.AccountId!) is { } game && game.Endpoint?.ProcessId == endpoint.ProcessId ? game : null;

    /// <summary>
    /// 后台进程是否还在运行；核对启动时间，避免误认重复使用同一标识的其他进程。
    /// </summary>
    private static bool IsProcessAlive(InstanceEndpoint endpoint)
    {
        try
        {
            using var process = Process.GetProcessById(endpoint.ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime() <= endpoint.StartedAt.UtcDateTime.AddSeconds(1);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 通知状态变化。
    /// </summary>
    private void RaiseChanged() => Changed?.Invoke();

    /// <summary>
    /// 在桌面分身或网页版云原神中打开的游戏。除 <see cref="AccountId"/> 外都在 <see cref="_gate"/> 内修改。
    /// </summary>
    private sealed class RemoteGame(string accountId, GamePlace place)
    {
        /// <summary>
        /// 后台进程连接后完成。
        /// </summary>
        private TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// 账号 ID。
        /// </summary>
        public string AccountId { get; } = accountId;

        /// <summary>
        /// 供外部读取的状态。
        /// </summary>
        public AccountGame Snapshot { get; set; } = new(accountId, place, GameReport.Closed);

        /// <summary>
        /// 后台进程；还没有连接，或已经退出时为 null。
        /// </summary>
        public InstanceEndpoint? Endpoint { get; set; }

        /// <summary>
        /// 后台进程上报过正在退出。
        /// </summary>
        public bool IsExiting { get; set; }

        /// <summary>
        /// 正在进行的打开；没有时为 null。
        /// </summary>
        public CancellationTokenSource? Opening { get; private set; }

        /// <summary>
        /// 开始打开。
        /// </summary>
        public void BeginOpen(CancellationToken ct)
        {
            Opening = CancellationTokenSource.CreateLinkedTokenSource(ct);
            IsExiting = false;
            Snapshot = Snapshot with
            {
                Report = GameReport.Closed with { IsStarting = true },
                IsClosing = false,
                // 失去连接后在原来的进程里重新进入，仍算同一次打开，之前的日志要保留
                OpenedAt = Endpoint is null ? DateTimeOffset.UtcNow : Snapshot.OpenedAt
            };
        }

        /// <summary>
        /// 打开已经结束，无论是否成功。
        /// </summary>
        public void EndOpen()
        {
            Opening?.Dispose();
            Opening = null;
        }

        /// <summary>
        /// 等待下一次连接。
        /// </summary>
        public Task WaitConnectedAsync()
        {
            _connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _connected.Task;
        }

        /// <summary>
        /// 后台进程已连接。
        /// </summary>
        public void CompleteConnected() => _connected.TrySetResult();
    }
}
