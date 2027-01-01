using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing;

public partial class PathExecutor
{
    /// <summary>只用于路线的粗略接近与站定纠偏。首轮沿用原算法，停滞后把第二次机会交给帧差识别。</summary>
    private async Task<TurnRecovery?> TurnAtWaypoint(int target, int tolerance, bool autoSwitch)
    {
        if (!autoSwitch)
        {
            await WaitUntilRotatedTo(target, tolerance);
            return null;
        }

        var turn = new TurnRecovery();
        if (await TryTurnAtWaypoint(target, tolerance, turn, false)) return null;

        // 仍按原流程处理遮挡游戏的界面。手动停止时不能再发送按键。
        await WaitForTravelInput();
        await ResolveAnomalies();
        turn.SetGoal(tolerance, target);
        if (!await TryTurnAtWaypoint(target, tolerance, turn, true))
        {
            ct.ThrowIfCancellationRequested();
            throw new RetryException("自适应纠偏后仍未对准，重试当前路段");
        }

        return turn;
    }

    /// <summary>每轮保留原版的 52 次采样。复核结束前允许末次输入生效，不在收尾阶段补发指令。</summary>
    private async Task<bool> TryTurnAtWaypoint(int target, int tolerance, TurnRecovery turn, bool retry)
    {
        for (int count = 0; count < 52 || (retry && turn.ContinueRecovery()); count++)
        {
            if (count != 0) await _runtime.Delay(50, ct);
            await WaitForTravelInput(retry ? turn : null);
            if (retry && count == 0) Logger.LogInformation("转向异常，已启用自适应纠偏");
            long frameMs = Environment.TickCount64;
            if (retry && !turn.Ready(frameMs)) continue;

            int version = RunnerContext.Instance.SuspendVersion;
            if (retry) turn.BeginFrame(CanSendTravelInput(), version, frameMs);
            using var screen = _runtime.CaptureToRectArea();
            var frame = screen.SrcMat;
            var area = MapAssets.Get(frame.Width, frame.Height).MimiMapRect;
            using var miniMap = new Mat(frame, area);
            float angle = CameraOrientation.ComputeMiniMap(miniMap, out float confidence);
            if (!ValidTurnFrame(turn, retry, version)) continue;
            if (retry) angle = turn.Select(frame, area, angle, ref confidence);
            float diff = CameraRotateTask.Difference(angle, target);
            // 即使识别没有返回角度，也要丢弃暂停或失焦期间写入的参照。
            if (!ValidTurnFrame(turn, retry, version) || !float.IsFinite(diff)) continue;

            int dx = _rotateTask.GetRotationDx(diff);
            if (retry) dx = turn.PickDx(dx, diff, _runtime.SystemInfo.DpiScale);
            if (dx != 0)
            {
                InputHub.Foreground.Mouse.MoveMouseBy(dx, 0);
                if (!retry) turn.RecordPrimaryDx(dx);
            }

            if (Math.Abs(diff) < tolerance && (!retry || turn.CanFinish())) return true;
            if (!retry && turn.ShouldRecover(diff, tolerance, Environment.TickCount64)) return false;
        }

        return false;
    }

    /// <summary>首轮仅校验窗口和暂停版本，复核还需要保证相邻确认均来自有效画面。</summary>
    private bool ValidTurnFrame(TurnRecovery turn, bool retry, int version)
    {
        bool available = CanSendTravelInput();
        int current = RunnerContext.Instance.SuspendVersion;
        return retry ? turn.CheckFrame(available, current, Environment.TickCount64) : available && current == version;
    }

    /// <summary>行进中不做帧差。刚刚复核成功时，暂时忽略与已确认方向冲突的大幅跳变。</summary>
    private float CorrectWhileMoving(int target, ImageRegion screen, TurnRecovery? turn, int suspendVersion)
    {
        float angle = CameraOrientation.Compute(screen.SrcMat);
        if (!CanSendTravelInput() || suspendVersion != RunnerContext.Instance.SuspendVersion) return float.NaN;
        float reference = turn?.WalkReference(angle, target) ?? float.NaN;
        if (float.IsFinite(reference)) return CameraRotateTask.Difference(reference, target);

        float diff = CameraRotateTask.Difference(angle, target);
        if (float.IsFinite(diff) && diff != 0)
            InputHub.Foreground.Mouse.MoveMouseBy(_rotateTask.GetRotationDx(diff), 0);
        return diff;
    }

    /// <summary>复用赶路的窗口、运行环境和暂停检查，失焦时沿用原版等待行为。</summary>
    private async Task WaitForTravelInput(TurnRecovery? turn = null)
    {
        while (!CanSendTravelInput())
        {
            turn?.ResetTracking();
            await _runtime.Delay(50, ct);
        }
    }
}
