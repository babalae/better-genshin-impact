using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 仅执行已确认追踪的单节点移动，按键状态不跨节点共享。
internal sealed class MarkerWalker(GameRuntime runtime)
{
    // 持续读取小地图，主界面消失或退出时松键。
    internal async Task<NodeCommand> RunAsync(CancellationToken ct, MarkerMovement leg, Action<ImageRegion>? endJudgment)
    {
        MapMarkerNavigation.CheckBinding(runtime, ct);
        var clock = Stopwatch.StartNew();
        using var keys = new MovementKeys(runtime.Input.Foreground.Keyboard, action => action.ToActionKey().ToVK(),
            () => clock.ElapsedMilliseconds);
        using var stop = ct.Register(keys.Cancel);
        using var camera = new MiniMapPreprocessor();
        using var detector = new MapTargetDetector();
        var node = new SingleNodeNavigator(0, leg);
        Task? tap = null;
        CancellationTokenSource? tapCancellation = null;
        string? lastState = null;
        string? previousScene = null;
        // 记住输入前观测到的暂停，即使马上恢复也必须丢弃旧帧和旧指令。
        bool pausePending = false;

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (pausePending || RunnerContext.Instance.IsSuspend)
                {
                    pausePending = false;
                    clock.Stop();
                    await WaitForResumeAsync(keys, EndTapAsync, runtime.Delay, ct);
                    clock.Start();
                    detector.Reset();
                    node.Step(clock.ElapsedMilliseconds, "暂停", [], null, null, 1);
                    continue;
                }
                // 松键首帧仍要求独立环外扩，但可以作为新一圈的第一张观测。
                bool requireExpansion = node.RequireExpansion;
                if (tap is { IsCompleted: true } completed)
                {
                    await EndTapAsync();
                    ct.ThrowIfCancellationRequested();
                    if (completed.IsCompletedSuccessfully) node.TapReleased(clock.ElapsedMilliseconds, keys.LastTapHeldMs);
                }
                NodeCommand command;
                using (var frame = MapMarkerNavigation.CaptureFrame(runtime, ct))
                {
                    endJudgment?.Invoke(frame);
                    var scene = Bv.IsInBigMapUi(frame) ? "大地图" : Bv.IsInMainUi(frame) ? "主界面" : "其他";
                    if (scene != previousScene)
                    {
                        detector.Reset();
                        previousScene = scene;
                    }

                    var (now, heldMs, expiredAt) = keys.Sample(out var plainSince);
                    List<MapTarget> targets = [];
                    float? angle = null, confidence = null;
                    bool flying = false;
                    if (scene == "主界面")
                    {
                        (angle, confidence) = ObserveMiniMap(frame, camera);
                        targets = detector.Detect(frame.CacheGreyMat, false, MapAssets.Get(frame).MimiMapRect,
                            now, tap == null ? node.AligningWave(now) : null, requireExpansion: requireExpansion,
                            stoppedBull: tap == null ? node.StoppedBull(now) : null,
                            nearBull: tap == null && SingleNodeNavigator.CanCheckNear(angle, confidence) ? node.NearSearch(now) : null);
                        flying = leg.MoveMode == MoveModeEnum.Fly.Code && Bv.GetMotionStatus(frame) == MotionStatus.Fly;
                    }
                    else
                    {
                        keys.SetForward(false);
                        await EndTapAsync();
                    }

                    if (!CheckInput()) continue;
                    command = node.Step(now, scene, targets, angle, confidence, runtime.SystemInfo.DpiScale,
                        tap != null, flying, heldMs, expiredAt, plainSince);
                }

                if (command.State != lastState || command.TapKey != null)
                {
                    Logger.LogDebug("标记导航 {State}，{Kind}，距离 {Distance:F2}，微调 {Key} {Ms} ms",
                        command.State, MapTargetDetector.Bull, command.Distance is double d ? node.ToMapDistance(d) : (double?)null,
                        command.TapKey, command.TapMs);
                    lastState = command.State;
                }
                if (command.Finished) return command;

                if (command.TapKey is char key)
                {
                    // 先松开持续前进键，再独立计时短按，期间继续识别和响应取消。
                    bool wasWalking = keys.Walking;
                    keys.SetForward(false);
                    if (wasWalking) await Task.Delay(70, ct);
                    if (!CheckInput()) continue;
                    tapCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    tap = keys.TapAsync(key, command.TapMs, tapCancellation.Token);
                }
                else
                {
                    if (!CheckInput()) continue;
                    keys.SetForward(command.HoldW, command.HoldSprint, ct, command.Limit, () =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if (command.MouseDx != 0)
                            runtime.Input.Foreground.Mouse.MoveMouseBy(command.MouseDx, 0);
                        if (command.Dash) runtime.Input.Foreground.SimulateAction(GIActions.SprintMouse);
                        if (command.Jump) runtime.Input.Foreground.SimulateAction(GIActions.Jump);
                    });
                    // SetForward 成功松键后，才允许下一帧接续边界波纹。
                    if (command.BoundaryBull is { } bull) detector.ParkedAtBoundary(bull);
                }
                await Task.Delay(100, ct);
            }
        }
        finally
        {
            try
            {
                keys.SetForward(false);
            }
            finally
            {
                await EndTapAsync();
            }
        }

        // 暂停时回到循环开头统一松键和等待，不执行本帧剩余操作。
        bool CheckInput()
        {
            MapMarkerNavigation.CheckBinding(runtime, ct);
            if (!runtime.Window.IsAlive || runtime.Window.RequiresForeground && !runtime.Window.IsForeground)
                throw new InvalidOperationException("游戏已关闭或失去焦点。");
            pausePending = RunnerContext.Instance.IsSuspend;
            if (pausePending) return false;
            if (ChatUiHotkeyGuard.ShouldBlockHotkey(null))
                throw new InvalidOperationException("游戏进入聊天界面。");
            return true;
        }

        async Task EndTapAsync()
        {
            if (tap == null) return;
            var current = tap;
            using var cancellation = tapCancellation!;
            tap = null;
            tapCancellation = null;
            cancellation.Cancel();
            try
            {
                await current;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // 中止时也要等到按键已释放，再允许开始下一次追踪。
            }
            // 短按及松键等待期间的画面不能与松键后的新帧组成一圈扩张波纹。
            detector.Reset();
        }
    }

    // 等所有移动键释放后再进入运行环境的暂停等待，取消时不再恢复导航。
    internal static async Task WaitForResumeAsync(MovementKeys keys, Func<Task> endTap,
        Func<int, CancellationToken, Task> delay, CancellationToken ct)
    {
        keys.SetForward(false);
        await endTap();
        ct.ThrowIfCancellationRequested();
        await delay(100, ct);
        ct.ThrowIfCancellationRequested();
    }

    // 每次按下时解析用户绑定，释放时复用同一输入通道和实际键码，包括鼠标疾跑。
    internal sealed class MovementKeys(IKeyboardInput keyboard, Func<GIActions, User32.VK> resolve,
        Func<long> clock) : IDisposable
    {
        private readonly object _gate = new();
        private Timer? _timer;
        private long? _deadline;
        private long? _expiredAt;
        private long _held;
        private long _downAt;
        // 未持续冲刺的前进按键起点，松键后清空。
        private long? _plainSince;
        // 记录成功完成的前进短按，不计松键后的等待。
        internal long? LastTapHeldMs { get; private set; }
        private Exception? _releaseError;
        private User32.VK? _forward; // 持续前进实际按键
        private User32.VK? _sprint; // 持续疾跑实际按键

        // 微调前若仍在前进，需要等待游戏处理松键。
        internal bool Walking { get { lock (_gate) return _forward.HasValue; } }

        private long Held(long now) => _held + (_forward.HasValue ? now - _downAt : 0);

        internal (long Now, long Held, long? ExpiredAt) Sample() => Sample(out _);

        // 在同一锁内读取本次按键起点和累计时长。
        internal (long Now, long Held, long? ExpiredAt) Sample(out long? plainSince)
        {
            lock (_gate)
            {
                if (_releaseError != null) throw new InvalidOperationException("标记导航松键失败", _releaseError);
                long now = clock();
                var expired = _expiredAt;
                _expiredAt = null;
                plainSince = _plainSince;
                return (now, Held(now), expired);
            }
        }

        // 每节点只用一个单次计时器。旧回调排队后即使晚到，也只能检查当前截止时间。
        internal void CheckDeadline()
        {
            lock (_gate)
            {
                if (_deadline is not long until) return;
                long now = clock();
                if (now < until)
                {
                    _timer!.Change((int)(until - now), Timeout.Infinite);
                    return;
                }
                _expiredAt = now;
                Cancel();
            }
        }

        internal void Cancel()
        {
            lock (_gate)
            {
                try { StopForward(); }
                catch (Exception ex) { _releaseError = ex; }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _timer?.Dispose();
                _timer = null;
                StopForward();
            }
        }

        // 导航器给出相机相对方向，不能把方向字符当作用户的虚拟键码。
        internal async Task TapAsync(char direction, int duration, CancellationToken ct)
        {
            LastTapHeldMs = null;
            long pressed = 0, released = 0;
            ct.ThrowIfCancellationRequested();
            var vk = resolve(direction switch
            {
                'W' => GIActions.MoveForward,
                'S' => GIActions.MoveBackward,
                'A' => GIActions.MoveLeft,
                'D' => GIActions.MoveRight,
                _ => throw new ArgumentOutOfRangeException(nameof(direction))
            });
            ct.ThrowIfCancellationRequested();
            try
            {
                lock (_gate) keyboard.KeyDown(vk);
                pressed = Stopwatch.GetTimestamp();
                await Task.Delay(duration, ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate) keyboard.KeyUp(vk);
                released = Stopwatch.GetTimestamp();
            }
            await Task.Delay(70, ct).ConfigureAwait(false);
            if (direction == 'W' && !ct.IsCancellationRequested)
                LastTapHeldMs = (long)Stopwatch.GetElapsedTime(pressed, released).TotalMilliseconds;
        }

        // 主界面消失、暂停和异常退出共用此处松键，疾跑释放失败也要释放前进。
        private void StopForward()
        {
            _plainSince = null;
            if (_deadline != null) _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            _deadline = null;
            try { Release(ref _sprint); }
            finally
            {
                if (_forward.HasValue)
                {
                    _held = Held(clock());
                    Release(ref _forward);
                }
            }
        }

        internal void SetForward(bool hold, bool sprint = false, CancellationToken ct = default,
            ForwardLimit limit = default, Action? input = null)
        {
            lock (_gate)
            {
                if (!hold)
                {
                    StopForward();
                    input?.Invoke();
                    return;
                }
                ct.ThrowIfCancellationRequested();
                if (_releaseError != null) throw new InvalidOperationException("标记导航松键失败", _releaseError);
                if (!sprint) Release(ref _sprint);
                var key = _forward ?? resolve(GIActions.MoveForward);
                long now = clock();
                // 识别期间也可能越过截止点。过期指令不能重新按下前进键或附带冲刺、起跳。
                if (_forward == null && limit.Remaining(now, _held) > 0)
                {
                    _downAt = now;
                    _forward = key;
                    keyboard.KeyDown(key);
                }
                now = clock();
                long remaining = limit.Remaining(now, Held(now));
                if (remaining <= 0)
                {
                    _expiredAt ??= now;
                    StopForward();
                    return;
                }
                _expiredAt = null;
                if (_deadline != now + remaining)
                {
                    _deadline = now + remaining;
                    _timer ??= new Timer(_ => CheckDeadline());
                    _timer.Change((int)remaining, Timeout.Infinite);
                }
                if (sprint) _plainSince = null;
                else _plainSince ??= now;
                if (sprint && _sprint == null)
                {
                    ct.ThrowIfCancellationRequested();
                    _sprint = resolve(GIActions.SprintMouse);
                    keyboard.KeyDown(_sprint.Value);
                }
                input?.Invoke();
            }
        }

        // 只释放由本节点按下的键。
        private void Release(ref User32.VK? key)
        {
            if (key is not { } vk) return;
            keyboard.KeyUp(vk);
            key = null;
        }
    }

    // 复用小地图预处理器读取视角和置信度。
    private static (float, float) ObserveMiniMap(ImageRegion frame, MiniMapPreprocessor camera)
    {
        var rect = MapAssets.Get(frame).MimiMapRect;
        using var mini = new Mat(frame.SrcMat, rect);
        using var normalized = new Mat();
        using var bgr = new Mat();
        if (mini.Channels() == 4)
            Cv2.CvtColor(mini, bgr, ColorConversionCodes.BGRA2BGR);
        Cv2.Resize(bgr.Empty() ? mini : bgr, normalized, new Size(212, 212));
        return camera.PredictRotationWithConfidence(normalized);
    }
}
