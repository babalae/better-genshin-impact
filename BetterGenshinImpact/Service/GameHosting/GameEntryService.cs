using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 打开当前进程操作的游戏，并等到真正进入。别的账号正在另一处玩时，进入前先换成目标账号，
/// 避免带着上次的登录把它顶下线，见 Docs/design/account-first.md 第 3.9 节。
/// </summary>
/// <param name="runtime">游戏运行环境</param>
/// <param name="coordinator">换账号时取得键鼠</param>
/// <param name="switcher">换账号</param>
/// <param name="accounts">账号目录，读取登录资料</param>
/// <param name="bootstrap">当前进程的角色</param>
public sealed class GameEntryService(GameRuntimeService runtime, PuloniaGameTaskCoordinator coordinator,
    IPuloniaGenshinAccountSwitcher switcher, IPuloniaAccountService accounts, InstanceBootstrap bootstrap)
{
    /// <summary>正在打开，包括等待进入。</summary>
    public bool IsOpening { get; private set; }

    /// <summary>上次打开后没有进入的原因；重新打开后清除。</summary>
    public string? Error { get; private set; }

    /// <summary><see cref="IsOpening"/> 或 <see cref="Error"/> 变化，在任意线程上触发。</summary>
    public event Action? Changed;

    /// <summary>
    /// 打开游戏，等到进入后返回；已经在玩时直接返回。没有进入时停止截图，游戏本身保持打开。
    /// </summary>
    /// <param name="switchTo">进入前先换成哪个账号；不需要换时为 null。游戏原来就开着时不换，以游戏里登录的为准</param>
    /// <param name="ct">取消打开</param>
    /// <exception cref="InvalidOperationException">打开失败，信息可以直接展示</exception>
    public async Task OpenAsync(string? switchTo, CancellationToken ct)
    {
        SetState(isOpening: true, error: null);
        string? error = null;
        try
        {
            var current = await runtime.StartAsync(ct).ConfigureAwait(false);
            if (current is null)
            {
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException(runtime.LastStartError ?? "没有打开游戏。");
            }

            if (!current.IsEntering)
            {
                return;
            }

            try
            {
                await EnterAsync(current, switchTo, ct).ConfigureAwait(false);
                current.MarkEntered();
            }
            catch (Exception exception)
            {
                if (exception is not OperationCanceledException)
                {
                    error = Describe(exception, current);
                }

                // 停在登录界面时不能放着不管，否则“自动开门”会带着上次的登录进入
                await runtime.StopAsync().ConfigureAwait(false);
                if (error is null)
                {
                    throw;
                }

                throw new InvalidOperationException(error, exception);
            }
        }
        finally
        {
            SetState(isOpening: false, error);
        }
    }

    /// <summary>
    /// 从加载、登录界面进入游戏。识别是同步的，放到线程池执行。
    /// </summary>
    private Task EnterAsync(GameRuntime current, string? switchTo, CancellationToken ct) => Task.Run(async () =>
    {
        if (switchTo is null)
        {
            // 用户自己打开本机的游戏时，不移动他的鼠标
            await new WaitForGameReadyTask(current, assists: !bootstrap.Context.IsRoot).Start(ct).ConfigureAwait(false);
            return;
        }

        var account = (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts.FirstOrDefault(item => item.Id == switchTo)
                      ?? throw new InvalidOperationException("账号不存在，可能已被删除。");
        using var lease = await coordinator.AcquireBeforeEnteringAsync(ct).ConfigureAwait(false);
        await switcher.PrepareAsync(lease.Runtime, account, ct).ConfigureAwait(false);
    }, ct);

    /// <summary>
    /// 没有进入的原因。
    /// </summary>
    private static string Describe(Exception exception, GameRuntime current) => exception switch
    {
        _ when current.IsStopping || exception is NormalEndException => "游戏在进入之前关闭了。",
        TimeoutException => "等了很久还没有进入游戏，请查看游戏是否需要登录或更新。",
        _ => exception.GetBaseException().Message
    };

    /// <summary>
    /// 更新状态并通知。
    /// </summary>
    private void SetState(bool isOpening, string? error)
    {
        IsOpening = isOpening;
        Error = error;
        Changed?.Invoke();
    }
}
