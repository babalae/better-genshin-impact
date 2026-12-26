using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GuideRoute.Routes;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;
using Vector = System.Windows.Vector;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 计算屏幕指引所需的跟跑数据
/// </summary>
/// <param name="VideoId">视频标识</param>
/// <param name="Time">播放位置（视频秒数）</param>
/// <param name="Player">玩家的小地图视口，中心为玩家位置，识别不到时为空</param>
/// <param name="Video">视频人物的位置，识别不到时为 null</param>
/// <param name="Avatar">UP 主头像</param>
public sealed record VideoPointerInput(string VideoId, double Time, MaskMapViewport Player, RoutePosition? Video, ImageSource? Avatar);

/// <summary>
/// 屏幕指引的入口：在屏幕四周指出视频人物的方向和距离（见 Docs/design/guide-pointer.md）。
/// 由 <see cref="GuideRouteService"/> 启停并提供跟跑数据，镜头朝向从游戏画面识别。除注明外都在界面线程使用
/// </summary>
/// <param name="dispatcher">提供每帧游戏画面</param>
/// <param name="store">视频小地图</param>
/// <param name="state">遮罩状态</param>
/// <param name="logger">日志</param>
public sealed class VideoPointerService(
    TaskTriggerDispatcher dispatcher,
    VideoMiniMapStore store,
    VideoPointerState state,
    ILogger<VideoPointerService> logger) : IDisposable
{
    /// <summary>两次直接匹配的间隔（毫秒）</summary>
    private const long PairInterval = 500;

    /// <summary>直接匹配的结果多少毫秒内有效</summary>
    private const long PairLifetime = 1000;

    /// <summary>匹配时与现在的播放位置相差超过多少秒，算作拖动了进度条，结果作废</summary>
    private const double PairSeekSeconds = 5;

    /// <summary>玩家定位失败后，多少毫秒内仍可使用当时的小地图比例</summary>
    private const long ScaleLifetime = 10_000;

    /// <summary>在主界面连续多少毫秒识别不出镜头朝向时提示</summary>
    private const long LostNoticeDelay = 10_000;

    /// <summary>小地图比例未知时，按野外估计每像素对应多少游戏单位，只用于判断是否离得很近</summary>
    private const double DefaultUnitsPerPixel = 5 / 3d;

    /// <summary>
    /// 需要直接匹配的视频位置
    /// </summary>
    /// <param name="VideoId">视频标识</param>
    /// <param name="Time">播放位置（视频秒数）</param>
    private sealed record PairRequest(string VideoId, double Time);

    /// <summary>
    /// 直接匹配的结果
    /// </summary>
    /// <param name="Request">匹配的是视频的哪个位置</param>
    /// <param name="Offset">视频人物相对玩家的位移（小地图像素）</param>
    /// <param name="At">识别时刻（毫秒）</param>
    private sealed record PairResult(PairRequest Request, Vector Offset, long At);

    /// <summary>目标是否显示</summary>
    private readonly PointerTargetTracker _tracker = new();

    /// <summary>镜头朝向识别，只在调度器线程使用</summary>
    private readonly CameraAngleReader _reader = new();

    /// <summary>镜头朝向取舍，只在调度器线程使用</summary>
    private readonly CameraAngleFilter _filter = new();

    /// <summary>两张小地图直接匹配，同一时间只有一个匹配任务使用</summary>
    private readonly MiniMapPairLocator _pairLocator = new(store);

    /// <summary>是否启用，界面线程写入，调度器线程读取</summary>
    private volatile bool _isActive;

    /// <summary>需要直接匹配时的视频位置，不需要时为 null。界面线程写入，调度器线程读取</summary>
    private volatile PairRequest? _pairRequest;

    /// <summary>还没有使用的直接匹配结果，匹配任务写入，界面线程取走</summary>
    private PairResult? _pairResult;

    /// <summary>正在执行的匹配任务，只在调度器线程使用</summary>
    private Task _pairTask = Task.CompletedTask;

    /// <summary>上次开始匹配的时刻（毫秒），只在调度器线程使用</summary>
    private long _pairStartedAt;

    /// <summary>玩家小地图每像素对应多少游戏单位</summary>
    private double _unitsPerPixel;

    /// <summary>上一次得到小地图比例的时刻（毫秒），没有时为 null</summary>
    private long? _scaleAt;

    /// <summary>从什么时刻开始识别不出镜头朝向（毫秒），能识别时为 null。启用时重置，之后只在调度器线程使用</summary>
    private long? _lostSince;

    /// <summary>是否已经提示过识别不出，每次启用只提示一次</summary>
    private bool _hasNoticed;

    /// <summary>是否已经记录过异常。每秒会识别很多帧，只有第一次写警告</summary>
    private bool _hasWarned;

    /// <summary>
    /// 需要在小窗上短暂提示的文字，在调度器线程触发
    /// </summary>
    public event Action<string>? NoticeRaised;

    /// <summary>
    /// 是否启用。关闭时立即隐藏，且不再处理游戏画面
    /// </summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }

            _isActive = value;
            if (value)
            {
                // 停用前的朝向和计时已经过时，重新识别
                state.SetCamera(null);
                _lostSince = null;
                _hasNoticed = false;
                dispatcher.FrameCaptured += OnFrameCaptured;
            }
            else
            {
                dispatcher.FrameCaptured -= OnFrameCaptured;
                Hide();
            }
        }
    }

    /// <summary>
    /// 隐藏并清空目标：没有视频、换视频、拖动进度条时调用
    /// </summary>
    public void Hide()
    {
        _pairRequest = null;
        _tracker.Reset();
        state.SetTarget(null, null);
    }

    /// <summary>
    /// 更新目标。玩家和视频的位置都有时直接相减，缺任意一个时改用两张小地图直接匹配
    /// </summary>
    public void Update(VideoPointerInput input)
    {
        if (!_isActive)
        {
            return;
        }

        var now = Environment.TickCount64;
        RoutePosition? player = null;
        if (input.Player.HasArea)
        {
            var rect = input.Player.Rect;
            player = new RoutePosition(input.Player.MapType, new System.Windows.Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            _unitsPerPixel = rect.Width / RouteMath.PixelsPerUnit(input.Player.MapType) / MapAssets.MimiMapRect1080P.Width;
            _scaleAt = now;
        }

        if (player is { } from && input.Video is { } to)
        {
            _pairRequest = null;
            if (from.MapType != to.MapType)
            {
                // 不在同一张地图时方向没有意义，小窗会提示视频所在的地图
                Hide();
                return;
            }

            var target = PointerTarget.Create((to.Point - from.Point) / RouteMath.PixelsPerUnit(from.MapType));
            state.SetTarget(_tracker.Update(target, now), input.Avatar);
            return;
        }

        var request = new PairRequest(input.VideoId, input.Time);
        _pairRequest = request;
        state.SetTarget(_tracker.Update(TakePairTarget(request, now), now), input.Avatar);
    }

    /// <summary>
    /// 取走最新的直接匹配结果，换算为方向和距离
    /// </summary>
    private PointerTarget? TakePairTarget(PairRequest request, long now)
    {
        // 匹配期间可能换了视频或拖动了进度条
        if (Interlocked.Exchange(ref _pairResult, null) is not { } result || now - result.At > PairLifetime
                                                                          || result.Request.VideoId != request.VideoId
                                                                          || Math.Abs(result.Request.Time - request.Time) > PairSeekSeconds)
        {
            return null;
        }

        return _scaleAt is { } at && now - at <= ScaleLifetime
            ? PointerTarget.Create(result.Offset * _unitsPerPixel)
            : PointerTarget.Create(result.Offset * DefaultUnitsPerPixel, false);
    }

    #region 游戏画面，在调度器线程上执行

    /// <summary>
    /// 收到一帧游戏画面，每个触发周期一次。画面只在回调期间有效
    /// </summary>
    private void OnFrameCaptured(Mat frame)
    {
        if (!_isActive)
        {
            return;
        }

        try
        {
            var now = Environment.TickCount64;
            using var view = _reader.Read(frame);
            if (view == null)
            {
                // 不在主界面：立即隐藏，回来后重新识别
                _filter.Reset();
                _lostSince = null;
                state.SetCamera(null);
                return;
            }

            var camera = _filter.Update(view.Angle, view.Confidence, now);
            state.SetCamera(camera);
            NoticeWhenLost(camera != null, now);
            if (camera != null)
            {
                StartPairMatch(view.MiniMap, now);
            }
        }
        catch (Exception e)
        {
            LogFailure(e, "识别镜头朝向失败");
        }
    }

    /// <summary>
    /// 长时间识别不出镜头朝向时提示一次，让用户知道标识为什么没有出现
    /// </summary>
    private void NoticeWhenLost(bool isRecognized, long now)
    {
        if (isRecognized)
        {
            _lostSince = null;
            return;
        }

        _lostSince ??= now;
        if (!_hasNoticed && now - _lostSince >= LostNoticeDelay)
        {
            _hasNoticed = true;
            NoticeRaised?.Invoke("屏幕指引：识别不到镜头朝向");
        }
    }

    /// <summary>
    /// 需要时在后台匹配玩家与视频的小地图，上一次还没完成时跳过
    /// </summary>
    private void StartPairMatch(Mat miniMap, long now)
    {
        if (_pairRequest is not { } request || !_pairTask.IsCompleted || now - _pairStartedAt < PairInterval)
        {
            return;
        }

        _pairStartedAt = now;
        var player = miniMap.CvtColor(ColorConversionCodes.BGR2GRAY);
        _pairTask = Task.Run(() =>
        {
            using (player)
            {
                try
                {
                    if (_pairLocator.Locate(player, request.VideoId, request.Time, now) is { } offset)
                    {
                        Volatile.Write(ref _pairResult, new PairResult(request, offset, now));
                    }
                }
                catch (Exception e)
                {
                    LogFailure(e, "匹配小地图失败");
                }
            }
        });
    }

    /// <summary>
    /// 记录异常，只有第一次写警告
    /// </summary>
    private void LogFailure(Exception e, string message)
    {
        logger.Log(_hasWarned ? LogLevel.Debug : LogLevel.Warning, e, "屏幕指引：{Message}", message);
        _hasWarned = true;
    }

    #endregion

    /// <summary>
    /// 停止处理画面。识别器可能仍在其他线程使用，随进程结束释放
    /// </summary>
    public void Dispose() => IsActive = false;
}
