using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Model.Area;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>
/// 转动视角到目标角度
/// </summary>
/// <param name="runtime">本次运行使用的运行环境</param>
/// <param name="ct">取消令牌</param>
public class CameraRotateTask(GameRuntime runtime, CancellationToken ct)
{
    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime = runtime;

    private readonly double _dpi = runtime.SystemInfo.DpiScale;

    /// <summary>
    /// 向目标角度旋转
    /// </summary>
    /// <param name="targetOrientation"></param>
    /// <param name="imageRegion"></param>
    /// <returns></returns>
    public float RotateToApproach(float targetOrientation, ImageRegion imageRegion)
        => RotateToApproach(targetOrientation, imageRegion, null, 0);

    /// <summary>仅路线执行器传入本次转向的历史，其他调用仍使用原步长。</summary>
    internal float RotateToApproach(float targetOrientation, ImageRegion imageRegion, PathRotation? rotation, long capturedAt)
    {
        var cao = CameraOrientation.Compute(imageRegion.SrcMat, out var confidence);
        var diff = PathRotation.Difference(cao, targetOrientation);
        if (diff == 0 && rotation == null)
        {
            return diff;
        }

        // 平滑的旋转视角
        // todo dpi 和分辨率都会影响转动速度
        double controlRatio = 1;
        if (Math.Abs(diff) > 90)
        {
            controlRatio = 4;
        }
        else if (Math.Abs(diff) > 30)
        {
            controlRatio = 3;
        }
        else if (Math.Abs(diff) > 5)
        {
            controlRatio = 2;
        }

        var dx = (int)Math.Round(-controlRatio * diff * _dpi);
        if (rotation != null)
        {
            var age = Stopwatch.GetElapsedTime(capturedAt).TotalMilliseconds;
            if (!rotation.CanSend())
            {
                rotation.Interrupt();
                return float.NaN;
            }

            // 识别过慢或借用备用角度时，保留普通步长，避免据此预测放大。
            if (!PathRotation.IsReliable(diff, confidence, age))
            {
                rotation.Interrupt();
                if (!float.IsFinite(diff)) return float.NaN;
            }
            else
            {
                var frameMs = capturedAt * 1000.0 / Stopwatch.Frequency;
                dx = rotation.Walking
                    ? rotation.NextWalking(targetOrientation, diff, _dpi, dx, frameMs, frameMs + age)
                    : rotation.Next(diff, _dpi, dx);
            }
            if (dx == 0) return diff;
        }

        InputHub.Foreground.Mouse.MoveMouseBy(dx, 0);
        return diff;
    }

    /// <summary>
    /// 转动视角到目标角度
    /// </summary>
    /// <param name="targetOrientation">目标角度</param>
    /// <param name="maxDiff">最大误差</param>
    /// <param name="maxTryTimes">最大尝试次数（超时时间）</param>
    /// <returns></returns>
    public Task<bool> WaitUntilRotatedTo(int targetOrientation, int maxDiff, int maxTryTimes = 50)
        => WaitUntilRotatedTo(targetOrientation, maxDiff, null, maxTryTimes);

    /// <summary>换点时复用现有的取图、等待和超时流程，重试不沿用上次预测。</summary>
    internal async Task<bool> WaitUntilRotatedTo(int targetOrientation, int maxDiff, PathRotation? rotation, int maxTryTimes = 50)
    {
        bool isSuccessful = false;
        int count = 0;
        while (!ct.IsCancellationRequested)
        {
            var capturedAt = Stopwatch.GetTimestamp();
            using var screen = _runtime.CaptureToRectArea();
            var diff = RotateToApproach(targetOrientation, screen, rotation, capturedAt);
            if (rotation != null && !float.IsFinite(diff) && !rotation.CanSend()) return false;
            if (Math.Abs(diff) < maxDiff)
            {
                isSuccessful = true;
                break;
            }

            if (count > maxTryTimes)
            {
                Logger.LogWarning("视角转动到目标角度超时，停止转动");
                break;
            }

            await _runtime.Delay(50, ct);
            count++;
        }
        return isSuccessful;
    }
}
