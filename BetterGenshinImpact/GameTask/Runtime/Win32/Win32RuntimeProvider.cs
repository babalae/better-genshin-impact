using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input.Backends.Win32;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Runtime.Win32;

/// <summary>
/// 本机 Win32 游戏窗口的运行环境：本地原神、Windows 版云原神
/// </summary>
public sealed class Win32RuntimeProvider(
    IConfigService configService,
    IMaskWindowDrawingBoard maskWindowDrawingBoard,
    IMaskWindowMapState maskWindowMapState,
    ILogger<Win32RuntimeProvider> logger)
    : IGameRuntimeProvider
{
    public GameRuntimeKind Kind => GameRuntimeKind.Win32Window;

    /// <summary>
    /// 找到游戏窗口就附着；找不到时，开启了关联启动则启动游戏后附着，否则提示并返回原因
    /// </summary>
    public async Task<GameRuntimeAcquisition> AcquireAsync(CancellationToken ct)
    {
        var config = configService.Get();
        DisableGenshinHdrIfNeeded(config);

        var hWnd = SystemControl.FindGenshinImpactHandle();
        var isLaunched = hWnd == IntPtr.Zero;
        if (hWnd == IntPtr.Zero)
        {
            var startConfig = config.GenshinStartConfig;
            if (startConfig.LinkedStartEnabled)
            {
                if (string.IsNullOrEmpty(startConfig.InstallPath))
                {
                    return Fail("没有找到原神的安装路径");
                }

                if (!File.Exists(startConfig.InstallPath))
                {
                    return Fail($"原神启动路径 {startConfig.InstallPath} 不存在，请前往 启动——同时启动原神——原神安装路径 重新进行配置！");
                }

                // 两个设置都只在游戏启动时读取，必须在启动前改
                WindowedOptimizationRegistryHelper.DisableIfEnabled(config, logger, startConfig.InstallPath);
                var autoHdrDisabled = DisableWindowsAutoHdrIfNeeded(config);
                // 启动参数指定分辨率时游戏会改写自己的注册表，启动前备份，窗口出现后写回
                var displayRegistryGuard = startConfig.RestoreDisplaySettingsAfterLaunch
                    ? GenshinDisplayRegistryGuard.TryBackup(startConfig.InstallPath, SystemControl.GetGenshinStartArguments(), logger)
                    : null;
                hWnd = await SystemControl.StartFromLocalAsync(startConfig.InstallPath);
                if (autoHdrDisabled)
                {
                    RestoreWindowsAutoHdrAfterGameExit(hWnd);
                }

                displayRegistryGuard?.RestoreAfterLaunch(hWnd);

                if (hWnd == IntPtr.Zero)
                {
                    return GameRuntimeAcquisition.Failure("已启动原神，但一直没有找到游戏窗口");
                }
            }

            if (hWnd == IntPtr.Zero)
            {
                return Fail("未找到原神窗口，请先启动原神！");
            }
        }

        ct.ThrowIfCancellationRequested();
        return GameRuntimeAcquisition.Success(AttachTo(hWnd, isLaunched));
    }

    /// <summary>
    /// 提示用户并返回原因。不等待用户关闭提示，否则没有人在电脑前时，后面的启动请求会一直等待
    /// </summary>
    private static GameRuntimeAcquisition Fail(string reason)
    {
        _ = ThemedMessageBox.ErrorAsync(reason);
        return GameRuntimeAcquisition.Failure(reason);
    }

    /// <summary>
    /// 附着到指定的游戏窗口，手动选窗也走这里。在 UI 线程上调用
    /// </summary>
    /// <param name="hWnd">游戏窗口</param>
    /// <param name="isLaunched">游戏是否刚由 BetterGI 启动，还需要加载和进入</param>
    public GameRuntime AttachTo(nint hWnd, bool isLaunched = false)
    {
        // 激活窗口，保证后面能够正常获取窗口信息
        SystemControl.ActivateWindow(hWnd);

        var window = new Win32GameWindow(hWnd);
        IGameCapture? capture = null;
        try
        {
            if (window.IsMinimized)
            {
                throw new ArgumentException("游戏窗口不能最小化");
            }

            // 先按画面区域构建 SystemInfo：分辨率不合规时在启动截图器之前失败
            var systemInfo = new SystemInfo(window.Viewport, maskWindowDrawingBoard);

            var config = configService.Get();
            DisableWindowedOptimizationForRunningGame(config, hWnd);
            capture = GameCaptureFactory.Create(GetCaptureMode(config));
            capture.Start(hWnd, GameCaptureSettings.From(config));
            var runtime = new GameRuntime(Kind, window, capture, new Win32InputBackend(hWnd), systemInfo,
                maskWindowDrawingBoard, maskWindowMapState) { IsEntering = isLaunched };

            // 自动查找、关联启动、手动选窗都经过这里；同一个游戏进程只通知一次
            StarwardPlaytime.TryRecord(window, config.GenshinStartConfig);
            return runtime;
        }
        catch
        {
            capture?.Dispose();
            window.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 结束游戏进程：已绑定时只结束绑定窗口所属的进程名
    /// </summary>
    public Task CloseGameAsync(GameRuntime? current)
    {
        SystemControl.CloseGameProcesses(current?.Window);
        return Task.CompletedTask;
    }

    private static CaptureModes GetCaptureMode(AllConfig config)
    {
        try
        {
            return config.CaptureMode.ToCaptureMode();
        }
        catch (Exception)
        {
            config.CaptureMode = CaptureModes.BitBlt.ToString();
            return CaptureModes.BitBlt;
        }
    }

    /// <summary>
    /// 游戏已经在运行时改窗口化优化，只对下次启动生效；这次改到了正在运行的 exe 就提示重启
    /// </summary>
    private void DisableWindowedOptimizationForRunningGame(AllConfig config, nint hWnd)
    {
        if (!WindowedOptimizationRegistryHelper.IsEnabled(config))
        {
            return;
        }

        var runningExePath = SystemControl.GetProcessImagePath(hWnd);
        var changed = WindowedOptimizationRegistryHelper.DisableIfEnabled(config, logger, runningExePath, config.GenshinStartConfig.InstallPath);
        if (runningExePath != null && changed.Contains(runningExePath, StringComparer.OrdinalIgnoreCase))
        {
            logger.LogWarning("已关闭原神的 Windows 窗口化优化，当前 BitBlt 截图可能异常，请重启游戏后生效");
        }
    }

    private void DisableGenshinHdrIfNeeded(AllConfig config)
    {
        if (!config.GenshinStartConfig.AutoDisableGenshinHdrEnabled)
        {
            return;
        }

        if (!GenshinHdrRegistryHelper.TryDisableHdr(out _))
        {
            return;
        }

        // 这行日志可能看不到
        logger.LogWarning("检测到原神 HDR 已开启并已自动关闭。如游戏已在运行，请重启游戏后生效。");
    }

    /// <summary>
    /// 由 BetterGI 启动游戏前，临时关闭 Windows 对游戏 exe 的“自动 HDR”。
    /// 游戏内 HDR 关闭时，系统的自动 HDR 仍会把画面转成 HDR，导致截图偏色、识别失败
    /// </summary>
    private bool DisableWindowsAutoHdrIfNeeded(AllConfig config)
    {
        if (!config.GenshinStartConfig.AutoDisableGenshinHdrEnabled)
        {
            return false;
        }

        try
        {
            if (!WindowsAutoHdrRegistryHelper.TryDisableForLaunch(config.GenshinStartConfig.InstallPath, out var message))
            {
                return false;
            }

            logger.LogInformation("启动游戏前临时关闭 Windows 自动 HDR（{Message}），游戏退出后恢复", message);
            return true;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "关闭 Windows 自动 HDR 失败");
            return false;
        }
    }

    /// <summary>
    /// 系统只在游戏启动时读取自动 HDR 设置，游戏进程退出后再写回原值。
    /// 没找到游戏窗口时直接写回；BetterGI 先于游戏退出时由 App.OnExit 写回
    /// </summary>
    private void RestoreWindowsAutoHdrAfterGameExit(nint hWnd)
    {
        var process = hWnd == IntPtr.Zero ? null : SystemControl.GetProcessByHandle(hWnd);
        if (process == null)
        {
            WindowsAutoHdrRegistryHelper.Restore();
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using (process)
                {
                    await process.WaitForExitAsync();
                }
            }
            catch (Exception e)
            {
                logger.LogDebug(e, "等待游戏进程退出失败");
            }

            if (WindowsAutoHdrRegistryHelper.Restore())
            {
                logger.LogInformation("游戏已退出，已恢复 Windows 自动 HDR 设置");
            }
        });
    }
}
