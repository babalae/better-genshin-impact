using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 启动页上当前账号的游戏画面。三个地方的取得方式不同：
/// <list type="bullet">
/// <item>本机：每秒截取一张。游戏窗口通常就在屏幕上，很少有人看这里，不值得占用性能；</item>
/// <item>桌面分身：把 RDP 控件嵌入页面，由它自己显示，见 <see cref="Desktop"/>；</item>
/// <item>网页版云原神：直接读取视频流所在的共享内存，每秒约 30 帧；没有视频流时与本机相同。</item>
/// </list>
/// 方法都在 UI 线程上调用
/// </summary>
/// <param name="games">各账号的游戏</param>
/// <param name="childSession">桌面分身</param>
/// <param name="logger">日志</param>
public sealed partial class GamePreviewViewModel(AccountGameActions games, ChildSessionService childSession, ILogger logger) : ObservableObject
{
    /// <summary>
    /// 截图的最小宽度，还不知道显示多大时使用。
    /// </summary>
    private const int MinScreenshotWidth = 800;

    /// <summary>
    /// 视频流两帧之间的最短间隔。略小于 1/30 秒，跟随 60 Hz 屏幕时每两次刷新取一帧。
    /// </summary>
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(30);

    /// <summary>
    /// 这么久没有新画面，说明页面重新加载或截图器重新启动过，需要重新打开视频流。
    /// </summary>
    private static readonly TimeSpan VideoTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 视频流的画面，重复使用。
    /// </summary>
    private readonly Mat _frame = new();

    /// <summary>
    /// 页面是否显示着。
    /// </summary>
    private bool _isActive;

    /// <summary>
    /// 画面所属的账号，切换账号后清除上一个账号的画面。
    /// </summary>
    private string? _accountId;

    /// <summary>
    /// 正在截图或打开视频流，没有完成时不再开始。
    /// </summary>
    private bool _isUpdating;

    /// <summary>
    /// 打开着的视频流；没有时为 null。
    /// </summary>
    private WebPageVideoView? _video;

    /// <summary>
    /// 正在读取视频流的一帧，没有完成时不读下一帧。
    /// </summary>
    private bool _isReading;

    /// <summary>
    /// 上次开始读取视频流和上次得到新画面的时刻。
    /// </summary>
    private long _readAt, _frameAt;

    /// <summary>
    /// 画面在页面上的宽度，单位为屏幕像素，由界面写入，据此选择清晰度；还没有显示时为 0。
    /// </summary>
    public int DisplayWidth { get; set; }

    /// <summary>
    /// 是否可以显示画面。
    /// </summary>
    [ObservableProperty] private bool _isAvailable;

    /// <summary>
    /// 最近的画面；还没有取得，或由 <see cref="Desktop"/> 显示时为 null。
    /// </summary>
    [ObservableProperty] private ImageSource? _image;

    /// <summary>
    /// 要嵌入页面的桌面分身；不在桌面分身里玩时为 null。
    /// </summary>
    [ObservableProperty] private ChildSessionService? _desktop;

    /// <summary>
    /// 画面没有更新的原因，盖在画面上；正常时为空。
    /// </summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>
    /// 页面显示后开始更新。
    /// </summary>
    public void Start()
    {
        if (!_isActive)
        {
            _isActive = true;
            // 打开或收起分身窗口后立即更新说明
            childSession.StateChanged += OnChildSessionStateChanged;
        }

        _ = UpdateAsync();
    }

    /// <summary>
    /// 离开页面后停止更新。
    /// </summary>
    public void Stop()
    {
        _isActive = false;
        childSession.StateChanged -= OnChildSessionStateChanged;
        CloseVideo();
    }

    /// <summary>
    /// 桌面分身的连接或窗口发生变化。
    /// </summary>
    private void OnChildSessionStateChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>
    /// 按游戏现在的状态决定显示什么，不取画面。
    /// </summary>
    public void Refresh()
    {
        var accountId = games.CurrentAccountId;
        var game = games.Find(accountId);
        IsAvailable = game is { IsClosing: false }
                      && (game.State is GameState.Ready or GameState.Busy
                          // 桌面分身登录后就有画面，不必等到进入游戏
                          || game is { State: GameState.Opening, Place: GamePlace.Desktop } && childSession.IsLoggedIn);
        Desktop = IsAvailable && game!.Place == GamePlace.Desktop ? childSession : null;
        Notice = IsAvailable ? GetNotice(game!) : "";
        if (!IsAvailable || Desktop is not null || _accountId != accountId)
        {
            CloseVideo();
            Image = null;
        }

        _accountId = accountId;
    }

    /// <summary>
    /// 取得新的画面，每秒调用一次。看不到画面时不取。
    /// </summary>
    public async Task UpdateAsync()
    {
        Refresh();
        var isShown = _isActive && Application.Current?.MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };
        if (!isShown || !IsAvailable || Desktop is not null)
        {
            CloseVideo();
            return;
        }

        if (_isUpdating)
        {
            return;
        }

        _isUpdating = true;
        try
        {
            var accountId = _accountId!;
            var game = games.Find(accountId);
            if (game?.Place == GamePlace.Cloud)
            {
                if (await OpenVideoAsync(accountId))
                {
                    return;
                }
            }
            else if (games.IsLocalGameMinimized || Image is not null && games.GetFocusedGameAccountId() == accountId)
            {
                // 焦点在原神上时，用户正看着游戏本身，有一张画面就够了
                return;
            }

            // 截图和解码都不占用 UI 线程
            var width = Math.Max(DisplayWidth, MinScreenshotWidth);
            var image = await Task.Run(async () => await games.CaptureAsync(accountId, width) is { } bytes ? Decode(bytes) : null);
            if (image is not null && CanShow(accountId))
            {
                Image = image;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogTrace(exception, "显示预览画面失败");
        }
        finally
        {
            _isUpdating = false;
        }
    }

    /// <summary>
    /// 确保视频流打开着；已经停止更新的重新打开。
    /// </summary>
    /// <returns>没有视频流、需要改用截图时为 false</returns>
    private async Task<bool> OpenVideoAsync(string accountId)
    {
        if (_video is not null && Stopwatch.GetElapsedTime(_frameAt) < VideoTimeout)
        {
            return true;
        }

        var video = await games.OpenVideoAsync(accountId);
        CloseVideo();
        if (video is null)
        {
            return false;
        }

        if (!CanShow(accountId))
        {
            video.Dispose();
            return true;
        }

        _video = video;
        _frameAt = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        return true;
    }

    /// <summary>
    /// 停止读取视频流，保留最后一帧。
    /// </summary>
    private void CloseVideo()
    {
        if (_video is not { } video)
        {
            return;
        }

        CompositionTarget.Rendering -= OnRendering;
        _video = null;
        video.Dispose();
    }

    /// <summary>
    /// 跟随屏幕刷新读取视频流，帧间隔比定时器均匀。
    /// </summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_isReading && Stopwatch.GetElapsedTime(_readAt) >= FrameInterval)
        {
            _ = ReadFrameAsync(_video!);
        }
    }

    /// <summary>
    /// 读取一帧并显示。
    /// </summary>
    private async Task ReadFrameAsync(WebPageVideoView video)
    {
        _isReading = true;
        _readAt = Stopwatch.GetTimestamp();
        try
        {
            // 转换颜色和缩小不占用 UI 线程
            var width = DisplayWidth;
            if (!await Task.Run(() => video.Read(_frame, width)) || video != _video)
            {
                return;
            }

            _frameAt = Stopwatch.GetTimestamp();
            if (Image is WriteableBitmap bitmap && bitmap.PixelWidth == _frame.Width && bitmap.PixelHeight == _frame.Height)
            {
                _frame.UpdateWriteableBitmap(bitmap);
            }
            else
            {
                Image = _frame.ToWriteableBitmap();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogTrace(exception, "读取网页版云原神的视频流画面失败");
        }
        finally
        {
            _isReading = false;
        }
    }

    /// <summary>
    /// 等待期间页面、账号和游戏状态都没有变化，可以显示取得的画面。
    /// </summary>
    private bool CanShow(string accountId)
        => _isActive && IsAvailable && Desktop is null && _accountId == accountId;

    /// <summary>
    /// 说明画面为什么没有更新。
    /// </summary>
    private string GetNotice(AccountGame game)
    {
        if (game.IsReconnecting)
        {
            return T("正在重新连接");
        }

        return game.Place switch
        {
            GamePlace.Local when games.IsLocalGameMinimized => T("游戏已最小化"),
            GamePlace.Desktop when childSession.IsDesktopVisible => T("正在单独的窗口中显示"),
            GamePlace.Desktop when !childSession.IsLoggedIn => T("正在连接桌面分身"),
            _ => ""
        };
    }

    /// <summary>
    /// 解码图片，结果可以跨线程使用。
    /// </summary>
    private static BitmapImage Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>翻译界面文字。</summary>
    private static string T(string text) => I18nService.Instance.Translate(text);
}
