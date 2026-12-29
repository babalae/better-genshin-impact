using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;

namespace BetterGI.Plugin.GeminiTeleport;

internal sealed class FastBigMapOpener(GeminiRuntime runtime, ILogger logger, CancellationToken ct)
{
    private const int EnterWaitMs = 20;
    private const int PollMs = 5;
    private const int TimeoutMs = 150;

    internal enum Result
    {
        AlreadyInBigMap,
        Triggered,
        TimedOut,
    }

    internal Task<Result> ExecuteAsync(
        long deadlineTick,
        Func<ImageRegion, bool> tryAcceptAlreadyOpenMap, Action<long> onActionTriggered) =>
        ExecuteCoreAsync(deadlineTick, ct, logger,
            () => Environment.TickCount64, ms => PreciseDelayHelper.DelayAsync(runtime, ms, ct),
            () => InspectFrame(tryAcceptAlreadyOpenMap), PressOpenChatKey,
            (x, y) => FastInputHelper.MoveTo1080P(runtime, x, y),
            () => runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE),
            () => runtime.Input.Foreground.Mouse.LeftButtonClick(),
            () => runtime.Input.Foreground.SimulateAction(GIActions.OpenMap), onActionTriggered);

    private void PressOpenChatKey()
    {
        if (GIActions.OpenChatScreen.ToActionKey() is KeyId.None or KeyId.Unknown)
        {
            runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_RETURN);
        }
        else
        {
            runtime.Input.Foreground.SimulateAction(GIActions.OpenChatScreen);
        }
    }

    private (bool AlreadyInBigMap, bool? PaimonVisible) InspectFrame(Func<ImageRegion, bool> tryAcceptAlreadyOpenMap)
    {
        ImageRegion frame;
        try
        {
            frame = runtime.CaptureToRectArea();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            logger.LogDebug(ex, "[GeminiOpen] fastOpen=True 快速开图截图失败");
            return (false, null);
        }

        using (frame)
        {
            bool? visible;
            try
            {
                visible = TryDetectPaimonVisible(frame.SrcMat);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                logger.LogDebug(ex, "[GeminiOpen] fastOpen=True 快速开图派蒙取色失败");
                return (false, null);
            }

            if (visible == true)
            {
                return (false, true);
            }

            return tryAcceptAlreadyOpenMap(frame) ? (true, null) : (false, visible);
        }
    }

    internal static async Task<Result> ExecuteCoreAsync(
        long deadlineTick, CancellationToken ct, ILogger logger,
        Func<long> getTick, Func<int, Task> delay, Func<(bool AlreadyInBigMap, bool? PaimonVisible)> inspectFrame,
        Action pressOpenChat, Action<int, int> moveTo1080P, Action pressEscape,
        Action leftButtonClick, Action pressOpenMap, Action<long> onActionTriggered)
    {
        ct.ThrowIfCancellationRequested();
        bool everSeen = false;
        if (deadlineTick - getTick() >= EnterWaitMs)
        {
            pressOpenChat();
            await delay(EnterWaitMs);

            long pollDeadline = Math.Min(getTick() + TimeoutMs, deadlineTick);
            while (getTick() < pollDeadline)
            {
                ct.ThrowIfCancellationRequested();
                var (alreadyInBigMap, visible) = inspectFrame();
                if (alreadyInBigMap)
                {
                    return Result.AlreadyInBigMap;
                }

                ct.ThrowIfCancellationRequested();
                long now = getTick();
                if (now >= pollDeadline)
                {
                    break;
                }

                // 首次明确判定消失即可触发，未知帧继续等待。
                if (visible == false)
                {
                    await delay(5);
                    ct.ThrowIfCancellationRequested();
                    moveTo1080P(168, 125);
                    await delay(5);
                    ct.ThrowIfCancellationRequested();
                    pressEscape();
                    await delay(15);
                    ct.ThrowIfCancellationRequested();
                    leftButtonClick();
                    ct.ThrowIfCancellationRequested();
                    pressOpenMap();
                    onActionTriggered(Stopwatch.GetTimestamp());
                    return Result.Triggered;
                }

                everSeen |= visible == true;
                await delay((int)Math.Min(PollMs, pollDeadline - now));
            }
        }

        ct.ThrowIfCancellationRequested();
        logger.LogDebug("[GeminiOpen] fastOpen=True 快速开图等待派蒙消失超时（期间见到派蒙={EverSeen}）", everSeen);
        return Result.TimedOut;
    }

    internal static bool? TryDetectPaimonVisible(Mat? srcMat)
    {
        if (srcMat is null || srcMat.IsDisposed || srcMat.Empty())
        {
            return null;
        }

        MatType type = srcMat.Type();
        bool hasAlpha = type == MatType.CV_8UC4;
        if (!hasAlpha && type != MatType.CV_8UC3)
        {
            return null;
        }

        int cols = srcMat.Cols;
        double k = cols / 1920.0;
        int x = (int)Math.Round(67 * k, MidpointRounding.AwayFromZero);
        int y = (int)Math.Round(32 * k, MidpointRounding.AwayFromZero);
        if (x < 0 || x >= cols || y < 0 || y >= srcMat.Rows)
        {
            return null;
        }

        int b, g, r;
        if (hasAlpha)
        {
            var pixel = srcMat.At<Vec4b>(y, x);
            (b, g, r) = (pixel.Item0, pixel.Item1, pixel.Item2);
        }
        else
        {
            var pixel = srcMat.At<Vec3b>(y, x);
            (b, g, r) = (pixel.Item0, pixel.Item1, pixel.Item2);
        }

        return Math.Abs(b - 143) <= 10 && Math.Abs(g - 196) <= 10 && Math.Abs(r - 233) <= 10;
    }
}
