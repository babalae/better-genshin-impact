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
        _framePauseVersion == runner.PauseVersion && WindowReady(window);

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
            if (!visible || token.IsCancellationRequested || _scriptDepth != 0 || version != _version ||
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

    /// <summary>脚本命令临时取得移动权，退出时恢复上层动作。</summary>
    internal IDisposable? TrackCommands()
    {
        if (!CanMove) return null;
        var previous = Current.Value;
        Current.Value = this;
        return new Scope(() => Current.Value = previous);
    }

    /// <summary>仅对实际前后移动或需要独占移动的指令让键，其他技能照常对准并前进。</summary>
    internal static IDisposable? YieldToMovement(User32.VK? key = null)
    {
        var owner = Current.Value;
        if (owner == null || (key.HasValue && !owner.IsMovementKey(key.Value))) return null;
        lock (owner._gate)
        {
            owner.ReleaseHeld();
            owner._scriptDepth++;
        }
        return new Scope(() =>
        {
            lock (owner._gate)
            {
                owner._scriptDepth--;
                // 移动开始前或期间的截图不能用来恢复前进，等下一次有效识别。
                owner._version++;
            }
        });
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
