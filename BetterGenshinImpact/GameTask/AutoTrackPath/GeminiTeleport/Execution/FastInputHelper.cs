using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Helpers;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 极速前景输入辅助器：
/// 绕过宿主 <see cref="DesktopRegion"/> 内置的 50ms+50ms (~115ms) 固定睡眠，
/// 统一通过 <c>_runtime.Input.Foreground.Mouse</c> 发送 20ms 干净点击并精确返回按下时间戳。
/// </summary>
internal static class FastInputHelper
{
    public const int DefaultClickHoldMs = 20;
    public const int DefaultPreDownMs = 5;

    public static void MoveToCapture(GeminiRuntime runtime, int captureWidth, int captureHeight, double clickX, double clickY)
    {
        var realRect = SystemControl.GetCaptureRect(runtime.Window.Handle);
        if (realRect.Width <= 0 || realRect.Height <= 0)
        {
            realRect = runtime.SystemInfo.CaptureAreaRect;
        }

        double scaleX = realRect.Width / Math.Max(1.0d, captureWidth);
        double scaleY = realRect.Height / Math.Max(1.0d, captureHeight);
        double desktopX = realRect.X + clickX * scaleX;
        double desktopY = realRect.Y + clickY * scaleY;

        var area = PrimaryScreen.WorkingArea;
        double absX = desktopX * 65535.0 / Math.Max(1, area.Width);
        double absY = desktopY * 65535.0 / Math.Max(1, area.Height);
        runtime.Input.Foreground.Mouse.MoveMouseTo(absX, absY);
    }

    public static void MoveTo1080P(GeminiRuntime runtime, double x1080, double y1080)
        => MoveToCapture(runtime, 1920, 1080, x1080, y1080);

    public static async Task<long> FastClickCaptureAsync(
        GeminiRuntime runtime,
        int captureWidth,
        int captureHeight,
        double clickX,
        double clickY,
        int preDownMs = DefaultPreDownMs,
        int holdMs = DefaultClickHoldMs,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        MoveToCapture(runtime, captureWidth, captureHeight, clickX, clickY);
        if (preDownMs > 0)
        {
            await PreciseDelayHelper.DelayAsync(runtime, preDownMs, ct);
        }

        long clickDownTick = Stopwatch.GetTimestamp();
        runtime.PressLeft();
        try
        {
            if (holdMs > 0)
            {
                await PreciseDelayHelper.DelayAsync(runtime, holdMs, ct);
            }
        }
        finally
        {
            runtime.ReleaseLeft();
        }

        return clickDownTick;
    }

    public static Task<long> FastClick1080PAsync(
        GeminiRuntime runtime,
        double x1080,
        double y1080,
        int preDownMs = DefaultPreDownMs,
        int holdMs = DefaultClickHoldMs,
        CancellationToken ct = default)
        => FastClickCaptureAsync(runtime, 1920, 1080, x1080, y1080, preDownMs, holdMs, ct);

    public static async Task<long> FastClickRegionAsync(
        GeminiRuntime runtime,
        Region region,
        int preDownMs = DefaultPreDownMs,
        int holdMs = DefaultClickHoldMs,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        runtime.EnsureActive();
        region.Move();
        if (preDownMs > 0)
        {
            await PreciseDelayHelper.DelayAsync(runtime, preDownMs, ct);
        }

        long clickDownTick = Stopwatch.GetTimestamp();
        runtime.PressLeft();
        try
        {
            if (holdMs > 0)
            {
                await PreciseDelayHelper.DelayAsync(runtime, holdMs, ct);
            }
        }
        finally
        {
            runtime.ReleaseLeft();
        }

        return clickDownTick;
    }
}
