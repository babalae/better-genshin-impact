using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.AutoFight;

/// <summary>
/// 单个 JSON 动作的红箭头输入控制。转向和移动使用同一张图，只有 aimAndMove 接管前进键。
/// </summary>
internal sealed class RedArrowControl(IInputChannel input, User32.VK forward, User32.VK backward,
    RunnerContext runner, CancellationToken token, IGameWindow window, bool web = false) : IDisposable
{
    // 仅沿本次动作的前台命令传递，含宏和嵌套的角色切换。
    private static readonly AsyncLocal<RedArrowControl?> Current = new();

    // 保护本动作的按键归属和脚本交接，不在锁内截图或等待。
    private readonly object _gate = new();
    private bool _held;
    private int _scriptDepth;
    private int _version;

    // 同一动作的后台检查串行执行。独立保存取图时的暂停版本和前台移动代次。
    private int _checkPauseVersion;
    private int _commandVersion;
    private CancellationTokenSource? _checkStop;
    private Action? _releaseCheck;

    // 当前动作的令牌源只用于中止索敌和附属移动，不能取消前台的恢复流程。
    private CancellationTokenSource? _action;

    /// <summary>恢复流程已接管，本动作不再转向或移动。</summary>
    internal bool Recovering { get; private set; }

    /// <summary>复苏、传送和回点途中不能补点中键。脱困成功后保留原回正请求。</summary>
    internal bool SuppressViewReset { get; private set; }

    /// <summary>本动作 check 发起的后台移动，在全部松键后完成。</summary>
    internal Task PendingMovement { get; private set; } = Task.CompletedTask;

    // 记录取帧时的暂停状态，恢复后丢弃旧截图。
    private int _framePauseVersion = runner.PauseVersion;

    /// <summary>前台移动结束时递增，避免按交接之前的截图补按前进。</summary>
    internal int Version => Volatile.Read(ref _version);

    /// <summary>仅对准或前进未绑定时，不查键、不接管脚本移动。</summary>
    internal bool CanMove => forward != User32.VK.VK_NONAME;

    /// <summary>仅用本动作绑定的窗口和输入通道；停止解绑通过关联的令牌传递。</summary>
    internal static RedArrowControl Create(string mode, GameRuntime runtime, CancellationToken token)
    {
        // 不把未绑定的动作解析成有效按键。
        static User32.VK Resolve(KeyId key) =>
            key is KeyId.None or KeyId.Unknown ? User32.VK.VK_NONAME : key.ToVK();

        bool move = mode == "aimAndMove";
        return new RedArrowControl(runtime.Input.Foreground,
            move ? Resolve(GIActions.MoveForward.ToActionKey()) : User32.VK.VK_NONAME,
            move ? Resolve(GIActions.MoveBackward.ToActionKey()) : User32.VK.VK_NONAME,
            RunnerContext.Instance, token, runtime.Window, runtime.Input.Kind == InputBackendKind.WebSdk);
    }

    /// <summary>本机输入要求目标窗口位于前台。网页版不抢焦点，最小化时也停止操作。</summary>
    internal static bool WindowReady(IGameWindow target) =>
        !target.IsMinimized && (target.RequiresForeground ? target.IsForeground : target.IsAlive);

    /// <summary>取帧和首次低头时确认窗口仍存活。发键前仅复核暂停、停止和焦点。</summary>
    internal bool CanControl => !token.IsCancellationRequested && !runner.IsSuspend &&
        WindowReady(window) && (!window.RequiresForeground || window.IsAlive);

    /// <summary>切换视角及分派首条命令前确认可操作。仅失焦、暂停等异常路径走运行环境的恢复逻辑。</summary>
    internal async Task WaitForInputAsync(Func<int, CancellationToken, Task> recover)
    {
        while (!CanControl)
        {
            token.ThrowIfCancellationRequested();
            await recover(50, token);
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>仅当前暂停周期的截图可以用来移动或转向。</summary>
    internal bool CanUseFrame => !token.IsCancellationRequested && !runner.IsSuspend &&
        WindowReady(window) && _framePauseVersion == runner.PauseVersion;

    /// <summary>截图失败或跨暂停时先释放本动作的前进键。重试只等待本次索敌令牌。</summary>
    internal async Task<Mat> CaptureAsync(Func<Mat?> capture)
    {
        int failures = 0;
        while (failures < 4)
        {
            token.ThrowIfCancellationRequested();
            while (!CanControl)
            {
                Release();
                await Task.Delay(100, token);
            }

            int current = runner.PauseVersion;
            if ((current & 1) != 0) continue;
            if (_framePauseVersion != current)
            {
                Release();
                _framePauseVersion = current;
            }

            var image = capture();
            bool valid;
            try
            {
                valid = CanUseFrame;
                if (valid && image != null && !image.Empty()) return image;
            }
            catch
            {
                image?.Dispose();
                throw;
            }
            image?.Dispose();
            Release();
            token.ThrowIfCancellationRequested();
            // 窗口失效或跨暂停时只作废旧帧，不消耗空图的重试次数。
            if (!valid) continue;
            if (++failures is 2 or 3) await Task.Delay(30, token);
        }
        throw new InvalidOperationException("红箭头索敌多次截图失败");
    }

    /// <summary>即使截图仍在等待，也在取消时归还前进键。</summary>
    internal CancellationTokenRegistration ReleaseOnCancellation() => token.Register(() =>
    {
        // 网页按键经 Dispatcher 排队，取消也从后台投递，避免 UI 同步松键越过排队中的按下。
        if (web) _ = Task.Run(ReleaseSafely);
        else ReleaseSafely();
    });

    // 不能让松键异常阻止其他取消回调。退出作用域时仍会重试。
    private void ReleaseSafely()
    {
        try { Release(); }
        catch (Exception ex) { Common.TaskControl.Logger.LogWarning(ex, "红箭头索敌取消时释放前进键失败"); }
    }

    /// <summary>只按识别到的箭头前进，已按下的外部按键不归本动作所有。</summary>
    internal void Update(bool visible, int version)
    {
        if (!CanMove) return;
        lock (_gate)
        {
            if (!visible || Recovering || token.IsCancellationRequested || _scriptDepth != 0 || version != _version ||
                (backward != User32.VK.VK_NONAME && input.IsKeyDown(backward)))
            {
                ReleaseHeld();
                return;
            }

            bool down = input.IsKeyDown(forward);
            // 查键期间也可能暂停、解绑或失焦，发键前再核对。
            if (!CanUseFrame)
            {
                ReleaseHeld();
                return;
            }
            if (down) return;
            _held = true;
            input.Keyboard.KeyDown(forward);
        }
    }

    /// <summary>两种对准模式都跟随前台恢复流程，仅前进模式需要让键。</summary>
    internal IDisposable TrackCommands(CancellationTokenSource? action = null)
    {
        var previous = Current.Value;
        _action = action;
        Current.Value = this;
        return new Scope(() =>
        {
            Current.Value = previous;
            _action = null;
        });
    }

    /// <summary>复苏、恢复传送一旦接管界面，停止本次索敌，并等已发出的转向离开临界区。</summary>
    internal static void StopForRecovery()
    {
        var owner = Current.Value;
        if (owner == null) return;
        owner.SuppressViewReset = true;
        if (owner.Recovering) return;
        lock (owner._gate)
        {
            owner.Recovering = true;
            owner.ReleaseSafely();
        }
        // 后台检查可能正在持键，恢复界面接管前一并归还。
        if (!owner.PendingMovement.IsCompleted) owner.InterruptCheck();
        owner._action?.Cancel();
    }

    /// <summary>回点成功只允许后续正常回正，不重启已经停止的索敌。</summary>
    internal static void FinishSwimRecovery()
    {
        if (Current.Value is { } owner) owner.SuppressViewReset = false;
    }

    /// <summary>恢复流程和转向互斥，无目标时的下压也不能越过恢复边界。</summary>
    internal bool TryRotate(int dx, int dy)
    {
        lock (_gate)
        {
            if (Recovering || !CanUseFrame)
            {
                ReleaseHeld();
                return false;
            }
            input.Mouse.MoveMouseBy(dx, dy);
            return true;
        }
    }

    /// <summary>沿用输入通道的动作键映射，按实际改键判断脚本是否已持键。</summary>
    internal Func<GIActions, KeyId> ResolveKey { get; init; } = SimulateKeyHelper.GetActionKey;

    // 仅在 check 准备发键时查询。已按住或未绑定的键不归本次移动所有。
    private bool SkipCheckKey(GIActions direction)
    {
        var key = ResolveKey(direction);
        return key is KeyId.None or KeyId.Unknown || input.IsKeyDown(key.ToVK());
    }

    /// <summary>仅开启红箭头的 JSON 动作需要协调 check 的移动。</summary>
    internal static RedArrowControl? CurrentAction => Current.Value;

    /// <summary>旋转寻敌取图前记录，用于识别取图和点按期间的短暂停。</summary>
    internal int PauseVersion => runner.PauseVersion;

    /// <summary>沿用前台两次前进的节奏，已持键时不接管，首键后失效时不补第二键。</summary>
    internal void TapForwardTwice(int pause)
    {
        if (SkipCheckKey(GIActions.MoveForward)) return;
        for (int i = 0; i < 2; i++)
        {
            if (Recovering || !CanControl || pause != runner.PauseVersion) return;
            input.SimulateAction(GIActions.MoveForward);
        }
    }

    /// <summary>发每个方向键前复核本次 check 的取图版本。普通战斗不依赖对准环。</summary>
    internal static bool TryCheckInput(CancellationToken ct, GIActions direction, Action send, Action? release = null)
    {
        var owner = Current.Value;
        if (owner == null)
        {
            if (ct.IsCancellationRequested) return false;
            send();
            return true;
        }

        lock (owner._gate)
        {
            if (ct.IsCancellationRequested) return false;
            bool skip = owner.SkipCheckKey(direction);
            if (ct.IsCancellationRequested || !owner.CheckFrameReady) return false;
            if (skip) return true; // 仅跳过此键，另一方向仍可正常移动。
            // 先登记再按下，输入通道抛出异常时也能清理。
            if (release != null) owner._releaseCheck = release;
            send();
            return true;
        }
    }

    // 后台移动与转向环各自取帧，不能用转向环的新截图替代旧的移动依据。
    private bool CheckFrameReady => !Recovering && CanControl && _checkPauseVersion == runner.PauseVersion;

    /// <summary>仅在 check 实际持键时分段等待，失焦或跨暂停后交给原有清理路径松键。</summary>
    internal async Task WaitForCheckMovementAsync(CancellationToken ct)
    {
        long end = Environment.TickCount64 + 1000;
        do
        {
            long remaining = end - Environment.TickCount64;
            if (remaining <= 0) return;
            await Task.Delay((int)Math.Min(remaining, 100), ct);
        } while (CheckFrameReady);
    }

    /// <summary>先接管者负责归还按键，延迟结束的后台任务不能再抬脚本的键。</summary>
    internal static void FinishCheckInput(Action release)
    {
        var owner = Current.Value;
        if (owner == null)
        {
            release();
            return;
        }
        lock (owner._gate)
        {
            if (owner._releaseCheck != release) return;
            owner._releaseCheck = null;
            release();
        }
    }

    /// <summary>排队前让键，实际移动退出才归还。普通战斗仍异步执行，不阻塞前台。</summary>
    internal static void QueueMovement(Func<CancellationToken, Task> move, CancellationToken ct)
    {
        var owner = Current.Value;
        if (owner == null)
        {
            _ = Task.Run(() => move(ct), ct);
            return;
        }
        owner.PendingMovement = owner.RunMovementAsync(owner.PendingMovement, move);
    }

    // 同一动作连续 check 时串行持键，避免前一次的松键截断后一次移动。
    private async Task RunMovementAsync(Task previous, Func<CancellationToken, Task> move)
    {
        using var scope = YieldForward();
        int command = _commandVersion;
        int pause = runner.PauseVersion;
        await previous;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_gate)
        {
            if (command != _commandVersion || stop.IsCancellationRequested) return;
            _checkPauseVersion = pause;
            _checkStop = stop;
        }
        try
        {
            await Task.Run(() => move(stop.Token), stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Common.TaskControl.Logger.LogWarning(ex, "战斗结束检查后移动失败");
        }
        finally
        {
            lock (_gate) _checkStop = null;
        }
    }

    /// <summary>只在脚本接管移动时截断附属移动，普通技能不等待取图或持键结束。</summary>
    internal static IDisposable? YieldToMovement(User32.VK? key = null)
    {
        var owner = Current.Value;
        if (owner == null) return null;
        bool forwardKey = !key.HasValue || owner.IsMovementKey(key.Value);
        if (!owner.PendingMovement.IsCompleted && (forwardKey || owner.IsDirectionKey(key.GetValueOrDefault())))
            owner.InterruptCheck();
        return forwardKey ? owner.YieldForward() : null;
    }

    // 只撤销本动作附属的移动。无需等截图返回，也不等待剩余的移动时间。
    private void InterruptCheck()
    {
        lock (_gate)
        {
            _commandVersion++;
            var release = _releaseCheck;
            _releaseCheck = null;
            _checkStop?.Cancel();
            try { release?.Invoke(); }
            catch (Exception ex) { Common.TaskControl.Logger.LogWarning(ex, "战斗结束检查后释放移动键失败"); }
        }
    }

    // 只有自动前进需要让出前后方向。侧向指令不打断正常的红箭头朝向。
    private IDisposable? YieldForward()
    {
        if (!CanMove) return null;
        lock (_gate)
        {
            ReleaseHeld();
            _scriptDepth++;
        }
        return new Scope(() =>
        {
            lock (_gate)
            {
                _scriptDepth--;
                // 移动开始前或期间的截图不能用来恢复前进，等下一次有效识别。
                _version++;
            }
        });
    }

    // 仅限有 check 仍在后台时解析方向改键，aim 模式本身并不绑定前进键。
    private bool IsDirectionKey(User32.VK key)
    {
        var id = (KeyId)key;
        return id is not (KeyId.None or KeyId.Unknown) &&
            (id == ResolveKey(GIActions.MoveLeft) || id == ResolveKey(GIActions.MoveRight) ||
             (!CanMove && (id == ResolveKey(GIActions.MoveForward) || id == ResolveKey(GIActions.MoveBackward))));
    }

    // 以运行时改键后的值判断是否需要交接。
    private bool IsMovementKey(User32.VK key) => key == forward || key == backward;

    // 限定前台指令上下文或单次移动的作用域。
    private sealed class Scope(Action onDispose) : IDisposable
    {
        // 异常退出时同样恢复原状态。
        public void Dispose() => onDispose();
    }

    // 调用方持有 _gate，按下和释放使用同一通道、同一按键。
    private void ReleaseHeld()
    {
        if (!_held) return;
        input.Keyboard.KeyUp(forward);
        _held = false;
    }

    /// <summary>取消、暂停、截图重试与收尾共用同一释放路径。</summary>
    internal void Release()
    {
        if (!CanMove) return;
        lock (_gate) ReleaseHeld();
    }

    /// <summary>动作退出时不遗留前进输入。</summary>
    public void Dispose() => Release();
}
