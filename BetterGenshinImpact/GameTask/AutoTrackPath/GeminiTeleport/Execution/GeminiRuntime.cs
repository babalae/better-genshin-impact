using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>一次传送只操作启动时绑定的 <see cref="GameRuntime"/>，统一处理暂停、取消与解绑中断。</summary>
internal sealed class GeminiRuntime(GameRuntime binding, CancellationToken ct)
{
    internal GameRuntime Binding { get; } = binding ?? throw new ArgumentNullException(nameof(binding));
    internal IGameWindow Window => Binding.Window;
    internal ISystemInfo SystemInfo => Binding.SystemInfo;
    internal TeleportCostCalibration Calibration { get; } = new();
    private bool _holdingLeft;

    internal IInputBackend Input
    {
        get
        {
            EnsureActive();
            return Binding.Input;
        }
    }

    private void CheckBinding()
    {
        ct.ThrowIfCancellationRequested();
        if (Binding.IsStopping)
        {
            throw new NormalEndException("游戏运行环境已停止");
        }
    }

    internal void EnsureActive()
    {
        CheckBinding();
        if (RunnerContext.Instance.IsSuspend || WindowNeedsActivation())
        {
            Calibration.Interrupt();
            // 暂停会释放按键，恢复后必须重新识别地图，不能接着发送原拖动的剩余位移。
            bool interrupted = _holdingLeft;
            if (interrupted)
            {
                ReleaseLeft();
            }

            Binding.Sleep(1, ct);
            CheckBinding();

            if (interrupted)
            {
                throw new RetryException("拖动中断，重新定位地图");
            }
        }
    }

    private bool WindowNeedsActivation()
        => Window.RequiresForeground ? !Window.IsForeground : Window.IsMinimized;

    internal void PressLeft()
    {
        Input.Foreground.Mouse.LeftButtonDown();
        _holdingLeft = true;
    }

    internal void ReleaseLeft()
    {
        _holdingLeft = false;
        // 取消也要松开左键；运行环境已停止时不向旧句柄发送输入。
        if (!Binding.IsStopping)
        {
            Binding.Input.Foreground.Mouse.LeftButtonUp();
        }
    }

    internal ImageRegion CaptureToRectArea()
    {
        EnsureActive();
        var frame = Binding.CaptureToRectArea();
        try
        {
            CheckBinding();
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    internal async Task Delay(int milliseconds, CancellationToken token)
    {
        EnsureActive();
        await Binding.Delay(milliseconds, token);
        EnsureActive();
    }

    internal void Sleep(int milliseconds, CancellationToken token)
    {
        EnsureActive();
        Binding.Sleep(milliseconds, token);
        EnsureActive();
    }
}
