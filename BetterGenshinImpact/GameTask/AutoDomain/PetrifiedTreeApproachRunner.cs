using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Simulator.Extensions;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>
/// 单帧采集视图抽象，确保每次截图在帧内完成交互键检测、古树推理与朝向读取后即刻释放原生图像资源。
/// </summary>
internal interface IApproachFrameCapture : IDisposable
{
    /// <summary>当前截图宽度（像素）。</summary>
    int Width { get; }

    /// <summary>当前截图高度（像素）。</summary>
    int Height { get; }

    /// <summary>优先检测交互键（如 F），命中时返回对应的虚拟键码。</summary>
    bool TryFindInteractKey(out User32.VK interactKey);

    /// <summary>执行一次石化古树检测，未检测到时返回 null。</summary>
    TreeBounds? DetectTree();

    /// <summary>读取当前小地图相机朝向角度 [0, 360)。</summary>
    float ComputeCameraAngle();
}

/// <summary>
/// 石化古树接近执行器与运行宿主之间的副作用抽象，便于无游戏环境做全时序集成单测。
/// </summary>
internal interface IPetrifiedTreeApproachHost
{
    /// <summary>采集一帧游戏画面并包装为可按需识别的帧视图。</summary>
    IApproachFrameCapture CaptureFrame();

    /// <summary>模拟方向或冲刺动作的按下/抬起。</summary>
    void SimulateAction(GIActions action, KeyType keyType);

    /// <summary>施加水平鼠标相对位移以调整视角。</summary>
    void MoveMouseBy(int dx, int dy);

    /// <summary>按下交互键（如 F）。</summary>
    void PressInteractKey(User32.VK interactKey);

    /// <summary>异步等待指定时长（需受注入时间源或宿主调度驱动）。</summary>
    Task DelayAsync(TimeSpan duration, CancellationToken ct);

    /// <summary>清理遮罩绘制。</summary>
    void ClearOverlay();

    /// <summary>记录常规信息日志。</summary>
    void LogInformation(string message);

    /// <summary>执行总超时后的恢复动作（传送七天神像并抛出重试异常）。</summary>
    void OnTimedOutRecover();

    /// <summary>
    /// 消费自上次调用以来宿主是否发生过外部暂停中断（例如热键暂停抬起物理按键），并返回需扣除的暂停耗时。
    /// </summary>
    bool TryConsumeSuspendInterruption(out TimeSpan suspendedDuration);
}

/// <summary>
/// 移动按键状态收敛器：维护当前已按下的按键快照，严格按“先松开冲突/过期键 → 间隔延时 → 再按下新键”顺序驱动输入。
/// </summary>
internal sealed class MovementKeySynchronizer
{
    private const int MaxApplyAttempts = 3;

    private readonly Action<GIActions, KeyType> _simulateAction;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly TimeSpan _transitionDelay;
    private readonly Func<bool>? _consumeSuspendInterruption;
    private readonly Action<Exception>? _onReleaseError;
    private MovementInputState _currentState = MovementInputState.Released;

    /// <summary>
    /// 初始化按键状态收敛器。
    /// </summary>
    /// <param name="simulateAction">底层动作发送回调。</param>
    /// <param name="delayAsync">异步等待回调。</param>
    /// <param name="transitionDelay">先抬后按以及前进与冲刺之间的稳定间隔。</param>
    /// <param name="consumeSuspendInterruption">可选回调：返回等待期间是否发生过外部暂停抬键中断，需重新收敛按键。</param>
    /// <param name="onReleaseError">可选回调：逐键释放遇到异常时的错误记录器，避免中断后续释放或遮罩清理。</param>
    public MovementKeySynchronizer(
        Action<GIActions, KeyType> simulateAction,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        TimeSpan transitionDelay,
        Func<bool>? consumeSuspendInterruption = null,
        Action<Exception>? onReleaseError = null)
    {
        _simulateAction = simulateAction ?? throw new ArgumentNullException(nameof(simulateAction));
        _delayAsync = delayAsync ?? throw new ArgumentNullException(nameof(delayAsync));
        _transitionDelay = transitionDelay;
        _consumeSuspendInterruption = consumeSuspendInterruption;
        _onReleaseError = onReleaseError;
    }

    /// <summary>
    /// 当前内部追踪到的按键状态。
    /// </summary>
    public MovementInputState CurrentState => _currentState;

    /// <summary>
    /// 将内部按键快照重置为全释放，用于在外部（如热键暂停）抬起物理按键后强制下次重新下发目标按键。
    /// </summary>
    public void InvalidatePhysicalState()
    {
        _currentState = MovementInputState.Released;
    }

    /// <summary>
    /// 将当前按键状态平稳收敛到目标期望状态。
    /// </summary>
    /// <param name="target">目标期望按键状态。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task ApplyAsync(MovementInputState target, CancellationToken ct)
    {
        for (var attempt = 0; attempt < MaxApplyAttempts; attempt++)
        {
            if (_consumeSuspendInterruption?.Invoke() == true)
            {
                InvalidatePhysicalState();
            }

            if (target == _currentState)
            {
                return;
            }

            var prev = _currentState;
            var releasedAny = false;

            // 1. 先抬起冲刺与过期方向键，避免同时存在冲突方向或带冲刺切换方向
            if (prev.Sprint && !target.Sprint)
            {
                _simulateAction(GIActions.SprintKeyboard, KeyType.KeyUp);
                releasedAny = true;
            }

            if (prev.MoveForward && !target.MoveForward)
            {
                _simulateAction(GIActions.MoveForward, KeyType.KeyUp);
                releasedAny = true;
            }

            if (prev.MoveBackward && !target.MoveBackward)
            {
                _simulateAction(GIActions.MoveBackward, KeyType.KeyUp);
                releasedAny = true;
            }

            if (prev.Strafe == StrafeDirection.Left && target.Strafe != StrafeDirection.Left)
            {
                _simulateAction(GIActions.MoveLeft, KeyType.KeyUp);
                releasedAny = true;
            }

            if (prev.Strafe == StrafeDirection.Right && target.Strafe != StrafeDirection.Right)
            {
                _simulateAction(GIActions.MoveRight, KeyType.KeyUp);
                releasedAny = true;
            }

            // 先更新已释放的基准状态，防止等待期间取消导致内部快照失真
            var afterRelease = new MovementInputState(
                prev.MoveForward && target.MoveForward,
                prev.Sprint && target.Sprint,
                prev.MoveBackward && target.MoveBackward,
                prev.Strafe == target.Strafe ? prev.Strafe : StrafeDirection.None);
            _currentState = afterRelease;

            var needPressForward = target.MoveForward && !afterRelease.MoveForward;
            var needPressBackward = target.MoveBackward && !afterRelease.MoveBackward;
            var needPressLeft = target.Strafe == StrafeDirection.Left && afterRelease.Strafe != StrafeDirection.Left;
            var needPressRight = target.Strafe == StrafeDirection.Right && afterRelease.Strafe != StrafeDirection.Right;
            var needPressSprint = target.Sprint && !afterRelease.Sprint;
            var needPressAny = needPressForward || needPressBackward || needPressLeft || needPressRight || needPressSprint;

            if (releasedAny && needPressAny && _transitionDelay > TimeSpan.Zero)
            {
                await _delayAsync(_transitionDelay, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (_consumeSuspendInterruption?.Invoke() == true)
                {
                    // 等待期间发生外部暂停抬键：重置快照并重新完整收敛目标状态
                    InvalidatePhysicalState();
                    continue;
                }
            }

            // 2. 再按顺序按下目标方向键
            if (needPressBackward)
            {
                _simulateAction(GIActions.MoveBackward, KeyType.KeyDown);
            }

            if (needPressLeft)
            {
                _simulateAction(GIActions.MoveLeft, KeyType.KeyDown);
            }

            if (needPressRight)
            {
                _simulateAction(GIActions.MoveRight, KeyType.KeyDown);
            }

            if (needPressForward)
            {
                _simulateAction(GIActions.MoveForward, KeyType.KeyDown);
            }

            // 3. 冲刺键严格在前进键之后按下，如前进键本轮刚按下则间隔等待再发 Sprint
            if (needPressSprint)
            {
                if (needPressForward && _transitionDelay > TimeSpan.Zero)
                {
                    _currentState = new MovementInputState(true, false, false, StrafeDirection.None);
                    await _delayAsync(_transitionDelay, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (_consumeSuspendInterruption?.Invoke() == true)
                    {
                        // 刚按下前进键即遭遇暂停抬键：若不重新收敛会遗漏重按前进键而直接按冲刺
                        InvalidatePhysicalState();
                        continue;
                    }
                }

                _simulateAction(GIActions.SprintKeyboard, KeyType.KeyDown);
            }

            _currentState = target;
            return;
        }
    }

    /// <summary>
    /// 无条件同步释放全部方向与冲刺键（用于命中 F、传送恢复前、暂停中断兜底及 finally 异常/取消兜底）。
    /// 逐键隔离异常，确保单个按键释放失败不会跳过其余按键或后续清理。
    /// </summary>
    public void ReleaseAll()
    {
        _currentState = MovementInputState.Released;
        ReleaseAllActions(_simulateAction, _onReleaseError);
    }

    /// <summary>
    /// 统一释放本执行器可能按住的五个移动与冲刺动作，逐键隔离异常。
    /// </summary>
    /// <param name="simulateAction">底层动作发送回调。</param>
    /// <param name="onReleaseError">可选的单键释放异常回调。</param>
    internal static void ReleaseAllActions(
        Action<GIActions, KeyType> simulateAction,
        Action<Exception>? onReleaseError = null)
    {
        TryRelease(simulateAction, GIActions.SprintKeyboard, onReleaseError);
        TryRelease(simulateAction, GIActions.MoveForward, onReleaseError);
        TryRelease(simulateAction, GIActions.MoveBackward, onReleaseError);
        TryRelease(simulateAction, GIActions.MoveLeft, onReleaseError);
        TryRelease(simulateAction, GIActions.MoveRight, onReleaseError);
    }

    private static void TryRelease(
        Action<GIActions, KeyType> simulateAction,
        GIActions action,
        Action<Exception>? onReleaseError)
    {
        try
        {
            simulateAction(action, KeyType.KeyUp);
        }
        catch (Exception ex)
        {
            onReleaseError?.Invoke(ex);
        }
    }
}

/// <summary>
/// 石化古树闭环接近执行器：负责协调单帧优先检测、规划器决策、按键同步、视角移动与安全退出兜底。
/// </summary>
internal sealed class PetrifiedTreeApproachRunner
{
    private readonly PetrifiedTreeApproachPlanner _planner;
    private readonly IPetrifiedTreeApproachHost _host;
    private readonly PetrifiedTreeApproachOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 初始化石化古树闭环接近执行器。
    /// </summary>
    /// <param name="planner">纯逻辑决策器。</param>
    /// <param name="host">宿主环境抽象。</param>
    /// <param name="timeProvider">时间源（默认系统时间，测试可注入 FakeTimeProvider）。</param>
    /// <param name="options">运行参数配置；为空时使用默认值。</param>
    public PetrifiedTreeApproachRunner(
        PetrifiedTreeApproachPlanner planner,
        IPetrifiedTreeApproachHost host,
        TimeProvider? timeProvider = null,
        PetrifiedTreeApproachOptions? options = null)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? PetrifiedTreeApproachOptions.Default;
    }

    /// <summary>
    /// 执行闭环接近直至命中交互键 F、被取消或达总超时预算。
    /// </summary>
    /// <param name="ct">任务取消令牌。</param>
    public async Task RunAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var startTimestamp = _timeProvider.GetTimestamp();
        var pausedDuration = TimeSpan.Zero;
        var lastEffectiveElapsed = TimeSpan.Zero;
        var pendingSuspendReapply = false;
        var overlayCleared = false;
        MovementKeySynchronizer? synchronizer = null;

        TimeSpan GetEffectiveElapsed()
        {
            var raw = _timeProvider.GetElapsedTime(startTimestamp) - pausedDuration;
            if (raw < lastEffectiveElapsed)
            {
                return lastEffectiveElapsed;
            }

            lastEffectiveElapsed = raw;
            return raw;
        }

        bool DrainHostSuspend()
        {
            if (!_host.TryConsumeSuspendInterruption(out var suspended))
            {
                return false;
            }

            if (suspended > TimeSpan.Zero)
            {
                pausedDuration += suspended;
            }

            // 即使虚拟输入后端（如 WebSdk/Gamepad）未在 TaskControl.TrySuspend 物理键扫描中抬起按键，
            // 也先主动补发一次全移动键 KeyUp 并同步重置快照为 Released，杜绝快照与实际状态反向或漏发释放
            synchronizer?.ReleaseAll();
            return true;
        }

        async Task DelayTrackedAsync(TimeSpan duration, CancellationToken token)
        {
            await _host.DelayAsync(duration, token).ConfigureAwait(false);
            if (DrainHostSuspend())
            {
                pendingSuspendReapply = true;
            }
        }

        bool ConsumeSuspendReapply()
        {
            if (!pendingSuspendReapply)
            {
                return false;
            }

            pendingSuspendReapply = false;
            return true;
        }

        void SafeClearOverlay()
        {
            if (overlayCleared)
            {
                return;
            }

            try
            {
                _host.ClearOverlay();
                overlayCleared = true;
            }
            catch (Exception ex)
            {
                TryLogCleanupError($"自动秘境：清理古树遮罩失败：{ex.Message}");
            }
        }

        synchronizer = new MovementKeySynchronizer(
            _host.SimulateAction,
            DelayTrackedAsync,
            TimeSpan.FromMilliseconds(_options.KeyTransitionDelayMs),
            ConsumeSuspendReapply,
            ex => TryLogCleanupError($"自动秘境：释放移动按键失败：{ex.Message}"));

        try
        {
            while (!ct.IsCancellationRequested)
            {
                ApproachDecision decision;
                using (var frame = _host.CaptureFrame())
                {
                    // 1. 每帧优先检测交互键 F，保证任何状态下都不被古树推理阻塞响应
                    if (frame.TryFindInteractKey(out var interactKey))
                    {
                        synchronizer.ReleaseAll();
                        // 先清掉上一轮轮询遗留的暂停标记，确保仅本 40ms 等待内新发生的暂停才触发重新确认
                        ConsumeSuspendReapply();
                        await DelayTrackedAsync(TimeSpan.FromMilliseconds(_options.PostReleaseBeforeInteractMs), ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if (ConsumeSuspendReapply())
                        {
                            // 等待期间发生暂停：玩家可能已离开古树，丢弃旧帧键码并在下一帧重新确认交互提示
                            continue;
                        }

                        _host.LogInformation("检测到交互键");
                        _host.PressInteractKey(interactKey);
                        return;
                    }

                    // 2. 依据节流与当前相位决定本帧是否执行古树推理及朝向读取
                    var nowElapsed = GetEffectiveElapsed();
                    if (_planner.ShouldRunTreeDetection(nowElapsed))
                    {
                        var tree = frame.DetectTree();
                        float? cameraAngle = _planner.ShouldReadCameraAngle() ? frame.ComputeCameraAngle() : null;
                        var postDetectElapsed = GetEffectiveElapsed();
                        decision = _planner.AdvanceWithDetection(postDetectElapsed, tree, frame.Width, frame.Height, cameraAngle);
                    }
                    else
                    {
                        decision = _planner.AdvanceWithoutDetection(nowElapsed);
                    }
                }

                if (!string.IsNullOrEmpty(decision.TransitionMessage))
                {
                    _host.LogInformation(decision.TransitionMessage);
                }

                // 3. 达到 60 秒总超时：frame 已释放，先全释放按键、等待稳定并清除遮罩，再执行同步阻塞的传送七天神像恢复
                if (decision.IsTimedOut)
                {
                    synchronizer.ReleaseAll();
                    await DelayTrackedAsync(TimeSpan.FromMilliseconds(_options.KeyTransitionDelayMs), ct).ConfigureAwait(false);
                    SafeClearOverlay();
                    _host.OnTimedOutRecover();
                    return;
                }

                // 4. 提交识别决策前再次检查取消，避免树推理期间已取消仍下发按键或视角位移
                ct.ThrowIfCancellationRequested();
                await synchronizer.ApplyAsync(decision.DesiredInput, ct).ConfigureAwait(false);

                if (decision.MouseDeltaX != 0 || decision.MouseDeltaY != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    _host.MoveMouseBy(decision.MouseDeltaX, decision.MouseDeltaY);
                    await DelayTrackedAsync(TimeSpan.FromMilliseconds(_options.PostMouseMoveSettleMs), ct).ConfigureAwait(false);
                }
                else
                {
                    await DelayTrackedAsync(TimeSpan.FromMilliseconds(_options.InteractCheckIntervalMs), ct).ConfigureAwait(false);
                }
            }

            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            // 任何正常退出、取消或异常路径均先释放全部按键再清理遮罩，且隔离清理异常避免覆盖原始异常
            try
            {
                synchronizer.ReleaseAll();
            }
            finally
            {
                SafeClearOverlay();
            }
        }
    }

    private void TryLogCleanupError(string message)
    {
        try
        {
            _host.LogInformation(message);
        }
        catch
        {
            // 清理阶段忽略日志输出异常，避免掩盖原始任务异常或取消信号
        }
    }
}
