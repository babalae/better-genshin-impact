using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.Runtime.Win32;
using BetterGenshinImpact.View.Windows;
using System.ComponentModel;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 网页版云原神的游戏窗口，即宿主窗口。
/// <para>
/// 宿主是真实的顶层 Win32 窗口，所以前台判断和窗口移动监听都直接复用 Win32 实现。
/// 画面只占客户区的下面部分（上方是自绘标题栏），输入经 RTC 发往云端，截图来自视频流，都不依赖窗口的状态，
/// 因此覆写存活判断、画面区域、最小化、是否依赖前台和激活方式。
/// 必须在 UI 线程创建和释放。
/// </para>
/// </summary>
public sealed class WebPageGameWindow : Win32GameWindow
{
    private readonly CloudWebHostWindow _host;

    /// <summary>保护 <see cref="_screenRect"/>，画面区域会在多个线程上读取</summary>
    private readonly object _screenRectLock = new();

    /// <summary>最近一次有效的画面区域，窗口最小化期间沿用。尺寸固定，一开始就最小化时位置没有意义</summary>
    private RECT _screenRect = new(0, 0, CloudWebHostWindow.PictureWidth, CloudWebHostWindow.PictureHeight);

    public WebPageGameWindow(CloudWebHostWindow host) : base(host.Handle)
    {
        _host = host;
        _host.Closing += OnHostClosing;
    }

    /// <summary>
    /// 宿主窗口未关闭，且 RTC 通道为 open、已进入游戏。
    /// 注意：断开后截图器会停止，但不会自动刷新页面或重新绑定。网页版实例仍不响应热键，
    /// 用户可在主界面重新启动截图器；若页面自身无法恢复，则关闭网页版云原神窗口后从主实例重新启动。
    /// </summary>
    public override bool IsAlive => _host.IsGameReady;

    /// <summary>
    /// WebView2 页面固定以 100% 渲染，云端输入坐标不随宿主显示器的 DPI 缩放。
    /// 最小化后窗口没有客户区，沿用最小化之前的区域，任务已经算好的坐标仍然有效
    /// </summary>
    public override GameViewport Viewport
    {
        get
        {
            // 画面尺寸固定，位于客户区底部，与 WebView 的位置一致
            var hasClient = User32.GetClientRect(Handle, out var client) && client.Height > 0;
            var origin = new POINT(0, client.Height - CloudWebHostWindow.PictureHeight);
            var isValid = hasClient && User32.ClientToScreen(Handle, ref origin) && !User32.IsIconic(Handle);
            lock (_screenRectLock)
            {
                if (isValid)
                {
                    _screenRect = new RECT(origin.X, origin.Y,
                        origin.X + CloudWebHostWindow.PictureWidth, origin.Y + CloudWebHostWindow.PictureHeight);
                }

                return new GameViewport(_screenRect, 1f);
            }
        }
    }

    /// <summary>
    /// 始终为 false：最小化不影响输入和视频流截图。用 WGC 截图时，宿主会把最小化改为隐藏到后台
    /// （见 <see cref="CloudWebHostWindow.IsWindowCaptured"/>）
    /// </summary>
    public override bool IsMinimized => false;

    /// <summary>
    /// 输入经 RTC 发往云端，不需要前台：失焦后任务继续运行
    /// </summary>
    public override bool RequiresForeground => false;

    /// <summary>
    /// 不需要激活：窗口在后台、隐藏或最小化时都可以操作。窗口的显示和隐藏只由用户决定
    /// </summary>
    public override void Activate()
    {
    }

    /// <summary>
    /// 页面销毁前释放所有按下的按键（UI 线程上直接投递到页面）
    /// </summary>
    private void OnHostClosing(object? sender, CancelEventArgs e) => InputHub.ReleaseAll();

    protected override void Dispose(bool disposing)
    {
        _host.Closing -= OnHostClosing;
        base.Dispose(disposing);
    }
}
