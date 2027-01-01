using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Monitor;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Genshin.Settings2;
using BetterGenshinImpact.View;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 跟随当前进程的游戏启停：显示和隐藏遮罩、监听键鼠、检查常见的识别干扰项。主程序和后台进程都需要。
/// 事件都在 UI 线程上触发。
/// </summary>
/// <param name="runtime">游戏运行环境</param>
/// <param name="maskWindowHost">遮罩窗口</param>
/// <param name="customHtmlMaskService">自定义网页遮罩</param>
/// <param name="logger">日志</param>
public sealed class GameCompanionService(GameRuntimeService runtime, IMaskWindowHost maskWindowHost,
    CustomHtmlMaskService customHtmlMaskService, ILogger<GameCompanionService> logger) : IHostedService, IDisposable
{
    /// <summary>
    /// 本机和桌面分身的键鼠监听；网页版云原神的键鼠由主程序处理。
    /// </summary>
    private readonly MouseKeyMonitor _mouseKeyMonitor = new();

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        runtime.Started += OnRuntimeStarted;
        runtime.Stopped += OnRuntimeStopped;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        runtime.Started -= OnRuntimeStarted;
        runtime.Stopped -= OnRuntimeStopped;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _mouseKeyMonitor.Dispose();

    /// <summary>
    /// 已能操作游戏：显示遮罩，开始监听键鼠。
    /// </summary>
    private void OnRuntimeStarted(object? sender, EventArgs e)
    {
        var current = runtime.Current!;
        maskWindowHost.Attach(current.Window.Viewport.ScreenRect);
        customHtmlMaskService.ShowIfEnabled();
        if (runtime.Kind != GameRuntimeKind.WebPage)
        {
            _mouseKeyMonitor.Subscribe(current.Window.Handle);
        }

        PrintSystemInfo(current);
    }

    /// <summary>
    /// 已停止操作游戏：隐藏遮罩，停止监听键鼠。
    /// </summary>
    private void OnRuntimeStopped(object? sender, EventArgs e)
    {
        maskWindowHost.Detach();
        _mouseKeyMonitor.Unsubscribe();
    }

    /// <summary>
    /// 截图器启动后输出运行环境信息，并检查常见的识别干扰项
    /// </summary>
    /// <param name="current">刚绑定的运行环境</param>
    private void PrintSystemInfo(GameRuntime current)
    {
        logger.LogInformation("更好的原神 {Version}", Global.Version);
        var systemInfo = current.SystemInfo;
        var width = systemInfo.GameScreenSize.Width;
        var height = systemInfo.GameScreenSize.Height;
        logger.LogInformation("遮罩窗口已启动，游戏大小{Width}x{Height}，素材缩放{Scale}，DPI缩放{Dpi}",
            width, height, systemInfo.AssetScale.ToString("F"), systemInfo.DpiScale);

        if (width * 9 != height * 16)
        {
            logger.LogError("当前游戏分辨率不是16:9，一条龙、配队识别、地图传送、地图追踪等所有独立任务与全自动任务相关功能，都将会无法正常使用！");
        }

        // MSIAfterburner.exe 在左上角会导致识别失败
        if (Process.GetProcessesByName("MSIAfterburner").Length > 0)
        {
            logger.LogWarning("检测到 MSI Afterburner 正在运行，如果信息位于特定UI上遮盖图像识别要素可能导致识别失败，请关闭MSI Afterburner 或者调整信息位置后重试！");
        }

        // 读取游戏注册表配置。网页版的游戏设置保存在云端，本机注册表里的是本地原神的设置，检查结果会误导用户
        if (runtime.Kind != GameRuntimeKind.WebPage)
        {
            GameSettingsChecker.LoadGameSettingsAndCheck();
        }
    }
}
