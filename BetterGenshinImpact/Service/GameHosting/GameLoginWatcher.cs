using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 游戏打开后，看它有没有进入，以及登录的是哪个账号。只截图，不操作游戏。
/// 本机由用户自己登录，以游戏里的为准；桌面分身和网页版云原神固定属于一个账号，由运行开始时核对，这里不读取。
/// </summary>
public sealed class GameLoginWatcher : BackgroundService
{
    /// <summary>还没有认出账号时，两次读取的间隔。</summary>
    private static readonly TimeSpan IdentifyInterval = TimeSpan.FromSeconds(3);

    /// <summary>认出以后再次核对的间隔，用户可能在游戏里换了账号。</summary>
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>游戏运行环境。</summary>
    private readonly GameRuntimeService _runtime;

    /// <summary>读取 UID。</summary>
    private readonly IPuloniaGenshinAccountSwitcher _switcher;

    /// <summary>账号目录，没见过的 UID 登记为新账号。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>当前进程的角色。</summary>
    private readonly InstanceBootstrap _bootstrap;

    /// <summary>日志。</summary>
    private readonly ILogger<GameLoginWatcher> _logger;

    /// <summary>游戏打开时立即开始，不轮询。</summary>
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>
    /// 创建实例并监听游戏打开。
    /// </summary>
    /// <param name="runtime">游戏运行环境</param>
    /// <param name="switcher">读取 UID</param>
    /// <param name="accounts">账号目录</param>
    /// <param name="bootstrap">当前进程的角色</param>
    /// <param name="logger">日志</param>
    public GameLoginWatcher(GameRuntimeService runtime, IPuloniaGenshinAccountSwitcher switcher, IPuloniaAccountService accounts,
        InstanceBootstrap bootstrap, ILogger<GameLoginWatcher> logger)
    {
        _runtime = runtime;
        _switcher = switcher;
        _accounts = accounts;
        _bootstrap = bootstrap;
        _logger = logger;
        runtime.Started += OnRuntimeStarted;
    }

    /// <summary>本机游戏里登录的账号；没有打开或还没有认出来时为 null。</summary>
    public string? AccountId { get; private set; }

    /// <summary>进入了游戏，或 <see cref="AccountId"/> 变化，在后台线程上触发。</summary>
    public event Action? Changed;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_runtime.Current is not { } current)
            {
                SetAccount(null);
                await _signal.WaitAsync(stoppingToken).ConfigureAwait(false);
                continue;
            }

            using var ended = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, current.Stopping);
            try
            {
                await WatchAsync(current, ended.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // 游戏关闭时，正在进行的截图和等待会以异常中断
                if (!current.IsStopping)
                {
                    _logger.LogDebug(exception, "识别游戏里登录的账号失败，稍后重试");
                    await Task.Delay(IdentifyInterval, stoppingToken).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// 从游戏打开看到关闭。
    /// </summary>
    /// <param name="current">游戏运行环境</param>
    /// <param name="ct">游戏关闭或软件退出时取消</param>
    private async Task WatchAsync(GameRuntime current, CancellationToken ct)
    {
        // 1. 由 BetterGI 启动的，先等它进入
        if (current.IsEntering)
        {
            try
            {
                await new WaitForGameReadyTask(current, assists: false).Start(ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 等了很久，可能是画面识别不出来，不再显示为正在打开
            }

            current.MarkEntered();
            Changed?.Invoke();
        }

        // 2. 本机空闲时认账号；任务运行期间由任务自己核对
        while (true)
        {
            await Task.Delay(_bootstrap.Context.IsRoot ? AccountId is null ? IdentifyInterval : RecheckInterval : Timeout.InfiniteTimeSpan, ct)
                .ConfigureAwait(false);
            if (IsIdle && await IdentifyAsync(current, ct).ConfigureAwait(false) is { } accountId)
            {
                SetAccount(accountId);
            }
        }
    }

    /// <summary>
    /// 读取一次账号。
    /// </summary>
    /// <returns>账号 ID；读不到，或用户撤销过这个账号时为 null</returns>
    private async Task<string?> IdentifyAsync(GameRuntime current, CancellationToken ct)
    {
        var accounts = (await _accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        var uid = await _switcher.ReadConfirmedUidAsync(current, accounts.Select(account => account.Uid).OfType<string>().ToArray(), ct)
            .ConfigureAwait(false);
        // 读取期间开始了任务时，读到的可能是换账号之前的
        return uid is null || !IsIdle ? null : (await _accounts.GetOrAddAccountByUidAsync(uid, ct).ConfigureAwait(false))?.Id;
    }

    /// <summary>
    /// 是否没有任务在运行。
    /// </summary>
    private static bool IsIdle => TaskControl.TaskSemaphore.CurrentCount > 0;

    /// <summary>
    /// 更新账号并通知。
    /// </summary>
    private void SetAccount(string? accountId)
    {
        if (AccountId != accountId)
        {
            AccountId = accountId;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// 游戏打开了；已经请求过时合并。
    /// </summary>
    private void OnRuntimeStarted(object? sender, EventArgs e)
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // 已经请求过，还没有开始
        }
    }
}
