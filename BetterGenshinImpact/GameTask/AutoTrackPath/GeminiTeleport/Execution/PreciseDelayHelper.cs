using BetterGenshinImpact.GameTask.Common;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 高精度短延时辅助器：
/// &lt; 15 ms 绕过 Windows 默认 ~15.6ms 系统计时器精度限制（使用 Stopwatch + SpinWait）；
/// &gt;= 15 ms 使用宿主 <see cref="GeminiRuntime.Delay"/> 避免空占 CPU。
/// </summary>
internal static class PreciseDelayHelper
{
    public static async Task DelayAsync(GeminiRuntime runtime, int ms, CancellationToken ct)
    {
        runtime.EnsureActive();
        if (ms <= 0)
        {
            return;
        }

        if (ms >= 15)
        {
            await runtime.Delay(ms, ct);
            return;
        }

        var sw = Stopwatch.StartNew();
        var target = TimeSpan.FromMilliseconds(ms);
        while (sw.Elapsed < target)
        {
            ct.ThrowIfCancellationRequested();
            Thread.SpinWait(200);
        }
    }
}
