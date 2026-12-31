using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GuideRoute.Capture;
using BetterGenshinImpact.GuideRoute.Files;
using BetterGenshinImpact.GuideRoute.Locating;
using BetterGenshinImpact.GuideRoute.Mask;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.GuideRoute.Routes;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Service.Guide;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GuideRoute;

/// <summary>
/// 视频跟跑的总入口：把小窗画面送去识别，结合玩家位置计算进度，写入遮罩，并按设置自动等待
/// （见 Docs/design/guide-route.md）。由悬浮小窗服务在打开、关闭小窗时挂接，除注明外都在界面线程使用
/// </summary>
public sealed class GuideRouteService
{
    /// <summary>播放位置与推算值相差多少秒以上，算作拖动了进度条</summary>
    private const double SeekSeconds = 3;

    /// <summary>连续多少个样本都没有结果时提示原因</summary>
    private const int FailureSamples = 6;

    /// <summary>判断识别状态时，从播放位置之前多少秒开始看</summary>
    private const double StatusLookBehindSeconds = 2;

    private readonly AllConfig _allConfig;
    private readonly IMaskWindowMapState _mapState;
    private readonly IMaskWindowSnapshotSource<MaskWindowMapSnapshot> _mapSource;
    private readonly MapRouteState _maskState;
    private readonly GameRuntimeService _runtimeService;
    private readonly TaskTriggerDispatcher _dispatcher;
    private readonly IVideoMiniMapDetector _detector;
    private readonly VideoRouteRecognizer _recognizer;
    private readonly VideoPointerService _pointer;
    private readonly VideoRouteFileStore _fileStore;
    private readonly VideoRouteGenerator _generator;
    private readonly ILogger<GuideRouteService> _logger;

    /// <summary>合并玩家位置、路线和播放位置的变化，限制刷新频率</summary>
    private readonly UiCoalescer _refresh;

    /// <summary>没有其他变化时也定时刷新，让视频人物的位置随播放移动</summary>
    private readonly DispatcherTimer _timer;

    /// <summary>跟随进度</summary>
    private readonly RouteFollower _follower = new();

    /// <summary>自动等待</summary>
    private readonly RouteAutoWait _autoWait = new();

    /// <summary>当前小窗的画面来源，小窗关闭时为 null</summary>
    private IGuideFrameSource? _source;

    /// <summary>当前小窗的播放器，自动等待时使用</summary>
    private IGuidePlayer? _player;

    /// <summary>最近一次播放位置</summary>
    private GuidePlayhead? _playhead;

    /// <summary>最近收到的 UP 主头像</summary>
    private GuideAvatar? _avatar;

    /// <summary>当前视频的路线文件。可以使用时不再识别画面，直接显示全程路线</summary>
    private VideoRouteFileResult _file = new(VideoRouteFileStatus.None);

    /// <summary>是否已经提示过路线文件不能使用，每个视频只提示一次</summary>
    private bool _hasNoticedFile;

    /// <summary>无法识别的视频标识，换视频后重新尝试</summary>
    private string? _failedVideoId;

    /// <summary>上一次的状态种类，变化时才提示</summary>
    private Status _status;

    /// <summary>
    /// 状态种类
    /// </summary>
    private enum Status
    {
        /// <summary>未开启</summary>
        Off,

        /// <summary>截图器未启动</summary>
        NoRuntime,

        /// <summary>缺少检测模型</summary>
        NoModel,

        /// <summary>正在执行任务</summary>
        InTask,

        /// <summary>没有打开 B 站视频</summary>
        NoVideo,

        /// <summary>视频无法提前识别</summary>
        Unsupported,

        /// <summary>等待识别结果</summary>
        Recognizing,

        /// <summary>画面中没有小地图</summary>
        NoMiniMap,

        /// <summary>有小地图但定位失败</summary>
        NotLocated,

        /// <summary>玩家与视频不在同一张地图</summary>
        OtherMap,

        /// <summary>等玩家跟上</summary>
        Waiting,

        /// <summary>正常</summary>
        Ready,

        /// <summary>已载入路线文件</summary>
        Loaded,
    }

    public GuideRouteService(
        IConfigService configService,
        IMaskWindowMapState mapState,
        IMaskWindowSnapshotSource<MaskWindowMapSnapshot> mapSource,
        MapRouteState maskState,
        GameRuntimeService runtimeService,
        TaskTriggerDispatcher dispatcher,
        IVideoMiniMapDetector detector,
        VideoRouteRecognizer recognizer,
        VideoPointerService pointer,
        VideoRouteFileStore fileStore,
        VideoRouteGenerator generator,
        ILogger<GuideRouteService> logger)
    {
        _allConfig = configService.Get();
        _mapState = mapState;
        _mapSource = mapSource;
        _maskState = maskState;
        _runtimeService = runtimeService;
        _dispatcher = dispatcher;
        _detector = detector;
        _recognizer = recognizer;
        _pointer = pointer;
        _pointer.NoticeRaised += text => RunOnUi(() => NoticeRaised?.Invoke(text));
        _fileStore = fileStore;
        _generator = generator;
        _generator.Changed += UpdateGenerateState;
        _generator.NoticeRaised += text => NoticeRaised?.Invoke(text);
        _generator.Saved += LoadFile;
        _logger = logger;
        _refresh = new UiCoalescer(Refresh, TimeSpan.FromMilliseconds(100));
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => _refresh.Request(),
            Application.Current.Dispatcher);
        _timer.Stop();
    }

    /// <summary>
    /// 界面状态
    /// </summary>
    public GuideRouteState State { get; } = new();

    /// <summary>
    /// 需要在小窗上短暂提示的文字
    /// </summary>
    public event Action<string>? NoticeRaised;

    /// <summary>
    /// 小窗配置
    /// </summary>
    private GuideWindowConfig Config => _allConfig.GuideWindowConfig;

    #region 挂接与开关

    /// <summary>
    /// 小窗打开时调用
    /// </summary>
    /// <param name="source">画面来源</param>
    /// <param name="player">播放器</param>
    public void Attach(IGuideFrameSource source, IGuidePlayer player)
    {
        _source = source;
        _player = player;
        source.FrameArrived += _recognizer.Enqueue;
        source.PlayheadChanged += OnPlayheadChanged;
        source.AvatarReceived += OnAvatarReceived;
        source.Failed += OnSourceFailed;
        source.VideoChanged += OnVideoChanged;
        Config.PropertyChanged += OnConfigChanged;
        _runtimeService.Started += OnEnvironmentChanged;
        _runtimeService.Stopped += OnEnvironmentChanged;
        _dispatcher.TaskModeChanged += OnTaskModeChanged;
        _recognizer.RouteChanged += _refresh.Request;
        _mapSource.Changed += OnMapChanged;
        LoadFile();
    }

    /// <summary>
    /// 小窗关闭时调用，清空路线
    /// </summary>
    public void Detach()
    {
        if (_source is not { } source)
        {
            return;
        }

        _generator.Cancel();
        source.IsCapturing = false;
        source.IsTracking = false;
        source.FrameArrived -= _recognizer.Enqueue;
        source.PlayheadChanged -= OnPlayheadChanged;
        source.AvatarReceived -= OnAvatarReceived;
        source.Failed -= OnSourceFailed;
        source.VideoChanged -= OnVideoChanged;
        Config.PropertyChanged -= OnConfigChanged;
        _runtimeService.Started -= OnEnvironmentChanged;
        _runtimeService.Stopped -= OnEnvironmentChanged;
        _dispatcher.TaskModeChanged -= OnTaskModeChanged;
        _recognizer.RouteChanged -= _refresh.Request;
        _mapSource.Changed -= OnMapChanged;
        _source = null;
        _player = null;
        _playhead = null;
        _avatar = null;
        _failedVideoId = null;
        LoadFile();
    }

    /// <summary>
    /// 按开关、运行状态和路线文件决定是否需要播放位置和画面
    /// </summary>
    private void UpdateCapture()
    {
        var blocked = GetBlockedStatus();
        var isActive = blocked == null;
        if (_source is { } source)
        {
            // 已有全程路线时不用再识别画面
            source.IsCapturing = isActive && _file.Route == null;
            if (source.IsTracking != isActive)
            {
                source.IsTracking = isActive;
                if (isActive)
                {
                    LogStarted();
                }
            }
        }

        // 地图遮罩未开启时，也要识别玩家自己的位置
        _mapState.IsPositionRequested = isActive;
        _timer.IsEnabled = isActive;
        _pointer.IsActive = isActive && Config.RoutePointerEnabled;
        _generator.SetPaused(_dispatcher.IsInTask);
        if (blocked is { } status)
        {
            // 停下来时放开自己暂停的视频，路线保留，恢复后继续使用
            StopWaiting();
            _follower.Reset();
            _maskState.Publish(MapRouteScene.Empty);
            SetStatus(status);
        }
        else
        {
            NoticeFile();
            _refresh.Request();
        }
    }

    /// <summary>
    /// 不能识别的原因，可以识别时返回 null
    /// </summary>
    private Status? GetBlockedStatus()
    {
        if (_source == null || !Config.RouteEnabled)
        {
            return Status.Off;
        }

        if (!_detector.IsAvailable)
        {
            return Status.NoModel;
        }

        if (_runtimeService.Current == null)
        {
            return Status.NoRuntime;
        }

        return _dispatcher.IsInTask ? Status.InTask : null;
    }

    /// <summary>
    /// 开启时记录日志。不要求先打开地图遮罩，只提醒显示上的差别
    /// </summary>
    private void LogStarted()
    {
        _logger.LogInformation("视频跟跑：已开启");
        if (!_allConfig.MaskWindowConfig.MaskEnabled)
        {
            _logger.LogWarning("视频跟跑：遮罩窗口未启用，路线无法显示。请在“启动”页开启遮罩窗口");
        }
        else if (!_allConfig.MapMaskConfig.Enabled)
        {
            _logger.LogInformation("视频跟跑：地图遮罩未开启，大、小地图上只显示路线，不显示点位");
        }
    }

    /// <summary>
    /// 跟跑开关变化，可能在任意线程触发
    /// </summary>
    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GuideWindowConfig.RouteEnabled):
            case nameof(GuideWindowConfig.RoutePointerEnabled):
                RunOnUi(UpdateCapture);
                break;
            case nameof(GuideWindowConfig.RouteAutoWait) when !Config.RouteAutoWait:
                RunOnUi(StopWaiting);
                break;
        }
    }

    /// <summary>
    /// 截图器启动或停止
    /// </summary>
    private void OnEnvironmentChanged(object? sender, EventArgs e) => RunOnUi(UpdateCapture);

    /// <summary>
    /// 自动化任务开始或结束，在任务线程上触发
    /// </summary>
    private void OnTaskModeChanged(object? sender, bool inTask) => RunOnUi(UpdateCapture);

    /// <summary>
    /// 玩家位置变化，在识别线程上触发
    /// </summary>
    private void OnMapChanged()
    {
        if (_timer.IsEnabled)
        {
            _refresh.Request();
        }
    }

    /// <summary>
    /// 在界面线程执行
    /// </summary>
    private static void RunOnUi(Action action) => Application.Current?.Dispatcher.BeginInvoke(action);

    #endregion

    #region 路线文件与离线生成

    /// <summary>
    /// 当前视频变化：结束上一个视频的生成，查找新视频的路线文件
    /// </summary>
    private void OnVideoChanged()
    {
        _generator.Cancel();
        _hasNoticedFile = false;
        LoadFile();
    }

    /// <summary>
    /// 读取当前视频的路线文件，换视频或生成完成后调用
    /// </summary>
    private void LoadFile()
    {
        _file = _source?.Video is { } video ? _fileStore.Load(video) : new VideoRouteFileResult(VideoRouteFileStatus.None);
        UpdateGenerateState();
        UpdateCapture();
    }

    /// <summary>
    /// 路线文件存在但不能使用时提示一次，改为实时识别
    /// </summary>
    private void NoticeFile()
    {
        var text = _file.Status switch
        {
            VideoRouteFileStatus.Unsupported => "路线文件需要更新 BetterGI 后才能使用",
            VideoRouteFileStatus.Replaced => "视频已被替换，请重新生成全程路线",
            VideoRouteFileStatus.Broken => "路线文件已损坏，请重新生成全程路线",
            _ => null,
        };
        if (text != null && !_hasNoticedFile)
        {
            _hasNoticedFile = true;
            NoticeRaised?.Invoke(text);
        }
    }

    /// <summary>
    /// 开始或取消生成当前视频的全程路线。不需要开启跟跑，也不需要启动截图器
    /// </summary>
    public void ToggleGenerate()
    {
        if (_generator.IsRunning)
        {
            _generator.Cancel();
            NoticeRaised?.Invoke("已取消生成");
            return;
        }

        if (_source is not { Video: { } video } source)
        {
            return;
        }

        if (!_detector.IsAvailable)
        {
            NoticeRaised?.Invoke("缺少小地图检测模型");
            return;
        }

        _generator.Start(source, video, _dispatcher.IsInTask);
        NoticeRaised?.Invoke(_dispatcher.IsInTask ? "任务结束后开始生成全程路线" : "开始生成全程路线");
    }

    /// <summary>
    /// 更新离线生成的菜单状态
    /// </summary>
    private void UpdateGenerateState()
    {
        State.IsGenerating = _generator.IsRunning;
        State.CanGenerate = _generator.IsRunning || _source?.Video != null;
        State.IsRouteFileNewer = _file.Status is VideoRouteFileStatus.Newer or VideoRouteFileStatus.Unsupported;
        State.GenerateText = _generator switch
        {
            { IsPaused: true } => $"取消生成（{_generator.Percent}%，任务中暂停）",
            { IsRunning: true } => $"取消生成（{_generator.Percent}%）",
            _ => _file.Status switch
            {
                VideoRouteFileStatus.None => "生成全程路线",
                VideoRouteFileStatus.Outdated => "更新全程路线",
                _ => "重新生成全程路线",
            },
        };
    }

    #endregion

    #region 刷新

    /// <summary>
    /// 播放位置变化。拖动进度条或换视频后重新就位
    /// </summary>
    private void OnPlayheadChanged(GuidePlayhead playhead)
    {
        var previous = _playhead;
        _playhead = playhead;
        if (previous == null || previous.VideoId != playhead.VideoId
                             || Math.Abs(previous.TimeAt(playhead.ReceivedAt) - playhead.Time) > SeekSeconds)
        {
            _follower.Reset();
            _autoWait.Reset();
            _pointer.Hide();
        }

        _refresh.Request();
    }

    /// <summary>
    /// 收到 UP 主头像
    /// </summary>
    private void OnAvatarReceived(GuideAvatar avatar)
    {
        _avatar = avatar;
        _refresh.Request();
    }

    /// <summary>
    /// 当前视频无法提前识别
    /// </summary>
    private void OnSourceFailed(string reason)
    {
        _failedVideoId = _playhead?.VideoId;
        _refresh.Request();
    }

    /// <summary>
    /// 结合路线、播放位置和玩家位置，更新遮罩、自动等待和状态
    /// </summary>
    private void Refresh()
    {
        if (!_timer.IsEnabled)
        {
            return;
        }

        var route = _file.Route ?? _recognizer.Route;
        if (_playhead is not { VideoId: { } videoId } playhead)
        {
            _maskState.Publish(MapRouteScene.Empty);
            _pointer.Hide();
            SetStatus(Status.NoVideo);
            return;
        }

        // 换视频后，新视频的第一个结果出来前不显示旧路线
        if (route.VideoId != videoId)
        {
            route = VideoRoute.Empty;
        }

        var now = Environment.TickCount64;
        var time = playhead.TimeAt(now);
        var player = GetPlayerPosition();
        var follow = _follower.Update(route.Segments, time, player, now);
        var video = route.PositionAt(time);
        var avatar = _avatar?.VideoId == videoId ? _avatar.Image : null;
        _maskState.Publish(new MapRouteScene(route.Segments, follow.Progress, follow.Walked, video,
            // 还没有路线时，先指向视频中的人物
            route.Segments.Count == 0 ? video : follow.Target)
        {
            Spots = route.Spots,
            Avatar = avatar,
        });
        _pointer.Update(new VideoPointerInput(videoId, time, player == null ? default : _mapSource.Current.MiniMapViewport,
            route.KnownPositionAt(time), avatar));
        UpdateAutoWait(follow, time, playhead.Paused);
        UpdateStatus(route, time, videoId, player, follow);
    }

    /// <summary>
    /// 玩家位置：地图遮罩已有的小地图定位结果，视口中心就是玩家
    /// </summary>
    private RoutePosition? GetPlayerPosition()
    {
        var map = _mapSource.Current;
        if (map.IsInBigMap || !map.MiniMapViewport.HasArea)
        {
            return null;
        }

        var rect = map.MiniMapViewport.Rect;
        return new RoutePosition(map.MiniMapViewport.MapType, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
    }

    /// <summary>
    /// 自动等待：视频领先太多时暂停，追上后继续
    /// </summary>
    private void UpdateAutoWait(RouteFollowResult follow, double time, bool paused)
    {
        if (!Config.RouteAutoWait)
        {
            return;
        }

        switch (_autoWait.Update(follow.Status, time - follow.Progress, paused, Config.RouteWaitSeconds))
        {
            case RouteAutoWait.Action.Pause:
                _ = _player?.ExecuteAsync(GuidePlayerCommand.Pause);
                break;
            case RouteAutoWait.Action.Resume:
                _ = _player?.ExecuteAsync(GuidePlayerCommand.Play);
                break;
        }
    }

    /// <summary>
    /// 结束自动等待，继续播放由它暂停的视频
    /// </summary>
    private void StopWaiting()
    {
        // 执行任务时视频由小窗的“任务开始时暂停视频”控制，这里不恢复
        if (_autoWait.IsWaiting && !_dispatcher.IsInTask)
        {
            _ = _player?.ExecuteAsync(GuidePlayerCommand.Play);
        }

        _autoWait.Reset();
    }

    #endregion

    #region 状态文案

    /// <summary>
    /// 根据识别结果更新状态
    /// </summary>
    private void UpdateStatus(VideoRoute route, double time, string videoId, RoutePosition? player, RouteFollowResult follow)
    {
        var samples = route.SamplesFrom(time - StatusLookBehindSeconds);
        var ahead = samples.LastOrDefault(sample => sample.Position != null);
        if (_autoWait.IsWaiting)
        {
            SetStatus(Status.Waiting);
        }
        else if (ahead != null || route == _file.Route)
        {
            var target = route.PositionAt(follow.Progress);
            if (target is { } position && player is { } current && position.MapType != current.MapType)
            {
                SetStatus(Status.OtherMap, position.MapType.GetDescription());
            }
            else if (ahead != null)
            {
                SetStatus(Status.Ready, Math.Max(0, ahead.Time - time).ToString("F0"));
            }
            else
            {
                SetStatus(Status.Loaded, _file.Status == VideoRouteFileStatus.Outdated ? "，路线文件可更新" : string.Empty);
            }
        }
        else if (_failedVideoId == videoId)
        {
            SetStatus(Status.Unsupported);
        }
        else if (samples.Count < FailureSamples)
        {
            SetStatus(Status.Recognizing);
        }
        else
        {
            SetStatus(samples.Any(sample => sample.HasMiniMap) ? Status.NotLocated : Status.NoMiniMap);
        }
    }

    /// <summary>
    /// 更新状态文案，种类变化时在小窗上提示一次
    /// </summary>
    /// <param name="status">状态种类</param>
    /// <param name="detail">文案中的数值或名称</param>
    private void SetStatus(Status status, string detail = "")
    {
        State.StatusText = status switch
        {
            Status.Off => string.Empty,
            Status.NoRuntime => "启动截图器后开始识别",
            Status.NoModel => "缺少小地图检测模型",
            Status.InTask => "执行任务时暂停识别",
            Status.NoVideo => "打开 B 站视频后开始识别",
            Status.Unsupported => "当前视频无法提前识别",
            Status.Recognizing => "正在识别",
            Status.NoMiniMap => "没有找到小地图",
            Status.NotLocated => "小地图无法识别，画质请选 1080P",
            Status.OtherMap => $"视频在：{detail}",
            Status.Waiting => "等你跟上",
            Status.Loaded => $"已载入全程路线{detail}",
            _ => $"已识别到后面 {detail} 秒",
        };
        if (status == _status)
        {
            return;
        }

        // 识别过程中的短暂切换不提示：菜单、过场时会反复出现
        var isTransient = status is Status.Off or Status.InTask or Status.Recognizing
                          || status == Status.Ready && _status is Status.Waiting or Status.NoMiniMap or Status.NotLocated
                          || status == Status.Loaded && _status is Status.Waiting;
        _status = status;
        if (!isTransient)
        {
            NoticeRaised?.Invoke($"跟跑：{State.StatusText}");
        }
    }

    #endregion
}
