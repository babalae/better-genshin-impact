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

// 等待、选择列表项、切换追踪或确认完成。
internal enum TrackStep { Wait, ClickChoice, ClickTrack, ClickStop, Confirmed }

// 开始和停止均需连续两帧确认六角星详情和按钮。停止必须见到本次点击后的状态变化。
internal sealed class RouteTrackingPanel(bool stopping = false)
{
    private PinScreen? _last; // 上一帧候选，用于连续确认
    private bool _requested; // 本次是否已经点击追踪或停止追踪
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
        if (stopping)
        {
            if (screen.Button == default) return TrackStep.Wait;
            if (_requested && screen.Tracking == TrackButton.Start) return TrackStep.Confirmed;
            if (_requested || screen.Tracking != TrackButton.Stop) return TrackStep.Wait;
            _requested = true;
            return TrackStep.ClickStop;
        }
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
            var screen = panel.Read(frame.CacheGreyMat, PinState.ExistingStar, stopping);
            var step = Advance(screen);
            if (step != TrackStep.Wait || i == 0 || i == 24)
                Logger.LogDebug("标记追踪面板 {Panel}，按钮 {Button}，操作 {Step}，目标 {At}",
                    screen.State, screen.Tracking, step, step is TrackStep.ClickChoice or TrackStep.ClickStop ? (Point?)screen.Button : null);
            if (step == TrackStep.Wait)
            {
                if (i >= 24)
                    throw new InvalidOperationException(stopping
                        ? "未能确认指定六角星已停止追踪，不再点击。"
                        : "未能确认六角星详情中的停止追踪按钮。");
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
        bool closed = false;
        for (int i = 0; i < 12; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var frame = MapMarkerNavigation.CaptureFrame(runtime, ct);
            if (Bv.IsInMainUi(frame) && (!stopping || !Bv.IsInBigMapUi(frame))) return;
            if (!closed && Bv.IsInBigMapUi(frame) && panel.Read(frame.CacheGreyMat).State == PinState.Map)
            {
                MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                closed = true;
                await runtime.Delay(550, ct);
                if (!stopping) return;
                continue;
            }
            await runtime.Delay(150, ct);
        }
        throw new InvalidOperationException("无法确认目标详情已关闭并返回主界面，停止操作。");
    }
}
