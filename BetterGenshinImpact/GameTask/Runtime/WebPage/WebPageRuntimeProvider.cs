using BetterGenshinImpact.Core.Input.Backends.WebSdk;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using Fischless.GameCapture;
using Fischless.GameCapture.Graphics;
using Microsoft.Extensions.Logging;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Size = OpenCvSharp.Size;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 网页版云原神的运行环境：打开（或复用）宿主窗口，等待进入游戏后，组装窗口、截图（视频流或 WGC）和 WebSdk 输入。
/// <para>
/// 宿主窗口由本类持有，<see cref="GameRuntime.Dispose"/> 不会关闭它（与"停止截图器不关闭本地游戏"一致）。
/// </para>
/// <para>
/// 固定 1080P 的宿主窗口默认在后台渲染，由用户在主程序决定是否显示。用户关闭窗口只是收起；
/// 关闭游戏（<see cref="CloseGameAsync"/>）才真正关闭窗口，后台进程随之退出。
/// </para>
/// </summary>
public sealed class WebPageRuntimeProvider(
    Func<CloudWebHostWindow> hostFactory,
    IConfigService configService,
    IMaskWindowDrawingBoard maskWindowDrawingBoard,
    IMaskWindowMapState maskWindowMapState,
    ILogger<WebPageRuntimeProvider> logger) : IGameRuntimeProvider
{
    /// <summary>
    /// 等待视频流第一帧的最长时间
    /// </summary>
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(5);

    private CloudWebHostWindow? _host;

    public GameRuntimeKind Kind => GameRuntimeKind.WebPage;

    /// <summary>
    /// 关闭宿主窗口前停止运行环境，由 GameRuntimeService 设置。
    /// </summary>
    public Func<Task>? StopCaptureBeforeCloseAsync { private get; set; }

    /// <summary>
    /// 网页版云原神窗口是否显示在桌面上。在 UI 线程上读取
    /// </summary>
    public bool IsHostOnDesktop => _host?.IsOnDesktop == true;

    /// <summary>
    /// <see cref="IsHostOnDesktop"/> 可能发生变化，在 UI 线程上触发
    /// </summary>
    public event EventHandler? IsHostOnDesktopChanged;

    /// <summary>
    /// 网页版云原神停在登录页，需要用户登录。任意线程可读
    /// </summary>
    public bool NeedsLogin => _host?.NeedsLogin == true;

    /// <summary>
    /// <see cref="NeedsLogin"/> 变化，在 UI 线程上触发
    /// </summary>
    public event EventHandler? NeedsLoginChanged;

    /// <summary>
    /// 网页版云原神窗口的标题，由后台进程按账号名称设置
    /// </summary>
    public string HostTitle { get; set; } = "网页版云原神";

    public async Task<GameRuntimeAcquisition> AcquireAsync(CancellationToken ct)
    {
        var host = EnsureHost();
        if (!host.IsGameReady)
        {
            logger.LogInformation("等待进入网页版云原神，可能需要登录或排队");
        }

        if (!await host.WaitGameReadyAsync(ct))
        {
            return GameRuntimeAcquisition.Failure(host.FailureReason ?? "网页版云原神已关闭");
        }

        var window = new WebPageGameWindow(host);
        IGameCapture? capture = null;
        try
        {
            // 先按画面区域构建 SystemInfo：分辨率不合规时在启动截图器之前失败
            var systemInfo = new SystemInfo(window.Viewport, maskWindowDrawingBoard);

            // 不读本地原神的截图模式（CaptureMode）：config.json 由所有实例共享，网页版改了会影响 Primary
            if (configService.Get().CloudWebCaptureMode == CloudWebCaptureMode.VideoStream)
            {
                capture = await StartVideoCaptureAsync(host, systemInfo, ct);
                if (host.IsClosed)
                {
                    capture?.Dispose();
                    window.Dispose();
                    return GameRuntimeAcquisition.Failure("网页版云原神窗口已关闭，取消启动截图器");
                }
            }

            // WGC 截的是窗口，最小化后没有画面；视频流不受影响，允许最小化
            host.IsWindowCaptured = capture == null;
            if (capture == null)
            {
                // WGC 使用 GraphicsCapture。与 Win32 路径一样在 UI 线程上创建（帧池用 Direct3D11CaptureFramePool.Create）
                capture = new GraphicsCapture(pictureHeight: CloudWebHostWindow.PictureHeight);
                capture.Start(host.Handle, GameCaptureSettings.From(configService.Get()));
            }

            // 输入坐标与截图使用同一块画面区域
            var input = new WebSdkInputBackend(host.Bridge!, () => window.Viewport.ScreenRect);
            return GameRuntimeAcquisition.Success(
                new GameRuntime(Kind, window, capture, input, systemInfo, maskWindowDrawingBoard, maskWindowMapState) { IsEntering = true });
        }
        catch
        {
            capture?.Dispose();
            window.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 启动视频流截图并等待第一帧。取不到画面时返回 null，由调用方改用 WGC：
    /// 取帧依赖网页版云原神页面的实现和 WebView2 版本，其中任何一个变化都不应让截图器无法启动
    /// </summary>
    private async Task<IGameCapture?> StartVideoCaptureAsync(CloudWebHostWindow host, ISystemInfo systemInfo, CancellationToken ct)
    {
        var area = systemInfo.CaptureAreaRect;
        var capture = new WebPageVideoCapture(host.VideoBridge!, host.Dispatcher, new Size(area.Width, area.Height), logger);
        try
        {
            capture.Start(host.Handle);
            var elapsed = Stopwatch.StartNew();
            while (!host.IsClosed && elapsed.Elapsed < FirstFrameTimeout)
            {
                if (capture.HasFrame)
                {
                    return capture;
                }

                await Task.Delay(50, ct);
            }

            logger.LogWarning("没有收到网页版云原神的视频流画面，本次改用 WindowsGraphicsCapture 截图");
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotImplementedException)
        {
            logger.LogWarning(e, "无法读取网页版云原神的视频流，本次改用 WindowsGraphicsCapture 截图");
        }
        catch
        {
            capture.Dispose();
            throw;
        }

        capture.Dispose();
        return null;
    }

    /// <summary>
    /// 退出并关闭网页版云原神，后台进程随之退出（见 <see cref="OnHostClosed"/>）。没有打开时不做任何事
    /// </summary>
    public Task CloseGameAsync(GameRuntime? current)
    {
        var dispatcher = Application.Current.Dispatcher;
        return dispatcher.CheckAccess() ? CloseHostAsync() : dispatcher.InvokeAsync(CloseHostAsync).Task.Unwrap();
    }

    /// <summary>
    /// 关闭宿主窗口。在 UI 线程上调用
    /// </summary>
    private Task CloseHostAsync() => _host?.CloseGameAsync() ?? Task.CompletedTask;

    /// <summary>
    /// 将后台 1080P 网页宿主移到鼠标所在的屏幕并激活，供用户完成登录或直接操作页面。
    /// </summary>
    public void ShowHostForInteraction()
    {
        var dispatcher = Application.Current.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            EnsureHost().ShowForInteraction();
        }
        else
        {
            dispatcher.Invoke(() => EnsureHost().ShowForInteraction());
        }
    }

    /// <summary>
    /// 把网页版云原神窗口隐藏到后台，页面和任务照常运行。在 UI 线程上调用
    /// </summary>
    public void HideHost() => _host?.HideToBackground();

    /// <summary>
    /// 把视频流画面交给主程序直接读取，用于预览。在 UI 线程上调用
    /// </summary>
    /// <param name="processId">主程序的进程标识</param>
    /// <returns>在主程序中有效的共享内存句柄；没有使用视频流截图时为 0</returns>
    public nint ShareVideo(int processId) => _host?.VideoBridge?.ShareWith(processId) ?? 0;

    /// <summary>
    /// 已打开的宿主直接复用，不改变它的显示状态，否则新建；已经断开或出错的换一个新的，保持原来是否显示。在 UI 线程上调用
    /// </summary>
    private CloudWebHostWindow EnsureHost()
    {
        var isVisible = false;
        if (_host is { } existing)
        {
            // 正在关闭的也直接返回，由调用方按已关闭处理：进程随后就会退出，不能再打开新窗口
            if (existing.IsClosed || !existing.IsBroken)
            {
                return existing;
            }

            // 先放弃引用，关闭旧窗口时不会退出进程
            isVisible = existing.IsOnDesktop;
            _host = null;
            // 截图器已经随断开停止；这里正处于新的启动过程中，不能再请求停止
            existing.StopCaptureBeforeCloseAsync = null;
            _ = existing.CloseGameAsync();
        }

        var host = hostFactory();
        host.Title = HostTitle;
        host.StopCaptureBeforeCloseAsync = StopCaptureBeforeCloseAsync;
        host.Closed += OnHostClosed;
        host.IsOnDesktopChanged += (_, e) => IsHostOnDesktopChanged?.Invoke(this, e);
        host.NeedsLoginChanged += (_, e) => NeedsLoginChanged?.Invoke(this, e);
        _host = host;

        // 宿主保留完整 1920x1080 画面并在虚拟屏幕外渲染；主程序直接读取视频流显示预览。
        host.ShowAsBackgroundHost();
        if (isVisible)
        {
            host.ShowForInteraction();
        }

        return host;
    }

    /// <summary>
    /// 网页版云原神关闭后，后台进程没有别的事可做，随之退出。
    /// </summary>
    private void OnHostClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_host, sender))
        {
            // 重新连接时换下的旧窗口
            return;
        }

        _host = null;

        var app = Application.Current;
        if (app != null && !app.Dispatcher.HasShutdownStarted)
        {
            logger.LogInformation("网页版云原神已关闭，后台进程退出");
            app.Dispatcher.BeginInvoke(new Action(app.Shutdown));
        }
    }
}
