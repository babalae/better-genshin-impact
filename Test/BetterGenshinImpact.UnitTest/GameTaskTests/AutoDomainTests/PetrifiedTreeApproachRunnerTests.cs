using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoDomain;
using Microsoft.Extensions.Time.Testing;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoDomainTests;

/// <summary>
/// 石化古树接近执行器与按键同步器集成单元测试（基于 FakeTimeProvider 与宿主替身，无需游戏窗口与 Assets）。
/// </summary>
public class PetrifiedTreeApproachRunnerTests
{
    private enum HostEventKind
    {
        Action,
        MouseMove,
        Delay,
        PressInteract,
        TimedOutRecover,
        ClearOverlay
    }

    private sealed record HostEvent(
        HostEventKind Kind,
        TimeSpan Timestamp,
        GIActions? Action = null,
        KeyType? KeyType = null,
        int MouseDx = 0,
        int MouseDy = 0,
        TimeSpan? DelayDuration = null,
        User32.VK? InteractKey = null);

    private sealed class FakeFrameCapture(
        int width,
        int height,
        Func<bool> tryFindF,
        User32.VK fKey,
        Func<TreeBounds?> detectTree,
        Func<float> computeAngle,
        Action onDispose,
        List<string> frameTrace) : IApproachFrameCapture
    {
        public int Width => width;

        public int Height => height;

        public bool TryFindInteractKey(out User32.VK interactKey)
        {
            frameTrace.Add("TryFindInteractKey");
            if (tryFindF())
            {
                interactKey = fKey;
                return true;
            }

            interactKey = default;
            return false;
        }

        public TreeBounds? DetectTree()
        {
            frameTrace.Add("DetectTree");
            return detectTree();
        }

        public float ComputeCameraAngle()
        {
            frameTrace.Add("ComputeCameraAngle");
            return computeAngle();
        }

        public void Dispose()
        {
            onDispose();
        }
    }

    private sealed class FakeApproachHost : IPetrifiedTreeApproachHost
    {
        private readonly FakeTimeProvider _timeProvider;
        private readonly TimeSpan _startTimeOffset;

        public FakeApproachHost(FakeTimeProvider timeProvider)
        {
            _timeProvider = timeProvider;
            _startTimeOffset = _timeProvider.GetUtcNow().TimeOfDay;
        }

        public List<HostEvent> Events { get; } = [];
        public List<string> FrameTrace { get; } = [];
        public HashSet<GIActions> PhysicalPressedKeys { get; } = [];
        public int CaptureCount { get; private set; }
        public int DisposedCaptureCount { get; private set; }
        public int DetectTreeCallCount { get; private set; }
        public int CameraAngleCallCount { get; private set; }
        public int ClearOverlayCount { get; private set; }
        public int TimedOutRecoverCount { get; private set; }

        private bool _pendingSuspend;
        private TimeSpan _pendingSuspendedDuration;

        public Func<int, bool> InteractHitPredicate { get; init; } = _ => false;
        public Func<int, TreeBounds?> TreeProvider { get; init; } = _ => new TreeBounds(860, 260, 200, 300);
        public Func<int, float> AngleProvider { get; init; } = _ => 0f;
        public Action<int, TimeSpan, CancellationToken>? OnDelayHook { get; init; }
        public Action<GIActions, KeyType>? OnSimulateActionHook { get; init; }
        public User32.VK InteractVk { get; init; } = User32.VK.VK_F;

        private TimeSpan NowElapsed => _timeProvider.GetUtcNow().TimeOfDay - _startTimeOffset;

        /// <summary>
        /// 模拟 TaskControl.TrySuspend：可选择是否模拟 Win32 物理按键被自动抬起（false 用于验证 WebSdk/Gamepad 虚拟按键不会被物理扫描抬起）。
        /// </summary>
        public void SimulateSuspendInterruption(TimeSpan pausedDuration, bool clearPhysicalKeys = true)
        {
            if (clearPhysicalKeys)
            {
                PhysicalPressedKeys.Clear();
            }

            if (pausedDuration > TimeSpan.Zero)
            {
                _timeProvider.Advance(pausedDuration);
            }

            _pendingSuspend = true;
            _pendingSuspendedDuration += pausedDuration;
        }

        public bool TryConsumeSuspendInterruption(out TimeSpan suspendedDuration)
        {
            if (!_pendingSuspend)
            {
                suspendedDuration = TimeSpan.Zero;
                return false;
            }

            suspendedDuration = _pendingSuspendedDuration;
            _pendingSuspendedDuration = TimeSpan.Zero;
            _pendingSuspend = false;
            return true;
        }

        public IApproachFrameCapture CaptureFrame()
        {
            var index = CaptureCount++;
            return new FakeFrameCapture(
                1920,
                1080,
                () => InteractHitPredicate(index),
                InteractVk,
                () =>
                {
                    DetectTreeCallCount++;
                    return TreeProvider(index);
                },
                () =>
                {
                    CameraAngleCallCount++;
                    return AngleProvider(index);
                },
                () => DisposedCaptureCount++,
                FrameTrace);
        }

        public void SimulateAction(GIActions action, KeyType keyType)
        {
            Events.Add(new HostEvent(HostEventKind.Action, NowElapsed, Action: action, KeyType: keyType));
            OnSimulateActionHook?.Invoke(action, keyType);
            if (keyType == KeyType.KeyDown)
            {
                PhysicalPressedKeys.Add(action);
            }
            else if (keyType == KeyType.KeyUp)
            {
                PhysicalPressedKeys.Remove(action);
            }
        }

        public void MoveMouseBy(int dx, int dy)
        {
            Events.Add(new HostEvent(HostEventKind.MouseMove, NowElapsed, MouseDx: dx, MouseDy: dy));
        }

        public void PressInteractKey(User32.VK interactKey)
        {
            Events.Add(new HostEvent(HostEventKind.PressInteract, NowElapsed, InteractKey: interactKey));
        }

        public async Task DelayAsync(TimeSpan duration, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Events.Add(new HostEvent(HostEventKind.Delay, NowElapsed, DelayDuration: duration));
            OnDelayHook?.Invoke(Events.Count, duration, ct);
            ct.ThrowIfCancellationRequested();

            if (duration <= TimeSpan.Zero)
            {
                return;
            }

            var delayTask = Task.Delay(duration, _timeProvider, ct);
            _timeProvider.Advance(duration);
            await delayTask.ConfigureAwait(false);
        }

        public void ClearOverlay()
        {
            ClearOverlayCount++;
            Events.Add(new HostEvent(HostEventKind.ClearOverlay, NowElapsed));
        }

        public void LogInformation(string message)
        {
        }

        public void OnTimedOutRecover()
        {
            TimedOutRecoverCount++;
            Events.Add(new HostEvent(HostEventKind.TimedOutRecover, NowElapsed));
        }
    }

    /// <summary>
    /// 验证 MovementKeySynchronizer 严格遵循先抬旧键、等待 30ms、再按新键，以及仅允许前进行走开启 Sprint 的互斥规则。
    /// </summary>
    [Fact]
    public async Task MovementKeySynchronizer_TransitionsAndSprintExclusion_FollowsReleaseThenDelayThenPress()
    {
        var timeProvider = new FakeTimeProvider();
        var events = new List<(string Op, TimeSpan At)>();
        var synchronizer = new MovementKeySynchronizer(
            (action, keyType) => events.Add(($"{action}:{keyType}", timeProvider.GetUtcNow().TimeOfDay)),
            async (duration, ct) =>
            {
                events.Add(($"Delay:{duration.TotalMilliseconds}ms", timeProvider.GetUtcNow().TimeOfDay));
                var task = Task.Delay(duration, timeProvider, ct);
                timeProvider.Advance(duration);
                await task;
            },
            TimeSpan.FromMilliseconds(30));

        // 1. 进入 Approaching (WalkToF = false)：先 W Down，隔 30ms 再 Sprint Down
        await synchronizer.ApplyAsync(new MovementInputState(true, true, false, StrafeDirection.None), CancellationToken.None);
        Assert.Equal("MoveForward:KeyDown", events[0].Op);
        Assert.Equal("Delay:30ms", events[1].Op);
        Assert.Equal("SprintKeyboard:KeyDown", events[2].Op);

        // 2. 切入 DodgingStrafe(Left)：先抬 Sprint 与 MoveForward，隔 30ms 后才按 MoveLeft（禁冲刺）
        events.Clear();
        await synchronizer.ApplyAsync(new MovementInputState(false, false, false, StrafeDirection.Left), CancellationToken.None);
        Assert.Equal("SprintKeyboard:KeyUp", events[0].Op);
        Assert.Equal("MoveForward:KeyUp", events[1].Op);
        Assert.Equal("Delay:30ms", events[2].Op);
        Assert.Equal("MoveLeft:KeyDown", events[3].Op);

        // 3. 切入 DodgingAdvance：先抬 MoveLeft，隔 30ms 再按 MoveForward（禁冲刺）
        events.Clear();
        await synchronizer.ApplyAsync(new MovementInputState(true, false, false, StrafeDirection.None), CancellationToken.None);
        Assert.Equal("MoveLeft:KeyUp", events[0].Op);
        Assert.Equal("Delay:30ms", events[1].Op);
        Assert.Equal("MoveForward:KeyDown", events[2].Op);
        Assert.DoesNotContain(events, e => e.Op == "SprintKeyboard:KeyDown");

        // 4. 恢复 Approaching 冲刺：MoveForward 已按下，直接补按 SprintKeyboard
        events.Clear();
        await synchronizer.ApplyAsync(new MovementInputState(true, true, false, StrafeDirection.None), CancellationToken.None);
        Assert.Single(events);
        Assert.Equal("SprintKeyboard:KeyDown", events[0].Op);
    }

    /// <summary>
    /// 命中交互键 F 时：必须在按 F 前先释放全部移动与冲刺键并等待 40ms，再按 PickVk 并清理遮罩与帧资源。
    /// </summary>
    [Fact]
    public async Task Runner_InteractKeyDetected_ReleasesAllWait40msThenPressesInteract()
    {
        var timeProvider = new FakeTimeProvider();
        var host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => idx == 3,
            InteractVk = User32.VK.VK_F
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await runner.RunAsync(CancellationToken.None);

        var pressIndex = host.Events.FindIndex(e => e.Kind == HostEventKind.PressInteract);
        Assert.True(pressIndex > 0);
        Assert.Equal(User32.VK.VK_F, host.Events[pressIndex].InteractKey);

        // 按 F 前紧邻 40ms 延时，且该延时之前已完成 SprintKeyboard/MoveForward 全释放
        var delayBeforePress = host.Events[pressIndex - 1];
        Assert.Equal(HostEventKind.Delay, delayBeforePress.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(40), delayBeforePress.DelayDuration);

        var eventsBefore40ms = host.Events.Take(pressIndex - 1).ToList();
        Assert.Contains(eventsBefore40ms, e => e.Kind == HostEventKind.Action && e.Action == GIActions.SprintKeyboard && e.KeyType == KeyType.KeyUp);
        Assert.Contains(eventsBefore40ms, e => e.Kind == HostEventKind.Action && e.Action == GIActions.MoveForward && e.KeyType == KeyType.KeyUp);

        Assert.Equal(host.CaptureCount, host.DisposedCaptureCount);
        Assert.Equal(1, host.ClearOverlayCount);
        Assert.Equal(0, host.TimedOutRecoverCount);
    }

    /// <summary>
    /// 运行中途被取消时：必须抛出取消异常、不按交互键也不传送重试，且在 finally 全释放移动键并清理遮罩。
    /// </summary>
    [Fact]
    public async Task Runner_CancelledMidRun_ReleasesAllKeysAndClearsOverlay()
    {
        var timeProvider = new FakeTimeProvider();
        using var cts = new CancellationTokenSource();
        var host = new FakeApproachHost(timeProvider)
        {
            OnDelayHook = (eventCount, _, _) =>
            {
                // 第 1 帧已按下 MoveForward + Sprint 后在循环等待期间触发取消
                if (eventCount >= 5)
                {
                    cts.Cancel();
                }
            }
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cts.Token));

        Assert.DoesNotContain(host.Events, e => e.Kind == HostEventKind.PressInteract);
        Assert.Equal(0, host.TimedOutRecoverCount);
        Assert.Equal(1, host.ClearOverlayCount);
        Assert.Equal(host.CaptureCount, host.DisposedCaptureCount);

        // 验证 finally 兜底已抬起全部移动和冲刺键
        var tailActions = host.Events.SkipWhile(e => e.Kind != HostEventKind.ClearOverlay)
            .ToList();
        Assert.Single(tailActions);
        var lastKeyUps = host.Events
            .Where(e => e.Kind == HostEventKind.Action && e.KeyType == KeyType.KeyUp)
            .Select(e => e.Action)
            .ToHashSet();
        Assert.Contains(GIActions.MoveForward, lastKeyUps);
        Assert.Contains(GIActions.SprintKeyboard, lastKeyUps);
        Assert.Contains(GIActions.MoveBackward, lastKeyUps);
        Assert.Contains(GIActions.MoveLeft, lastKeyUps);
        Assert.Contains(GIActions.MoveRight, lastKeyUps);
    }

    /// <summary>
    /// 推理阶段抛出异常时：当前帧视图仍须立即释放，同时 finally 全释放移动键并清遮罩。
    /// </summary>
    [Fact]
    public async Task Runner_ExceptionInDetectTree_DisposesFrameReleasesAllKeysAndClearsOverlay()
    {
        var timeProvider = new FakeTimeProvider();
        var host = new FakeApproachHost(timeProvider)
        {
            TreeProvider = idx => idx >= 1 ? throw new InvalidOperationException("ONNX failure") : new TreeBounds(860, 260, 200, 300)
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(CancellationToken.None));

        Assert.Equal(host.CaptureCount, host.DisposedCaptureCount);
        Assert.Equal(1, host.ClearOverlayCount);
        Assert.Contains(host.Events, e => e.Kind == HostEventKind.Action && e.Action == GIActions.MoveForward && e.KeyType == KeyType.KeyUp);
        Assert.Contains(host.Events, e => e.Kind == HostEventKind.Action && e.Action == GIActions.SprintKeyboard && e.KeyType == KeyType.KeyUp);
    }

    /// <summary>
    /// 仅当 FakeTimeProvider 累计推进到 60 秒总超时时才调用 OnTimedOutRecover，
    /// 期间经历绕行与 FallbackDirectWalk 均不提前退本，且调用超时恢复前已先全释放全部按键。
    /// </summary>
    [Fact]
    public async Task Runner_Reaches60SecondsTimeout_ReleasesAllKeysBeforeCallingRecover()
    {
        var timeProvider = new FakeTimeProvider();
        var fixedBlockedBox = new TreeBounds(860, 260, 200, 300);
        var host = new FakeApproachHost(timeProvider)
        {
            TreeProvider = _ => fixedBlockedBox
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await runner.RunAsync(CancellationToken.None);

        Assert.Equal(1, host.TimedOutRecoverCount);
        Assert.Equal(1, host.ClearOverlayCount);
        Assert.Equal(host.CaptureCount, host.DisposedCaptureCount);

        var recoverIndex = host.Events.FindIndex(e => e.Kind == HostEventKind.TimedOutRecover);
        Assert.True(recoverIndex > 0);
        Assert.True(host.Events[recoverIndex].Timestamp >= TimeSpan.FromSeconds(60));

        // 确认曾进入过左右横移绕行（未提前退出，走完绕行才降级直至 60s）
        Assert.Contains(host.Events, e => e.Kind == HostEventKind.Action && e.Action == GIActions.MoveRight && e.KeyType == KeyType.KeyDown);

        // 确认调用 OnTimedOutRecover 前先完成 5 键全释放 → 30ms 稳定等待 → 清除遮罩
        Assert.Equal(HostEventKind.ClearOverlay, host.Events[recoverIndex - 1].Kind);
        var delayBeforeRecover = host.Events[recoverIndex - 2];
        Assert.Equal(HostEventKind.Delay, delayBeforeRecover.Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(30), delayBeforeRecover.DelayDuration);

        var keyUpsJustBeforeRecover = host.Events
            .Skip(Math.Max(0, recoverIndex - 7))
            .Take(5)
            .Where(e => e.Kind == HostEventKind.Action && e.KeyType == KeyType.KeyUp)
            .Select(e => e.Action)
            .ToHashSet();
        Assert.Contains(GIActions.SprintKeyboard, keyUpsJustBeforeRecover);
        Assert.Contains(GIActions.MoveForward, keyUpsJustBeforeRecover);
        Assert.Contains(GIActions.MoveBackward, keyUpsJustBeforeRecover);
        Assert.Contains(GIActions.MoveLeft, keyUpsJustBeforeRecover);
        Assert.Contains(GIActions.MoveRight, keyUpsJustBeforeRecover);
    }

    /// <summary>
    /// 验证每帧优先查 F 后才按节流做古树推理，正常接近时不读取相机朝向。
    /// </summary>
    [Fact]
    public async Task Runner_ChecksInteractBeforeTreeDetection_AndThrottlesYoloInApproaching()
    {
        var timeProvider = new FakeTimeProvider();
        var host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => idx == 10
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await runner.RunAsync(CancellationToken.None);

        // 共 11 帧（第 0~10 帧，约 1 秒）：第 10 帧命中 F 跳过树检测，前 10 帧受 220ms 节流保护只跑约 4 次树检测
        Assert.Equal(11, host.CaptureCount);
        Assert.InRange(host.DetectTreeCallCount, 3, 5);
        Assert.Equal(0, host.CameraAngleCallCount);

        // 第 0 帧必然先 TryFindInteractKey 后 DetectTree
        Assert.Equal("TryFindInteractKey", host.FrameTrace[0]);
        Assert.Equal("DetectTree", host.FrameTrace[1]);
        // 最后一帧命中 F 后不再执行 DetectTree
        Assert.Equal("TryFindInteractKey", host.FrameTrace[^1]);
    }

    /// <summary>
    /// 验证停步对准（Realigning）阶段 Runner 同样受冷却间隔节流，冷却等待帧不会重复发送鼠标转向。
    /// </summary>
    [Fact]
    public async Task Runner_RealigningCooldown_ThrottlesTreeDetectAndDoesNotRepeatMouseMoves()
    {
        var timeProvider = new FakeTimeProvider();
        // 持续返回大幅右偏古树框，第 5 帧命中 F 退出
        var farRightBox = new TreeBounds(1300, 260, 180, 280);
        var host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => idx >= 5,
            TreeProvider = _ => farRightBox
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await runner.RunAsync(CancellationToken.None);

        // 第 0 帧切入 Realigning 并动一次鼠标，之后第 1 帧(90ms < 150ms)冷却跳过推理且不动鼠标，第 2 帧(190ms)再次推理动鼠标...
        // 总计 5 帧未命中 F 期间，推理与鼠标移动次数均为 3 次，且时间间隔严格 >= 150ms
        var mouseMoves = host.Events.Where(e => e.Kind == HostEventKind.MouseMove).ToList();
        Assert.Equal(host.DetectTreeCallCount, mouseMoves.Count);
        Assert.InRange(host.DetectTreeCallCount, 2, 3);
        for (var i = 1; i < mouseMoves.Count; i++)
        {
            Assert.True((mouseMoves[i].Timestamp - mouseMoves[i - 1].Timestamp).TotalMilliseconds >= 150);
        }
    }

    /// <summary>
    /// 验证当决策输出垂直抬头（MouseDeltaY < 0）且 MouseDeltaX == 0 时，Runner 同样透传垂直位移并等待稳定时长。
    /// </summary>
    [Fact]
    public async Task Runner_TopClippedPitchUpDecision_InvokesMoveMouseByNegativeDyAndSettles()
    {
        var timeProvider = new FakeTimeProvider();
        var topClippedBox = new TreeBounds(840, 2, 240, 320);
        var unclippedBox = new TreeBounds(840, 220, 240, 320);
        var host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => idx >= 3,
            TreeProvider = idx => idx == 0 ? topClippedBox : unclippedBox
        };
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);

        await runner.RunAsync(CancellationToken.None);

        var mouseMoves = host.Events.Where(e => e.Kind == HostEventKind.MouseMove).ToList();
        Assert.Single(mouseMoves);
        Assert.Equal(0, mouseMoves[0].MouseDx);
        Assert.Equal(-60, mouseMoves[0].MouseDy);

        var mouseMoveIndex = host.Events.FindIndex(e => e.Kind == HostEventKind.MouseMove);
        Assert.Equal(HostEventKind.Delay, host.Events[mouseMoveIndex + 1].Kind);
        Assert.Equal(TimeSpan.FromMilliseconds(90), host.Events[mouseMoveIndex + 1].DelayDuration);
    }

    /// <summary>
    /// 轮询等待期间发生外部暂停（抬起物理键且墙上时间经过 65s）：
    /// 恢复后必须扣除暂停耗时（不触发 60s 超时）、重新按顺序按下前进与冲刺键，并在命中 F 后全释放。
    /// </summary>
    [Fact]
    public async Task Runner_SuspendDuringPolling_RePressesKeysAndExcludesPausedDuration()
    {
        var timeProvider = new FakeTimeProvider();
        var suspendedOnce = false;
        var rePressedForward = false;
        var rePressedSprint = false;
        FakeApproachHost? host = null;
        host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => idx == 4,
            OnDelayHook = (_, duration, _) =>
            {
                if (!suspendedOnce && duration == TimeSpan.FromMilliseconds(100))
                {
                    suspendedOnce = true;
                    host!.SimulateSuspendInterruption(TimeSpan.FromSeconds(65));
                }
            },
            OnSimulateActionHook = (action, keyType) =>
            {
                if (suspendedOnce && keyType == KeyType.KeyDown)
                {
                    if (action == GIActions.MoveForward)
                    {
                        rePressedForward = true;
                    }
                    else if (action == GIActions.SprintKeyboard && rePressedForward)
                    {
                        rePressedSprint = true;
                    }
                }
            }
        };

        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);
        await runner.RunAsync(CancellationToken.None);

        Assert.True(suspendedOnce);
        Assert.True(rePressedForward);
        Assert.True(rePressedSprint);
        Assert.Equal(0, host.TimedOutRecoverCount);
        Assert.Empty(host.PhysicalPressedKeys);
        Assert.Contains(host.Events, e => e.Kind == HostEventKind.PressInteract);
    }

    /// <summary>
    /// 在按 W 后等待 Sprint 的 30ms 窗口内发生外部暂停抬键时，同步器必须在恢复后重新完整按 W→30ms→Sprint，
    /// 避免出现遗漏重按 W 只按 Sprint 的错位状态。
    /// </summary>
    [Fact]
    public async Task Runner_SuspendBeforeSprintDelay_ReconvergesForwardBeforeSprint()
    {
        var timeProvider = new FakeTimeProvider();
        var suspendedInSprintGap = false;
        FakeApproachHost? host = null;
        host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => idx >= 1,
            OnDelayHook = (_, duration, _) =>
            {
                if (!suspendedInSprintGap && duration == TimeSpan.FromMilliseconds(30))
                {
                    suspendedInSprintGap = true;
                    host!.SimulateSuspendInterruption(TimeSpan.FromSeconds(3));
                }
            }
        };

        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);
        await runner.RunAsync(CancellationToken.None);

        Assert.True(suspendedInSprintGap);
        var actionOps = host.Events
            .Where(e => e.Kind == HostEventKind.Action && e.KeyType == KeyType.KeyDown)
            .Select(e => e.Action)
            .ToList();
        // 首次按下 W → 暂停抬起 → 重新完整按 W 再按 Sprint
        Assert.Equal([GIActions.MoveForward, GIActions.MoveForward, GIActions.SprintKeyboard], actionOps);
        Assert.Empty(host.PhysicalPressedKeys);
    }

    /// <summary>
    /// 覆盖按键过渡 30ms、按 F 前 40ms、鼠标后 90ms 等敏感取消窗口：取消后物理键必全释放且遮罩必清 1 次。
    /// </summary>
    [Theory]
    [InlineData(30, false, false)]
    [InlineData(40, true, false)]
    [InlineData(90, false, true)]
    public async Task Runner_CancellationInSensitiveWindows_ReleasesAllAndClearsOverlay(
        int targetDelayMs,
        bool hitInteract,
        bool triggerMouseMove)
    {
        var timeProvider = new FakeTimeProvider();
        using var cts = new CancellationTokenSource();
        var cancelled = false;
        var host = new FakeApproachHost(timeProvider)
        {
            InteractHitPredicate = idx => hitInteract && idx >= 1,
            TreeProvider = _ => triggerMouseMove
                ? new TreeBounds(1300, 260, 180, 280)
                : new TreeBounds(860, 260, 200, 300),
            OnDelayHook = (_, duration, _) =>
            {
                if (!cancelled && duration == TimeSpan.FromMilliseconds(targetDelayMs))
                {
                    cancelled = true;
                    cts.Cancel();
                }
            }
        };

        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var runner = new PetrifiedTreeApproachRunner(planner, host, timeProvider);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cts.Token));

        Assert.True(cancelled);
        Assert.Equal(0, host.TimedOutRecoverCount);
        Assert.Equal(1, host.ClearOverlayCount);
        Assert.Empty(host.PhysicalPressedKeys);
        Assert.Equal(host.CaptureCount, host.DisposedCaptureCount);
    }

    /// <summary>
    /// 超时分支必须在调用阻塞的 OnTimedOutRecover 前先清除遮罩（且总计仅清 1 次）；
    /// ReleaseAll 单个 KeyUp 抛错时仍须释放其余按键并执行 ClearOverlay，不覆盖原始异常。
    /// </summary>
    [Fact]
    public async Task Runner_TimeoutClearsOverlayBeforeRecover_AndCleanupIsolatesReleaseErrors()
    {
        // 1. 超时分支 ClearOverlay 严格先于 TimedOutRecover 且只执行 1 次
        var tp1 = new FakeTimeProvider();
        var host1 = new FakeApproachHost(tp1)
        {
            TreeProvider = _ => new TreeBounds(860, 260, 200, 300)
        };
        var runner1 = new PetrifiedTreeApproachRunner(new PetrifiedTreeApproachPlanner(walkToF: false), host1, tp1);
        await runner1.RunAsync(CancellationToken.None);

        var clearIndex = host1.Events.FindIndex(e => e.Kind == HostEventKind.ClearOverlay);
        var recoverIndex = host1.Events.FindIndex(e => e.Kind == HostEventKind.TimedOutRecover);
        Assert.True(clearIndex >= 0 && clearIndex < recoverIndex);
        Assert.Equal(1, host1.ClearOverlayCount);

        // 2. 推理抛错 + ReleaseAll 中 Sprint KeyUp 抛错：不覆盖原始异常、仍释放其余键且仍清理遮罩
        var tp2 = new FakeTimeProvider();
        var host2 = new FakeApproachHost(tp2)
        {
            TreeProvider = idx => idx >= 1 ? throw new InvalidOperationException("ONNX crash") : new TreeBounds(860, 260, 200, 300),
            OnSimulateActionHook = (action, keyType) =>
            {
                if (action == GIActions.SprintKeyboard && keyType == KeyType.KeyUp)
                {
                    throw new InvalidOperationException("release error");
                }
            }
        };
        var runner2 = new PetrifiedTreeApproachRunner(new PetrifiedTreeApproachPlanner(walkToF: false), host2, tp2);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => runner2.RunAsync(CancellationToken.None));

        Assert.Equal("ONNX crash", ex.Message);
        Assert.Equal(1, host2.ClearOverlayCount);
        Assert.Contains(host2.Events, e => e.Kind == HostEventKind.Action && e.Action == GIActions.MoveForward && e.KeyType == KeyType.KeyUp);
        Assert.Contains(host2.Events, e => e.Kind == HostEventKind.Action && e.Action == GIActions.MoveLeft && e.KeyType == KeyType.KeyUp);
        Assert.Contains(host2.Events, e => e.Kind == HostEventKind.Action && e.Action == GIActions.MoveRight && e.KeyType == KeyType.KeyUp);
    }

    /// <summary>
    /// 模拟 WebSdk/Gamepad 虚拟后端暂停（TrySuspend 物理扫描不清除虚拟按键）：
    /// 暂停精准发生在第 2 个 100ms 轮询（恢复后有效 elapsed>=220ms 冷却已满，下一帧立刻 DetectTree 并切入 Realigning/Released），
    /// 严格断言恢复后未再发出任何新的 KeyDown，且在 MoveMouseBy 之前主动发出了 W/Sprint 等 5 个移动键的 KeyUp 并清空虚拟按键集合。
    /// </summary>
    [Fact]
    public async Task Runner_SuspendWithoutPhysicalKeyClear_ReleasesVirtualKeysBeforeRealign()
    {
        var timeProvider = new FakeTimeProvider();
        var pollDelayCount = 0;
        var suspendedOnce = false;
        var suspendEventIndex = -1;
        FakeApproachHost? host = null;
        host = new FakeApproachHost(timeProvider)
        {
            // 暂停前第 0 帧居中前进按下 W+Sprint；暂停后下一帧（立即满 220ms 冷却）返回大幅右偏框进入 Realigning（Released）
            TreeProvider = idx => suspendedOnce
                ? new TreeBounds(1300, 260, 180, 280)
                : new TreeBounds(860, 260, 200, 300),
            InteractHitPredicate = idx => idx >= 5,
            OnDelayHook = (_, duration, _) =>
            {
                if (duration == TimeSpan.FromMilliseconds(100))
                {
                    pollDelayCount++;
                    // 第 2 次 100ms 轮询结束后有效 elapsed=230ms >= DetectCooldownMs(220ms)，恢复后首帧即执行 DetectTree
                    if (!suspendedOnce && pollDelayCount == 2)
                    {
                        suspendedOnce = true;
                        suspendEventIndex = host!.Events.Count;
                        // 关键：clearPhysicalKeys = false 模拟虚拟后端未被 OS 物理扫描抬起
                        host.SimulateSuspendInterruption(TimeSpan.FromSeconds(2), clearPhysicalKeys: false);
                    }
                }
            }
        };

        var runner = new PetrifiedTreeApproachRunner(new PetrifiedTreeApproachPlanner(walkToF: false), host, timeProvider);
        await runner.RunAsync(CancellationToken.None);

        Assert.True(suspendedOnce);
        Assert.True(suspendEventIndex >= 0);

        var mouseIndex = host.Events.FindIndex(e => e.Kind == HostEventKind.MouseMove);
        Assert.True(mouseIndex > suspendEventIndex);

        var betweenSuspendAndMouse = host.Events
            .Skip(suspendEventIndex)
            .Take(mouseIndex - suspendEventIndex)
            .ToList();

        // 核心防回归断言（旧 R2 代码会失败）：暂停恢复到首次 Realigning 转向之间绝不能重按任何 KeyDown，且必须主动发出 5 个移动键 KeyUp
        Assert.DoesNotContain(betweenSuspendAndMouse, e => e.Kind == HostEventKind.Action && e.KeyType == KeyType.KeyDown);
        var keyUps = betweenSuspendAndMouse
            .Where(e => e.Kind == HostEventKind.Action && e.KeyType == KeyType.KeyUp)
            .Select(e => e.Action)
            .ToHashSet();
        Assert.Contains(GIActions.SprintKeyboard, keyUps);
        Assert.Contains(GIActions.MoveForward, keyUps);
        Assert.Contains(GIActions.MoveBackward, keyUps);
        Assert.Contains(GIActions.MoveLeft, keyUps);
        Assert.Contains(GIActions.MoveRight, keyUps);
        Assert.Empty(host.PhysicalPressedKeys);
    }

    /// <summary>
    /// 验证共享辅助 ReleaseAllActions（同时被 Host.Suspend 与 MovementKeySynchronizer.ReleaseAll 使用）
    /// 始终尝试释放全部 5 个移动动作，且单键抛错不会阻断后续按键释放。
    /// </summary>
    [Fact]
    public void MovementKeySynchronizer_ReleaseAllActions_AttemptsAllFiveKeysAndIsolatesErrors()
    {
        var released = new List<GIActions>();
        var errors = new List<Exception>();

        MovementKeySynchronizer.ReleaseAllActions(
            (action, keyType) =>
            {
                Assert.Equal(KeyType.KeyUp, keyType);
                released.Add(action);
                if (action == GIActions.MoveForward)
                {
                    throw new InvalidOperationException("simulated backend failure");
                }
            },
            errors.Add);

        Assert.Single(errors);
        Assert.Equal(
            [
                GIActions.SprintKeyboard,
                GIActions.MoveForward,
                GIActions.MoveBackward,
                GIActions.MoveLeft,
                GIActions.MoveRight
            ],
            released);
    }

    /// <summary>
    /// 在 DetectTree 推理期间被取消且返回偏心框（需停步转向 Realigning）时，
    /// 提交决策前必须再次检查取消，严禁发送鼠标转向位移。
    /// </summary>
    [Fact]
    public async Task Runner_CancelledDuringDetectTree_DoesNotMoveMouse()
    {
        var timeProvider = new FakeTimeProvider();
        using var cts = new CancellationTokenSource();
        var host = new FakeApproachHost(timeProvider)
        {
            TreeProvider = _ =>
            {
                cts.Cancel();
                return new TreeBounds(1300, 260, 180, 280);
            }
        };

        var runner = new PetrifiedTreeApproachRunner(new PetrifiedTreeApproachPlanner(walkToF: false), host, timeProvider);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cts.Token));

        Assert.DoesNotContain(host.Events, e => e.Kind == HostEventKind.MouseMove);
        Assert.Equal(1, host.ClearOverlayCount);
        Assert.Empty(host.PhysicalPressedKeys);
    }

    /// <summary>
    /// 命中交互键 F 后的 40ms 稳定等待期间若发生暂停（模拟暂停期间离开古树）：
    /// 恢复后必须丢弃旧帧键码并重新确认提示；直到后续帧再次看到 F 才按键退出。
    /// </summary>
    [Fact]
    public async Task Runner_SuspendDuringPostReleaseBeforeInteract_RechecksInteractBeforePressing()
    {
        var timeProvider = new FakeTimeProvider();
        var suspendedInInteractWait = false;
        FakeApproachHost? host = null;
        host = new FakeApproachHost(timeProvider)
        {
            // 第 0 帧命中 F → 40ms 内发生暂停 → 第 1 帧 F 已消失 → 第 3 帧重新出现 F
            InteractHitPredicate = idx => idx == 0 || idx >= 3,
            OnDelayHook = (_, duration, _) =>
            {
                if (!suspendedInInteractWait && duration == TimeSpan.FromMilliseconds(40))
                {
                    suspendedInInteractWait = true;
                    host!.SimulateSuspendInterruption(TimeSpan.FromSeconds(2));
                }
            }
        };

        var runner = new PetrifiedTreeApproachRunner(new PetrifiedTreeApproachPlanner(walkToF: false), host, timeProvider);
        await runner.RunAsync(CancellationToken.None);

        Assert.True(suspendedInInteractWait);
        Assert.Equal(1, host.Events.Count(e => e.Kind == HostEventKind.PressInteract));
        Assert.True(host.CaptureCount >= 4);
        Assert.Empty(host.PhysicalPressedKeys);
    }

    /// <summary>
    /// 上一轮普通轮询等待期间发生过暂停时，下一帧新采集到的交互键 F 本身已是暂停后的新鲜结果，
    /// 不得被上一轮遗留的 pendingSuspendReapply 标记误丢弃重检。
    /// </summary>
    [Fact]
    public async Task Runner_SuspendDuringPriorPoll_DoesNotDiscardFreshInteractKey()
    {
        var timeProvider = new FakeTimeProvider();
        var suspendedInPoll = false;
        FakeApproachHost? host = null;
        host = new FakeApproachHost(timeProvider)
        {
            // 第 0 帧未见 F → 100ms 轮询期间暂停 → 第 1 帧新截图命中 F，应直接按键退出而不多丢一帧
            InteractHitPredicate = idx => idx == 1,
            OnDelayHook = (_, duration, _) =>
            {
                if (!suspendedInPoll && duration == TimeSpan.FromMilliseconds(100))
                {
                    suspendedInPoll = true;
                    host!.SimulateSuspendInterruption(TimeSpan.FromSeconds(1));
                }
            }
        };

        var runner = new PetrifiedTreeApproachRunner(new PetrifiedTreeApproachPlanner(walkToF: false), host, timeProvider);
        await runner.RunAsync(CancellationToken.None);

        Assert.True(suspendedInPoll);
        Assert.Equal(2, host.CaptureCount);
        Assert.Equal(1, host.Events.Count(e => e.Kind == HostEventKind.PressInteract));
        Assert.Empty(host.PhysicalPressedKeys);
    }
}
