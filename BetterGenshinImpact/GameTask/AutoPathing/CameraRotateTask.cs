using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Model.Area;
using System;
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
    {
        var cao = CameraOrientation.Compute(imageRegion.SrcMat);
        var diff = Difference(cao, targetOrientation);
        if (diff == 0)
        {
            return diff;
        }

        InputHub.Foreground.Mouse.MoveMouseBy(GetRotationDx(diff), 0);
        return diff;
    }

    /// <summary>计算当前朝向与目标之间的最短有符号偏角，正值需向左转。</summary>
    internal static float Difference(float camera, float target)
    {
        var diff = (camera - target + 180) % 360 - 180;
        return diff < -180 ? diff + 360 : diff;
    }

    /// <summary>复用相机原本的转向幅度。只在复核阶段另行限制输入。</summary>
    internal int GetRotationDx(float diff)
    {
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

        return (int)Math.Round(-controlRatio * diff * _dpi);
    }

    /// <summary>
    /// 转动视角到目标角度
    /// </summary>
    /// <param name="targetOrientation">目标角度</param>
    /// <param name="maxDiff">最大误差</param>
    /// <param name="maxTryTimes">最大尝试次数（超时时间）</param>
    /// <returns></returns>
    public async Task<bool> WaitUntilRotatedTo(int targetOrientation, int maxDiff, int maxTryTimes = 50)
    {
        bool isSuccessful = false;
        int count = 0;
        while (!ct.IsCancellationRequested)
        {
            using var screen = _runtime.CaptureToRectArea();
            if (Math.Abs(RotateToApproach(targetOrientation, screen)) < maxDiff)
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
