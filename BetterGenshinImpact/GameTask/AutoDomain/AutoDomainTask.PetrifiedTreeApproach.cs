using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using System;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using static Vanara.PInvoke.User32;

namespace BetterGenshinImpact.GameTask.AutoDomain;

public partial class AutoDomainTask
{
    private const int ApproachPollIntervalMs = 100;
    private const int ApproachDetectIntervalMs = 250;
    private const int ApproachKeyTransitionDelayMs = 30;
    private const long ApproachTotalTimeoutMs = 60_000;

    /// <summary>
    /// 走到石化古树处：每帧优先检测交互键 F，低频复用 DetectTree 进行横向 A/D 纠偏与扩幅交替绕障。
    /// 注：与原 WalkToPressF 一致，本阶段耗时（含偶发暂停）按挂钟计入 60s 总超时。
    /// </summary>
    private async Task WalkToPetrifiedTree()
    {
        if (_ct.IsCancellationRequested)
        {
            return;
        }

        await Task.Run(() =>
        {
            var tracker = new PetrifiedTreeApproachTracker();
            var startTick = Environment.TickCount64;
            var nextDetectTick = 0L;
            var activeStrafe = 0;

            try
            {
                StartForwardAndSprint();

                while (!_ct.IsCancellationRequested)
                {
                    TreeApproachCommand? dodgeCommand = null;

                    // 显式块提前释放 frame，避免在绕障或 Sleep 期间持有旧帧
                    using (var frame = _runtime.CaptureToRectArea())
                    {
                        if (TryPressInteractKey(frame))
                        {
                            return;
                        }

                        if (HandleApproachTimeoutIfNeeded(Environment.TickCount64 - startTick))
                        {
                            return;
                        }

                        if (Environment.TickCount64 >= nextDetectTick)
                        {
                            var rect = DetectTree(frame);
                            _ct.ThrowIfCancellationRequested();

                            // 在推理结束后重算节流，避免慢推理下节流失效
                            var afterDetect = Environment.TickCount64;
                            nextDetectTick = afterDetect + ApproachDetectIntervalMs;

                            var cmd = tracker.Update(afterDetect - startTick, rect, frame.Width);
                            if (cmd.IsDodge)
                            {
                                dodgeCommand = cmd;
                            }
                            else
                            {
                                SetApproachStrafe(ref activeStrafe, cmd.Strafe);
                            }
                        }
                    }

                    if (dodgeCommand is { } dodge)
                    {
                        Logger.LogInformation(
                            "自动秘境：接近古树疑似受阻，执行第 {Count} 次横移绕障（方向 {Dir}，{Ms}ms）",
                            dodge.DodgeCount,
                            dodge.Strafe < 0 ? "左" : "右",
                            dodge.DodgeDurationMs);

                        if (ExecuteApproachDodge(dodge.Strafe, dodge.DodgeDurationMs, startTick, ref activeStrafe))
                        {
                            return;
                        }

                        SetApproachStrafe(ref activeStrafe, 0);
                        _runtime.Sleep(ApproachKeyTransitionDelayMs, _ct);
                        StartForwardAndSprint();
                        var afterDodge = Environment.TickCount64;
                        tracker.OnDodgeCompleted(afterDodge - startTick);
                        nextDetectTick = afterDodge + ApproachDetectIntervalMs;
                        continue;
                    }

                    _runtime.Sleep(ApproachPollIntervalMs, _ct);
                }
            }
            finally
            {
                ReleaseApproachKeys();
                _runtime.MaskWindowDrawingBoard.ClearAll();
            }
        }, _ct);
    }

    /// <summary>
    /// 检测当前帧交互键提示；命中后立即按键并返回 true。
    /// </summary>
    private bool TryPressInteractKey(ImageRegion frame)
    {
        var pickAssets = AutoPickAssets.Get(frame, _allConfig.AutoPickConfig.PickKey);
        using var fRect = frame.Find(pickAssets.PickRo);
        if (fRect.IsEmpty())
        {
            return false;
        }

        Logger.LogInformation("检测到交互键");
        InputHub.Foreground.Keyboard.KeyPress(pickAssets.PickVk);
        return true;
    }

    /// <summary>
    /// 按 100ms 步进执行纯横移绕障：每步检 F 与总超时，并按累计步长计数防暂停跳过剩余位移。
    /// </summary>
    private bool ExecuteApproachDodge(int strafe, int durationMs, long startTick, ref int activeStrafe)
    {
        StopForwardAndSprint();
        _runtime.Sleep(ApproachKeyTransitionDelayMs, _ct);
        SetApproachStrafe(ref activeStrafe, strafe);

        var elapsedDodgeMs = 0;
        while (elapsedDodgeMs < durationMs)
        {
            using (var frame = _runtime.CaptureToRectArea())
            {
                if (TryPressInteractKey(frame))
                {
                    return true;
                }
            }

            if (HandleApproachTimeoutIfNeeded(Environment.TickCount64 - startTick))
            {
                return true;
            }

            var stepMs = Math.Min(ApproachPollIntervalMs, durationMs - elapsedDodgeMs);
            _runtime.Sleep(stepMs, _ct);
            elapsedDodgeMs += stepMs;
        }

        return false;
    }

    /// <summary>
    /// 超过总时长后先释放移动键并清空遮罩，再执行同步阻塞的七天神像传送恢复。
    /// </summary>
    private bool HandleApproachTimeoutIfNeeded(long elapsedMs)
    {
        if (elapsedMs < ApproachTotalTimeoutMs)
        {
            return false;
        }

        ReleaseApproachKeys();
        _runtime.MaskWindowDrawingBoard.ClearAll();
        Logger.LogWarning("自动秘境：{Text}", "前往目标位置处超时，如果选择了秘境名称，将在传送后重试秘境！");
        Avatar.TpForRecover(_runtime, _allConfig, _ct, new RetryException("前往目标位置处超时，先传送到七天神像，然后重试秘境"));
        return true;
    }

    /// <summary>
    /// 按“先前进后等 30ms 再冲刺”启动移动；斜向纠偏期间不主动松开 Shift。
    /// </summary>
    private void StartForwardAndSprint()
    {
        InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
        if (!_taskParam.WalkToF)
        {
            _runtime.Sleep(ApproachKeyTransitionDelayMs, _ct);
            InputHub.Foreground.SimulateAction(GIActions.SprintKeyboard, KeyType.KeyDown);
        }
    }

    /// <summary>
    /// 停止前进与冲刺按键。
    /// </summary>
    private void StopForwardAndSprint()
    {
        if (!_taskParam.WalkToF)
        {
            TryReleaseAction(GIActions.SprintKeyboard);
        }

        TryReleaseAction(GIActions.MoveForward);
    }

    /// <summary>
    /// 切换横移方向：仅在变化时发键，左右互切之间保留 30ms 间隔。
    /// </summary>
    private void SetApproachStrafe(ref int activeStrafe, int nextStrafe)
    {
        if (nextStrafe == activeStrafe)
        {
            return;
        }

        if (activeStrafe != 0)
        {
            TryReleaseAction(activeStrafe < 0 ? GIActions.MoveLeft : GIActions.MoveRight);
            if (nextStrafe != 0)
            {
                _runtime.Sleep(ApproachKeyTransitionDelayMs, _ct);
            }
        }

        if (nextStrafe != 0)
        {
            InputHub.Foreground.SimulateAction(nextStrafe < 0 ? GIActions.MoveLeft : GIActions.MoveRight, KeyType.KeyDown);
        }

        activeStrafe = nextStrafe;
    }

    /// <summary>
    /// 逐键隔离释放本阶段可能按下的移动与冲刺键。
    /// </summary>
    private void ReleaseApproachKeys()
    {
        StopForwardAndSprint();
        TryReleaseAction(GIActions.MoveLeft);
        TryReleaseAction(GIActions.MoveRight);
    }

    /// <summary>
    /// 抬起单个动作键并隔离异常；若绑定为鼠标键且当前未按下则跳过，避免产生孤立抬起消息。
    /// </summary>
    private static void TryReleaseAction(GIActions action)
    {
        try
        {
            var key = action.ToActionKey();
            if (key is KeyId.None or KeyId.Unknown)
            {
                return;
            }

            var vk = key.ToVK();
            if (vk is VK.VK_LBUTTON or VK.VK_RBUTTON or VK.VK_MBUTTON or VK.VK_XBUTTON1 or VK.VK_XBUTTON2
                && !InputHub.Foreground.IsKeyDown(vk))
            {
                return;
            }

            InputHub.Foreground.SimulateAction(action, KeyType.KeyUp);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "自动秘境：释放按键 {Action} 失败", action);
        }
    }
}
