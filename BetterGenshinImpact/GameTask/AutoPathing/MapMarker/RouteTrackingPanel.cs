using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 等待、选择列表项、点击追踪或确认完成。
internal enum TrackStep { Wait, ClickChoice, ClickTrack, Confirmed }

// 仅当连续两帧出现六角星的“停止追踪”按钮时确认成功。已追踪的标记不再重复点击。
internal sealed class RouteTrackingPanel
{
    private PinScreen? _last; // 上一帧候选，用于连续确认
    private bool _requested; // 本次是否已经点击追踪
    private bool _choseTarget; // 本次是否已经选择列表项

    // 只在允许的状态下推进一步，避免重复点击。
    public TrackStep Advance(PinScreen screen)
    {
        if (_last != screen)
        {
            _last = screen;
            return TrackStep.Wait;
        }
        if (!_requested && !_choseTarget && screen.Button != default && screen.State == PinState.ChooseStar)
        {
            _choseTarget = true;
            return TrackStep.ClickChoice;
        }
        if (screen.State != PinState.ExistingStar) return TrackStep.Wait;
        if (screen.Tracking == TrackButton.Stop) return TrackStep.Confirmed;
        if (!_requested && screen.Tracking == TrackButton.Start && screen.Button != default)
        {
            _requested = true;
            return TrackStep.ClickTrack;
        }
        return TrackStep.Wait;
    }

    // 确认六角星详情中的追踪状态后关闭地图。
    public async Task SelectAsync(GameRuntime runtime, MapMarkerPanel panel, int width, int height, CancellationToken ct)
    {
        // 已点击图标，等待详情进入。确认追踪后仍停留在详情中，需先关闭详情再关地图。
        ct.ThrowIfCancellationRequested();
        await runtime.Delay(450, ct);
        for (int i = 0; ; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var frame = MapMarkerNavigation.CaptureFrame(runtime, ct);
            var screen = panel.Read(frame.CacheGreyMat, PinState.ExistingStar);
            var step = Advance(screen);
            if (step != TrackStep.Wait || i == 0 || i == 24)
                Logger.LogDebug("标记追踪面板 {Panel}，按钮 {Button}，操作 {Step}，目标 {At}",
                    screen.State, screen.Tracking, step, step == TrackStep.ClickChoice ? (Point?)screen.Button : null);
            if (step == TrackStep.Wait)
            {
                if (i >= 24)
                    throw new InvalidOperationException("未能确认六角星详情中的停止追踪按钮。");
                await runtime.Delay(130, ct);
                continue;
            }

            MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
            if (step == TrackStep.Confirmed)
            {
                runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                break;
            }

            frame.ClickTo(screen.Button.X, screen.Button.Y);
            await runtime.Delay(420, ct);
            // 点击列表项和追踪按钮都只允许一次，每次点击后重新等待完整的确认时间。
            i = -1;
        }

        await runtime.Delay(500, ct);
        for (int i = 0; i < 12; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var frame = MapMarkerNavigation.CaptureFrame(runtime, ct);
            if (Bv.IsInMainUi(frame)) return;
            if (Bv.IsInBigMapUi(frame) && panel.Read(frame.CacheGreyMat).State == PinState.Map)
            {
                MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                await runtime.Delay(550, ct);
                return;
            }
            await runtime.Delay(150, ct);
        }
        throw new InvalidOperationException("无法确认目标详情已关闭，停止操作。");
    }
}
