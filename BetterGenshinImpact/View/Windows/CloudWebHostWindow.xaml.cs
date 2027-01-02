using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input.Backends.WebSdk;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.DpiAwareness;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Infrastructure.WebView;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using Vanara.PInvoke;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows;

/// <summary>
/// 网页版云原神渲染宿主：承载页面、注入输入 SDK、轮询 SDK 状态判断游戏是否就绪。
/// <para>
/// 本窗口默认放在虚拟屏幕外：用户自己点“启动”时自动显示，任务打开的留在后台，由主程序启动页的“显示画面”显示。用户关闭它只是收起，不影响正在做的任务；
/// 由 WebPageRuntimeProvider 创建、持有和真正关闭。
/// </para>
/// <para>
/// 游戏画面固定为 1920x1080 物理像素（不随 DPI 缩放），截图与识图直接工作在 1080P 下。
/// 画面位于客户区底部，上方是自绘标题栏，标题栏高度随 DPI 变化。
/// 页面也固定按 100% 渲染，不跟随系统缩放（见 <see cref="ConfigureController"/>）。
/// WPF 的 WebView2 控件不公开 CoreWebView2Controller、无法关闭系统缩放，所以这里直接在窗口句柄上托管 Controller。
/// </para>
/// <para>
/// 注意：RTC 断开（断网、被踢下线等）后只会让 <see cref="IsGameReady"/> 变为 false，截图器随之停止；
/// 这里不会自动刷新页面，也不会自动重新绑定；用户在主程序点“重新连接”后，由 WebPageRuntimeProvider 换一个新窗口。
/// </para>
/// </summary>
public partial class CloudWebHostWindow : FluentWindow
{
    /// <summary>
    /// 游戏画面的尺寸（物理像素），锁定为 1080P
    /// </summary>
    public const int PictureWidth = 1920;
    public const int PictureHeight = 1080;

    /// <summary>
    /// 已就绪后连续多少次查询未就绪才判定为断开，避免单次查询失败就停掉任务
    /// </summary>
    private const int DisconnectThreshold = 3;

    /// <summary>
    /// 网页版云原神地址。不使用页面自带的 autobegin=1：它只在打开页面后才登录时有效，已经登录的页面仍停在首页；
    /// 而且它一登录就进入游戏，奖励弹窗来不及出现。进入游戏统一由 <see cref="TryEnterGameAsync"/> 完成
    /// </summary>
    private const string CloudGameUrl = "https://ys.mihoyo.com/cloud/";

    /// <summary>
    /// 连续多少次查询都需要登录才提示用户：页面刚加载、还没有恢复登录状态时也会短暂显示未登录的首页
    /// </summary>
    private const int LoginThreshold = 5;

    /// <summary>
    /// 连续多少次查询停在登录后的首页才进入游戏：页面登录 2 秒后才查询奖励，弹窗随后出现，进入游戏后不再显示
    /// </summary>
    private const int EnterGameThreshold = 4;

    /// <summary>
    /// 等待页面退出游戏的上限，正常约 1 秒
    /// </summary>
    private static readonly TimeSpan ExitGameTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 所属账号的 ID，决定使用哪个浏览器数据目录
    /// </summary>
    private readonly string _accountId;

    private readonly ILogger<CloudWebHostWindow> _logger;

    /// <summary>
    /// WebView2 环境入口；网页版云原神的浏览器参数（禁用遮挡检测和后台降频）定义在环境入口中
    /// </summary>
    private readonly IWebViewEnvironmentProvider _environmentProvider;

    /// <summary>
    /// 软件的通用设置，用于跟随主程序的主题
    /// </summary>
    private readonly CommonConfig _commonConfig;

    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>
    /// 直接托管在本窗口句柄上的 WebView2，页面初始化完成后可用，随窗口关闭释放。只在 UI 线程访问
    /// </summary>
    private CoreWebView2Controller? _controller;

    private volatile bool _isGameReady;

    /// <summary>
    /// <see cref="NeedsLogin"/> 的值
    /// </summary>
    private volatile bool _needsLogin;

    /// <summary>
    /// <see cref="FailureReason"/> 的值
    /// </summary>
    private volatile string? _failureReason;

    /// <summary>
    /// 曾经进入过游戏
    /// </summary>
    private volatile bool _hasBeenReady;

    /// <summary>
    /// 正在进行的关闭，见 <see cref="CloseGameAsync"/>
    /// </summary>
    private Task? _closeTask;

    /// <summary>
    /// 关闭前的步骤都已完成，可以关闭窗口；在此之前用户关闭窗口只是收起
    /// </summary>
    private bool _isCloseAllowed;

    /// <summary>
    /// 连续多少次查询需要登录
    /// </summary>
    private int _loginCount;

    /// <summary>
    /// 连续多少次查询停在登录后的首页
    /// </summary>
    private int _homeCount;

    /// <summary>
    /// 已经自动点击过“进入游戏”
    /// </summary>
    private bool _hasClickedEnterGame;

    /// <summary>
    /// <see cref="IsClosed"/> 的值
    /// </summary>
    private volatile bool _isClosed;
    private bool _polling;

    /// <summary>
    /// 是否隐藏在后台：窗口仍保持显示状态，但位于虚拟屏幕外，也不出现在任务栏
    /// </summary>
    private bool _isInBackground;

    /// <summary>
    /// <see cref="IsWindowCaptured"/> 的值
    /// </summary>
    private bool _isWindowCaptured;
    private int _notReadyCount;
    private string? _lastNotReadyReason;

    public CloudWebHostWindow(InstanceBootstrap bootstrap, IWebViewEnvironmentProvider environmentProvider,
        IConfigService configService, ILogger<CloudWebHostWindow> logger)
    {
        _accountId = bootstrap.Context is { IsWebView: true, AccountId: { } accountId }
            ? accountId
            : throw new InvalidOperationException("只有网页版云原神的后台进程可以打开网页版云原神窗口");
        _environmentProvider = environmentProvider;
        _commonConfig = configService.Get().CommonConfig;
        _logger = logger;

        // 主题平时由主窗口应用，而后台进程没有主窗口
        WindowHelper.ApplyApplicationTheme(_commonConfig.CurrentThemeType);
        _commonConfig.PropertyChanged += OnCommonConfigChanged;

        InitializeComponent();
        WindowTitleBar.WndProcInvoked += OnTitleBarWndProc;
        // 宿主窗口仍主动启用 Per-Monitor DPI 感知，避免它在主窗口初始化时序变化后被 Windows
        // 虚拟化客户区尺寸和坐标，确保画面的 1920x1080 不随系统缩放变化。
        this.InitializeDpiAwareness();
        _statusTimer.Tick += OnStatusTimerTick;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateControllerBounds();
        StateChanged += OnStateChanged;
        // 页面里的下拉框、输入法候选框等需要知道窗口移动了
        LocationChanged += (_, _) => _controller?.NotifyParentWindowPositionChanged();
        // 窗口激活时把键盘焦点交给页面，否则用户登录时输入不进去
        Activated += (_, _) => _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        Closing += OnClosing;
        Closed += OnClosed;
    }

    /// <summary>
    /// 窗口句柄，窗口显示后可用
    /// </summary>
    public nint Handle { get; private set; }

    /// <summary>
    /// 输入 SDK 调用桥，页面初始化完成后可用。随窗口关闭释放
    /// </summary>
    public WebView2InputBridge? Bridge { get; private set; }

    /// <summary>
    /// 视频流取帧桥，页面初始化完成后可用。随窗口关闭释放
    /// </summary>
    public WebPageVideoBridge? VideoBridge { get; private set; }

    /// <summary>
    /// 关闭窗口前停止截图和截图调度，由运行环境提供。
    /// </summary>
    public Func<Task>? StopCaptureBeforeCloseAsync { get; set; }

    /// <summary>
    /// RTC 数据通道为 open 且游戏数据已开始。任意线程可读。
    /// 断开后不会自动恢复绑定，见类注释
    /// </summary>
    public bool IsGameReady => _isGameReady && !_isClosed;

    /// <summary>
    /// 已经关闭，或正在关闭。任意线程可读
    /// </summary>
    public bool IsClosed => _isClosed;

    /// <summary>
    /// 停在登录页，需要用户登录。任意线程可读
    /// </summary>
    public bool NeedsLogin => _needsLogin && !_isClosed;

    /// <summary>
    /// <see cref="NeedsLogin"/> 变化，在 UI 线程上触发
    /// </summary>
    public event EventHandler? NeedsLoginChanged;

    /// <summary>
    /// 页面无法继续使用的原因，例如网页进程异常退出；正常时为 null
    /// </summary>
    public string? FailureReason => _failureReason;

    /// <summary>
    /// 页面已经不能恢复：发生了错误，或进入游戏后断开了连接。重新连接时要换一个新窗口
    /// </summary>
    public bool IsBroken => _failureReason is not null || (_hasBeenReady && !_isGameReady);

    /// <summary>
    /// 窗口是否显示在桌面上。隐藏到后台或最小化后为 false
    /// </summary>
    public bool IsOnDesktop => !_isClosed && !_isInBackground && WindowState != WindowState.Minimized;

    /// <summary>
    /// <see cref="IsOnDesktop"/> 可能发生变化，在 UI 线程上触发
    /// </summary>
    public event EventHandler? IsOnDesktopChanged;

    /// <summary>
    /// 是否正在对本窗口截图（WGC）。窗口最小化后 WGC 没有画面，此时改为隐藏到后台；
    /// 视频流截图和输入都不依赖窗口，可以保持最小化。只在 UI 线程访问
    /// </summary>
    public bool IsWindowCaptured
    {
        get => _isWindowCaptured;
        set
        {
            _isWindowCaptured = value;
            KeepRenderedIfCaptured();
        }
    }

    /// <summary>
    /// 以后台渲染宿主方式显示窗口：保留可捕获的顶层窗口与完整 1080P 画面，但不占用可见桌面。
    /// </summary>
    public void ShowAsBackgroundHost()
    {
        _isInBackground = true;
        Show();
    }

    /// <summary>
    /// 把已显示的窗口隐藏到后台，页面、截图和任务照常运行。通过 <see cref="ShowForInteraction"/> 重新显示
    /// </summary>
    public void HideToBackground()
    {
        if (_isClosed || _isInBackground)
        {
            return;
        }

        _isInBackground = true;
        ShowInTaskbar = false;
        if (WindowState == WindowState.Minimized)
        {
            // 不在任务栏中的窗口最小化后会在桌面左下角留下标题条，先还原（不抢焦点）再移走
            User32.ShowWindow(Handle, ShowWindowCommand.SW_SHOWNOACTIVATE);
        }

        ApplyClientSize(center: false);
        MoveOutsideVirtualScreen();
        IsOnDesktopChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 将原始 1080P 网页宿主移到鼠标所在的屏幕（用户刚在那里点了“显示画面”），供用户完成登录或直接操作。
    /// </summary>
    public void ShowForInteraction()
    {
        if (_isClosed)
        {
            return;
        }

        _isInBackground = false;
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ApplyClientSize(center: true);
        Activate();
        Focus();
        _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        IsOnDesktopChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 用户最小化或还原窗口
    /// </summary>
    private void OnStateChanged(object? sender, EventArgs e)
    {
        // 等系统完成最小化并激活下一个窗口后再处理
        Dispatcher.BeginInvoke(KeepRenderedIfCaptured);
        IsOnDesktopChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 正在对窗口截图时不允许停留在最小化状态，改为隐藏到后台
    /// </summary>
    private void KeepRenderedIfCaptured()
    {
        if (_isWindowCaptured && WindowState == WindowState.Minimized)
        {
            _logger.LogInformation("WindowsGraphicsCapture 无法截取最小化的窗口，已把网页版云原神窗口隐藏到后台，可以从首页重新打开");
            HideToBackground();
        }
    }

    /// <summary>
    /// 等待游戏就绪（登录、排队可能需要几分钟，不设超时）。
    /// 就绪返回 true；窗口被关闭或页面出错时返回 false；取消时抛出 <see cref="OperationCanceledException"/>
    /// </summary>
    public async Task<bool> WaitGameReadyAsync(CancellationToken ct)
    {
        while (!_isClosed && _failureReason is null)
        {
            if (IsGameReady)
            {
                return true;
            }

            await Task.Delay(500, ct);
        }

        return false;
    }

    /// <summary>
    /// 窗口句柄已创建。FluentWindow 在这里设置边框时就会触发 Loaded，早于 SourceInitialized 事件，
    /// 而加载页面需要句柄，所以重写本方法，在调用基类之前取得句柄
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        Handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(Handle)?.AddHook(OnWindowMessage);
        base.OnSourceInitialized(e);

        WindowHelper.TryApplySystemBackdrop(this);
        ApplyClientSize(center: !_isInBackground);
        if (_isInBackground)
        {
            MoveOutsideVirtualScreen();
        }
    }

    /// <summary>
    /// 系统默认不允许窗口比桌面大，1080P 显示器放不下标题栏加画面，窗口会被压小。这里放开上限，保证画面完整。
    /// 只修改数值，不标记为已处理，之后由 WPF 按修改后的上限继续处理
    /// </summary>
    private static nint OnWindowMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == (int)User32.WindowMessage.WM_GETMINMAXINFO)
        {
            var info = Marshal.PtrToStructure<User32.MINMAXINFO>(lParam);
            info.maxTrackSize = new SIZE(Math.Max(info.maxTrackSize.cx, PictureWidth * 2),
                Math.Max(info.maxTrackSize.cy, PictureHeight * 2));
            Marshal.StructureToPtr(info, lParam, false);
        }

        return 0;
    }

    /// <summary>
    /// 主程序切换主题后跟着切换。任务运行期间不更新设置，等任务结束后才会收到
    /// </summary>
    private void OnCommonConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommonConfig.CurrentThemeType))
        {
            WindowHelper.ApplyApplicationTheme(_commonConfig.CurrentThemeType);
            WindowHelper.TryApplySystemBackdrop(this);
        }
    }

    /// <summary>
    /// 画面尺寸固定，去掉 FluentWindow 默认的可拖动边框
    /// </summary>
    protected override void SetWindowChrome()
    {
        base.SetWindowChrome();
        if (WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.ResizeBorderThickness = default;
        }
    }

    /// <summary>
    /// TitleBar 总在窗口边缘保留至少 2 像素用于调整大小，这里改为移动窗口。
    /// 标题栏按钮在此之前已经处理，页面是子窗口、自己接收鼠标，其余位置都属于标题栏
    /// </summary>
    private static void OnTitleBarWndProc(object? sender, HwndProcEventArgs e)
    {
        if (e.Message == (int)User32.WindowMessage.WM_NCHITTEST)
        {
            e.ReturnValue = (nint)User32.HitTestValues.HTCAPTION;
            e.Handled = true;
        }
    }

    /// <summary>
    /// 把后台宿主放到整个虚拟桌面的左侧。窗口仍保持显示状态，WebView2 与 WGC 因而继续拥有稳定的渲染表面。
    /// </summary>
    private void MoveOutsideVirtualScreen()
    {
        if (Handle == 0 || !User32.GetWindowRect(Handle, out var windowRect))
        {
            return;
        }

        var virtualScreen = System.Windows.Forms.SystemInformation.VirtualScreen;
        var x = virtualScreen.Left - windowRect.Width - 32;
        var y = virtualScreen.Top;
        _ = User32.SetWindowPos(
            Handle,
            HWND.NULL,
            x,
            y,
            windowRect.Width,
            windowRect.Height,
            User32.SetWindowPosFlags.SWP_NOZORDER | User32.SetWindowPosFlags.SWP_NOACTIVATE);
    }

    /// <summary>
    /// 换到 DPI 不同的显示器时 WPF 会按 DIP 缩放窗口，标题栏高度也会变化，这里重新按物理像素锁定画面
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => ApplyClientSize(center: false));
    }

    /// <summary>
    /// 按物理像素把客户区设为标题栏加 1920x1080 的画面：外框尺寸 = 当前边框 + 目标客户区，
    /// 直接用 SetWindowPos 设置，避免 DIP 换算的舍入误差
    /// </summary>
    private void ApplyClientSize(bool center)
    {
        if (Handle == 0 || WindowState != WindowState.Normal
                        || !User32.GetWindowRect(Handle, out var windowRect)
                        || !User32.GetClientRect(Handle, out var clientRect))
        {
            return;
        }

        var titleBarHeight = (int)Math.Round(WindowTitleBar.Height * DpiHelper.GetScale(Handle).Y);
        var clientHeight = titleBarHeight + PictureHeight;
        var width = windowRect.Width - clientRect.Width + PictureWidth;
        var height = windowRect.Height - clientRect.Height + clientHeight;
        var flags = User32.SetWindowPosFlags.SWP_NOZORDER | User32.SetWindowPosFlags.SWP_NOACTIVATE;
        int x = 0, y = 0;
        if (center)
        {
            // 进程为 Per-Monitor DPI 感知，WinForms Screen 返回物理像素
            var workArea = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            if (width > workArea.Width || height > workArea.Height)
            {
                _logger.LogWarning("当前显示器工作区 {W}x{H} 小于网页版云原神窗口 {WW}x{WH}，窗口会超出屏幕", workArea.Width,
                    workArea.Height, width, height);
            }

            x = workArea.Left + Math.Max(0, (workArea.Width - width) / 2);
            y = workArea.Top + Math.Max(0, (workArea.Height - height) / 2);
        }
        else
        {
            if (clientRect.Width == PictureWidth && clientRect.Height == clientHeight)
            {
                return;
            }

            flags |= User32.SetWindowPosFlags.SWP_NOMOVE;
        }

        _ = User32.SetWindowPos(Handle, HWND.NULL, x, y, width, height, flags);
    }

    /// <summary>
    /// WebView 固定为画面尺寸（物理像素），对齐客户区底部，上方留给标题栏。最小化时客户区为空，保持原位置
    /// </summary>
    private void UpdateControllerBounds()
    {
        if (_controller == null || !User32.GetClientRect(Handle, out var clientRect)
                                || clientRect.Width <= 0 || clientRect.Height <= 0)
        {
            return;
        }

        _controller.Bounds = new System.Drawing.Rectangle(0, clientRect.Height - PictureHeight, PictureWidth, PictureHeight);
    }

    /// <summary>
    /// 页面必须按 1:1 铺满 1920x1080 的画面区域，并且在任何系统缩放下布局都一致：
    /// <list type="bullet">
    /// <item>不跟随系统缩放：WebView2 默认按显示器 DPI 设置 RasterizationScale（150% 时页面视口只有 1280x720 CSS 像素，
    /// 页面自己的悬浮菜单、登录框等都会跟着放大）。这里关闭检测并固定为 1，页面视口始终是 1920x1080 CSS 像素、devicePixelRatio 为 1；</item>
    /// <item>Bounds 按物理像素给出，与画面区域一致；</item>
    /// <item>禁止 Ctrl + 滚轮 / Ctrl + +/- 缩放并固定为 100%，关闭左下角的链接状态栏（会被截进画面）；</item>
    /// <item>开发者工具只在 Debug 下可用；输入桥依赖 WebMessage，显式开启。</item>
    /// </list>
    /// </summary>
    private void ConfigureController(CoreWebView2Controller controller)
    {
        controller.ShouldDetectMonitorScaleChanges = false;
        controller.RasterizationScale = 1d;
        controller.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
        controller.DefaultBackgroundColor = System.Drawing.Color.Black;
        controller.ZoomFactor = 1d;
        controller.IsVisible = true;

        var settings = controller.CoreWebView2.Settings;
        settings.AreDevToolsEnabled = RuntimeHelper.IsDebug;
        settings.IsWebMessageEnabled = true;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;

        _controller = controller;
        UpdateControllerBounds();
        if (IsActive)
        {
            controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var environment = await _environmentProvider.CreateCloudGameAsync(_accountId);
            if (_isClosed) return;

            var controller = await environment.CreateCoreWebView2ControllerAsync(Handle);
            if (_isClosed)
            {
                controller.Close();
                return;
            }

            ConfigureController(controller);
            controller.CoreWebView2.ProcessFailed += OnProcessFailed;

            VideoBridge = await WebPageVideoBridge.InstallAsync(controller.CoreWebView2, _logger);
            if (_isClosed) return;

            Bridge = await WebView2InputBridge.InstallAsync(controller.CoreWebView2);
            if (_isClosed) return;

            controller.CoreWebView2.Navigate(CloudGameUrl);
            _statusTimer.Start();
            _logger.LogInformation("网页版云原神已打开 {Url}", CloudGameUrl);
        }
        catch (Exception ex) when (_isClosed)
        {
            // 初始化过程中窗口被关闭，WebView2 会以 E_ABORT 结束
            _logger.LogDebug(ex, "网页版云原神宿主窗口已关闭，WebView2 初始化已取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "网页版云原神宿主窗口初始化失败");
            _failureReason = $"网页版云原神页面初始化失败：{ex.Message} 请确认已安装 Microsoft Edge WebView2 Runtime。";
        }
    }

    /// <summary>
    /// 网页进程异常退出：立即标记为未就绪（截图器随之停止），不再只靠就绪轮询发现。
    /// 主程序显示为“连接断开了”，用户点“重新连接”后换一个新窗口
    /// </summary>
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _environmentProvider.ReportProcessFailed("网页版云原神", e);
        if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.BrowserProcessExited))
        {
            return;
        }

        _isGameReady = false;
        _failureReason = "网页版云原神的网页进程异常退出。";
        _statusTimer.Stop();
    }

    private async void OnStatusTimerTick(object? sender, EventArgs e)
    {
        if (_polling || Bridge is not { } bridge || _isClosed)
        {
            return;
        }

        _polling = true;
        try
        {
            var status = await bridge.GetStatusAsync();
            UpdateReadyState(status);
            await TryEnterGameAsync(bridge, status);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>
    /// 停在登录后的首页时自动进入游戏，先关掉每日登录奖励等到账弹窗。
    /// 每个窗口只进入一次：没能进入时页面会说明原因（例如时长不足），由用户处理；用户在页面里退出游戏后也不再进入
    /// </summary>
    private async Task TryEnterGameAsync(WebView2InputBridge bridge, WebSdkStatus status)
    {
        if (_hasClickedEnterGame || _hasBeenReady || _isClosed)
        {
            return;
        }

        _homeCount = status.CanEnterGame ? _homeCount + 1 : 0;
        if (_homeCount < EnterGameThreshold)
        {
            return;
        }

        // 可能有多个奖励，关掉一个后页面才显示下一个，所以每次查询只处理一个
        if (await bridge.ConfirmRewardAsync())
        {
            _logger.LogInformation("已关闭网页版云原神的奖励弹窗");
            return;
        }

        if (await bridge.EnterGameAsync())
        {
            _hasClickedEnterGame = true;
            _logger.LogInformation("已点击网页版云原神的“进入游戏”");
        }
    }

    private void UpdateReadyState(WebSdkStatus status)
    {
        _loginCount = status is { NeedsLogin: true, IsReady: false } ? _loginCount + 1 : 0;
        var needsLogin = _loginCount >= LoginThreshold;
        if (needsLogin != _needsLogin)
        {
            _needsLogin = needsLogin;
            _logger.LogInformation(needsLogin ? "网页版云原神需要登录，登录后自动继续" : "网页版云原神已离开登录页");
            NeedsLoginChanged?.Invoke(this, EventArgs.Empty);
        }

        if (status.IsReady)
        {
            _notReadyCount = 0;
            _lastNotReadyReason = null;
            if (!_isGameReady)
            {
                _isGameReady = true;
                _hasBeenReady = true;
                _logger.LogInformation("已进入网页版云原神");
            }

            return;
        }

        if (_isGameReady)
        {
            if (++_notReadyCount < DisconnectThreshold)
            {
                return;
            }

            // 只标记断开，不自动刷新页面、不自动重新绑定（见类注释）
            _isGameReady = false;
            _logger.LogWarning("网页版云原神连接已断开（RTC：{State}），截图器将停止",
                status.RtcDataChannelState ?? status.Error ?? "unknown");
        }

        // 未就绪原因只在变化时记录，避免每秒刷日志（例如页面更新导致 ClientCore 模块找不到）
        var reason = status.Error ?? $"rtc={status.RtcDataChannelState ?? "null"}, gameDataStarted={status.GameDataStarted?.ToString() ?? "null"}";
        if (reason != _lastNotReadyReason)
        {
            _lastNotReadyReason = reason;
            _logger.LogDebug("网页版云原神尚未就绪：{Reason}", reason);
        }
    }

    /// <summary>
    /// 真正关闭：停止截图器，从页面内退出网页版云原神，再关闭窗口。重复调用时等待同一次关闭。在 UI 线程上调用
    /// </summary>
    public Task CloseGameAsync() => _closeTask ??= CloseGameCoreAsync();

    /// <summary>
    /// 依次执行关闭的各个步骤，前面的步骤失败时仍然关闭窗口
    /// </summary>
    private async Task CloseGameCoreAsync()
    {
        // 已经断开或出错的页面不能通知云端，直接关闭
        var canExitGame = !IsBroken;

        // 1. 停止截图器
        _isClosed = true; // 让等待游戏就绪的启动流程退出，StopAsync 才能取得启动锁
        _statusTimer.Stop();
        _isGameReady = false;
        try
        {
            if (StopCaptureBeforeCloseAsync is { } stopCapture)
            {
                await stopCapture();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "关闭网页版云原神窗口前停止截图器失败");
        }

        // 2. 从页面内退出游戏
        if (canExitGame && Bridge is { } bridge)
        {
            await ExitGameAsync(bridge);
        }

        // 3. 关闭窗口，页面随之销毁
        _isCloseAllowed = true;
        Close();
    }

    /// <summary>
    /// 从页面内退出游戏，云端随即结束这一局。直接销毁页面时，云端要等它自己发现断线才会结束
    /// </summary>
    private async Task ExitGameAsync(WebView2InputBridge bridge)
    {
        try
        {
            if (await bridge.ExitGameAsync().WaitAsync(ExitGameTimeout))
            {
                _logger.LogInformation("已退出网页版云原神");
            }
        }
        catch (Exception ex)
        {
            // 页面改版、无响应或正在导航，都不能妨碍关闭
            _logger.LogWarning("没能从页面内退出网页版云原神，直接关闭窗口：{Error}", ex.Message);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_isCloseAllowed)
        {
            // 用户关闭窗口只是收起。进程退出时 WPF 忽略这里的取消，延后执行的收起也不会再运行
            e.Cancel = true;
            Dispatcher.BeginInvoke(HideToBackground);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _commonConfig.PropertyChanged -= OnCommonConfigChanged;
        _statusTimer.Tick -= OnStatusTimerTick;
        VideoBridge?.Dispose();
        Bridge?.Dispose();
        _controller?.Close();
        _controller = null;
    }
}
