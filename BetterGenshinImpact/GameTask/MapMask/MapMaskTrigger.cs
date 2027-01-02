using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask.Track;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Vanara.PInvoke;
using Rect = System.Windows.Rect;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 地图遮罩触发器
/// </summary>
public class MapMaskTrigger : ITaskTrigger
{
    private readonly ILogger<MapMaskTrigger> _logger = App.GetLogger<MapMaskTrigger>();

    public string Name => "地图遮罩";

    /// <summary>
    /// 地图遮罩开启，或其他功能（视频跟跑）需要玩家位置时运行
    /// </summary>
    public bool IsEnabledByConfig => _maskConfig.Enabled || _runtime.MaskWindowMapState.IsPositionRequested;
    public int Priority => 1; // 低优先级
    public bool IsExclusive => false;

    public bool SupportsGameUiCategory(GameUiCategory category) =>
        category is GameUiCategory.BigMap or GameUiCategory.Unknown;

    /// <summary>
    /// 本触发器所属的运行环境。只借用其中的遮罩单例（MaskWindowMapState），并据 IsStopping 判断后台结果是否作废
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 地图遮罩配置
    /// </summary>
    private MapMaskConfig _maskConfig => _config.MapMaskConfig;

    /// <summary>
    /// 移动轨迹记录。随本触发器运行，自动任务期间触发器停用，记录也随之停止
    /// </summary>
    private readonly MapTrackRecorder _trackRecorder;

    /// <summary>
    /// 神瞳与宝箱的拾取记录
    /// </summary>
    private readonly MapPickupRecorder _pickupRecorder;

    /// <summary>
    /// 是否自动记录拾取
    /// </summary>
    private bool IsPickupRecordEnabled => _maskConfig is { Enabled: true, AutoRecordPickupsEnabled: true };

    /// <summary>
    /// 只为记录轨迹或拾取而定位时的间隔。轨迹最多每 0.5 秒一个点，不需要像遮罩那样每帧定位
    /// </summary>
    private static readonly TimeSpan TrackLocateInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// 轨迹样本的最短间隔。遮罩在每帧定位时，跳过多余的动作识别
    /// </summary>
    private static readonly TimeSpan TrackSampleInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// 两次读取跳跃键的间隔超过它时，忽略期间的按键：可能是触发器停用时按下的
    /// </summary>
    private static readonly TimeSpan JumpKeyPollTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 上一次提交小地图定位的时间，只在调度线程上使用
    /// </summary>
    private TimeSpan _prevMiniMapEnqueue = TimeSpan.MinValue;

    /// <summary>
    /// 上一个轨迹样本的截图时间，只在小地图后台线程上使用
    /// </summary>
    private TimeSpan _prevTrackSample = TimeSpan.MinValue;

    /// <summary>
    /// 上一次读取跳跃键的时间，只在调度线程上使用
    /// </summary>
    private TimeSpan _prevJumpKeyPoll = TimeSpan.MinValue;

    /// <summary>
    /// 上一次读取时跳跃键是否按着，只在调度线程上使用
    /// </summary>
    private bool _prevJumpKeyDown;

    private readonly TemplateMatchStabilityDetector _detector = new();

    private DateTime _prevExecute = DateTime.MinValue;

    // 图像连续稳定次数
    private int _stableCount = 0;

    /// <summary>
    /// 大地图识别，只在大地图后台线程上使用
    /// </summary>
    private readonly BigMapSceneLocator _bigMapLocator = new();

    /// <summary>
    /// 小地图识别，只在小地图后台线程上使用
    /// </summary>
    private readonly MiniMapSceneLocator _miniMapLocator = new();

    /// <summary>
    /// 最近一次识别到的地图，大、小地图都会更新。只用作大地图识别时最先匹配的地图，过期也不影响结果
    /// </summary>
    private volatile MapTypes _lastMapType = MapTypes.Teyvat;

    /// <summary>
    /// 创建地图遮罩触发器
    /// </summary>
    /// <param name="runtime">本触发器所属的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="trackRecorder">移动轨迹记录</param>
    /// <param name="mapPickups">神瞳与宝箱的拾取记录</param>
    public MapMaskTrigger(GameRuntime runtime, AllConfig config, MapTrackRecorder trackRecorder, MapPickupService mapPickups)
    {
        _trackRecorder = trackRecorder;
        _pickupRecorder = new MapPickupRecorder(config, mapPickups, _logger);
        _runtime = runtime;
        _config = config;
    }


    private sealed class ComputeWorkItem : IDisposable
    {
        public required string MapMatchingMethod { get; init; }
        // 与入队的地图截图绑定的定位配置。
        public BigMapPositioning Positioning { get; init; }
        // 当前截图对应的滑块缩放等级。
        public double? BigMapZoom { get; init; }

        /// <summary>截图时间。定位在后台执行，完成时已经过去了一段时间</summary>
        public TimeSpan CapturedAt { get; init; }

        public Mat? Mat { get; set; }

        public void Dispose()
        {
            Mat?.Dispose();
            Mat = null;
        }
    }

    private ComputeWorkItem? _pendingBigMapCompute;
    private int _bigMapWorkerRunning;
    private ComputeWorkItem? _pendingMiniMapCompute;
    private int _miniMapWorkerRunning;

    /// <summary>
    /// 是否处于启用状态。后台计算线程和 UI 线程据此丢弃停用之后才到达的结果
    /// </summary>
    private volatile bool _active;

    public void OnEnabled(object? options)
    {
        _active = true;
    }

    /// <summary>
    /// 停用时丢弃待计算的帧，并隐藏遮罩上的点位
    /// </summary>
    public void OnDisabled()
    {
        _active = false;

        var pendingBigMapCompute = Interlocked.Exchange(ref _pendingBigMapCompute, null);
        pendingBigMapCompute?.Dispose();
        var pendingMiniMapCompute = Interlocked.Exchange(ref _pendingMiniMapCompute, null);
        pendingMiniMapCompute?.Dispose();

        // 退役的触发器可能在下一会话的第一帧才收到停用回调，这里只清理借用的地图状态单例，
        // 不使用截图器、输入或窗口；解绑时 GameRuntimeService 也会重置一次
        _runtime.MaskWindowMapState.Reset();
    }

    /// <summary>
    /// 接收每帧截图内容并驱动大地图/小地图的异步定位与UI更新
    /// </summary>
    /// <param name="content">捕获到的画面内容</param>
    public void OnCapture(CaptureContent content)
    {
        var now = _trackRecorder.Now;
        var isTrackEnabled = _trackRecorder.IsEnabled;
        if (isTrackEnabled)
        {
            // 放在下面的间隔判断之前，每帧都读取，避免漏掉短按
            PollJumpKey(now);
        }

        var isPickupEnabled = IsPickupRecordEnabled;
        if (isPickupEnabled)
        {
            // 同样放在间隔判断之前，避免漏掉自动拾取在这一帧的交互
            RecordPickups(content, now);
        }

        if ((DateTime.Now - _prevExecute).TotalMilliseconds <= 50)
        {
            return;
        }

        _prevExecute = DateTime.Now;

        try
        {
            var region = content.CaptureRectArea;
            var positioning = new BigMapPositioning(_config.TpConfig, _logger);
            var inBigMapUi = content.CurrentGameUiCategory == GameUiCategory.BigMap;
            double? zoom = null;
            if (!inBigMapUi && positioning.Enabled)
            {
                // 仅设置按钮命中时仍可使用背景，标记滑块已查找，避免后台重复识别。
                inBigMapUi = positioning.CheckMap(region, out zoom, allowSettingsOnly: true);
                zoom ??= double.NaN;
            }
            else if (!inBigMapUi)
            {
                inBigMapUi = Bv.IsInBigMapUi(region);
            }
            var mapMatchingMethod = _config.PathingConditionConfig.MapMatchingMethod;
            MaskMapViewport? miniMapViewport = null;

            if (inBigMapUi)
            {
                if (isTrackEnabled)
                {
                    _trackRecorder.ReportBigMap();
                }

                // 大地图遮罩关闭，且没有其他功能需要位置时，不识别大地图
                if (_maskConfig.BigMapMaskEnabled || _runtime.MaskWindowMapState.IsPositionRequested)
                {
                    if (_detector.IsStable(region.CacheGreyMat))
                    {
                        _stableCount++;
                        if (_stableCount >= 20)
                        {
                            _stableCount = 0;
                        }
                    }
                    else
                    {
                        _stableCount = 0;
                    }

                    if (_stableCount == 0)
                    {
                        EnqueueBigMapCompute(new ComputeWorkItem
                        {
                            MapMatchingMethod = mapMatchingMethod,
                            Positioning = positioning,
                            // 克隆灰度图后没有原始捕获区域，入队前排除不支持网络定位的帧。
                            BigMapZoom = positioning.CanUseLandmarks(region) ? zoom : double.NaN,
                            Mat = region.CacheGreyMat.Clone()
                        });
                    }
                }
            }
            else
            {
                // 主界面上展示小地图
                // 只为记录轨迹或拾取时降低定位频率
                if (_maskConfig.MiniMapMaskEnabled || _runtime.MaskWindowMapState.IsPositionRequested
                    || ((isTrackEnabled || isPickupEnabled) && IsElapsed(_prevMiniMapEnqueue, now, TrackLocateInterval)))
                {
                    if (Bv.IsInMainUi(region))
                    {
                        _prevMiniMapEnqueue = now;
                        var srcMat = region.SrcMat.Clone();
                        EnqueueMiniMapCompute(new ComputeWorkItem
                        {
                            MapMatchingMethod = mapMatchingMethod,
                            CapturedAt = now,
                            Mat = srcMat
                        });
                    }
                    else
                    {
                        miniMapViewport = default(MaskMapViewport);
                    }
                }
            }

            PublishMapState(isInBigMap: inBigMapUi, miniMapViewport: miniMapViewport);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "实时地图定位时发生异常");
        }
    }

    /// <summary>
    /// 入队大地图定位计算，仅保留正在执行与最新任务
    /// </summary>
    /// <param name="workItem">计算任务</param>
    private void EnqueueBigMapCompute(ComputeWorkItem workItem)
    {
        var previous = Interlocked.Exchange(ref _pendingBigMapCompute, workItem);
        previous?.Dispose();

        if (Interlocked.Exchange(ref _bigMapWorkerRunning, 1) == 0)
        {
            _ = Task.Run(BigMapWorkerLoop);
        }
    }

    /// <summary>
    /// 入队小地图定位计算，仅保留正在执行与最新任务
    /// </summary>
    /// <param name="workItem">计算任务</param>
    private void EnqueueMiniMapCompute(ComputeWorkItem workItem)
    {
        var previous = Interlocked.Exchange(ref _pendingMiniMapCompute, workItem);
        previous?.Dispose();

        if (Interlocked.Exchange(ref _miniMapWorkerRunning, 1) == 0)
        {
            _ = Task.Run(MiniMapWorkerLoop);
        }
    }

    /// <summary>
    /// 大地图计算工作线程循环
    /// </summary>
    private void BigMapWorkerLoop()
    {
        while (true)
        {
            var workItem = Interlocked.Exchange(ref _pendingBigMapCompute, null);
            if (workItem == null)
            {
                Interlocked.Exchange(ref _bigMapWorkerRunning, 0);
                if (Volatile.Read(ref _pendingBigMapCompute) != null && Interlocked.Exchange(ref _bigMapWorkerRunning, 1) == 0)
                {
                    continue;
                }

                return;
            }

            try
            {
                ProcessBigMapCompute(workItem);
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "地图遮罩异步计算时发生异常");
            }
            finally
            {
                workItem.Dispose();
            }
        }
    }

    /// <summary>
    /// 小地图计算工作线程循环
    /// </summary>
    private void MiniMapWorkerLoop()
    {
        while (true)
        {
            var workItem = Interlocked.Exchange(ref _pendingMiniMapCompute, null);
            if (workItem == null)
            {
                Interlocked.Exchange(ref _miniMapWorkerRunning, 0);
                if (Volatile.Read(ref _pendingMiniMapCompute) != null && Interlocked.Exchange(ref _miniMapWorkerRunning, 1) == 0)
                {
                    continue;
                }

                return;
            }

            try
            {
                ProcessMiniMapCompute(workItem);
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "地图遮罩异步计算时发生异常");
            }
            finally
            {
                workItem.Dispose();
            }
        }
    }

    /// <summary>
    /// 执行大地图定位计算并产出UI更新
    /// </summary>
    /// <param name="workItem">计算任务</param>
    private void ProcessBigMapCompute(ComputeWorkItem workItem)
    {
        if (workItem.Mat == null)
        {
            return;
        }

        var positioning = workItem.Positioning;
        var preferred = _lastMapType;
        var viewport = positioning.Enabled
            ? positioning.Resolve<MaskMapViewport>(
                () => _bigMapLocator.Locate(workItem.Mat, preferred, positioning),
                () => BigMapSceneLocator.LocateLandmarks(workItem.Mat, positioning, workItem.BigMapZoom))
            : _bigMapLocator.Locate(workItem.Mat, preferred);
        if (viewport is { } located)
        {
            _lastMapType = located.MapType;
        }

        // 识别失败时发布空视口，隐藏点位
        PublishMapState(bigMapViewport: viewport ?? default(MaskMapViewport));
    }

    /// <summary>
    /// 执行小地图定位计算并产出UI更新
    /// </summary>
    /// <param name="workItem">计算任务</param>
    private void ProcessMiniMapCompute(ComputeWorkItem workItem)
    {
        if (workItem.Mat == null)
        {
            return;
        }

        using var imageRegion = new ImageRegion(workItem.Mat, 0, 0);
        workItem.Mat = null;

        if (_miniMapLocator.Locate(imageRegion, workItem.MapMatchingMethod) is { } located)
        {
            _lastMapType = located.MapType;
            var sceneMap = MapManager.GetMap(located.MapType, workItem.MapMatchingMethod);
            PublishMapState(miniMapViewport: new MaskMapViewport(located.MapType, CreateMiniMapViewport(located.Match, sceneMap)));

            // 自动记录路径
            RecordTrack(imageRegion, located.MapType, located.Match, sceneMap, workItem.CapturedAt);

            // 拾取记录需要最近的角色位置
            if (IsPickupRecordEnabled
                && sceneMap.ConvertImageCoordinatesToGenshinMapCoordinates(located.Match.ImagePosition) is { } position)
            {
                _pickupRecorder.ReportLocation(
                    new MapTrackSample(workItem.CapturedAt, located.MapType, position.X, position.Y, MapTrackMotion.Normal));
            }
        }
        else
        {
            PublishMapState(miniMapViewport: default(MaskMapViewport));
        }
    }

    /// <summary>
    /// 识别并记录本帧的拾取，出错时不影响遮罩的定位
    /// </summary>
    /// <param name="content">捕获到的画面内容</param>
    /// <param name="now">截图时间</param>
    private void RecordPickups(CaptureContent content, TimeSpan now)
    {
        try
        {
            _pickupRecorder.OnCapture(content, now);
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "识别拾取时发生异常");
        }
    }

    /// <summary>
    /// 把一次成功的定位交给轨迹记录，同时识别同一帧画面中的动作
    /// </summary>
    /// <param name="imageRegion">定位所用的主界面截图</param>
    /// <param name="mapType">所在地图</param>
    /// <param name="match">定位结果</param>
    /// <param name="sceneMap">所在地图的坐标换算</param>
    /// <param name="capturedAt">截图时间</param>
    private void RecordTrack(ImageRegion imageRegion, MapTypes mapType, MiniMapMatchResult match, ISceneMap sceneMap, TimeSpan capturedAt)
    {
        // 停用或停止之后才算完的结果已作废，自动任务开始后不能再写入
        if (!_trackRecorder.IsEnabled || !_active || _runtime.IsStopping
            || !IsElapsed(_prevTrackSample, capturedAt, TrackSampleInterval)
            || sceneMap.ConvertImageCoordinatesToGenshinMapCoordinates(match.ImagePosition) is not { } position)
        {
            return;
        }

        _prevTrackSample = capturedAt;
        var motion = Bv.GetMotionStatus(imageRegion) switch
        {
            MotionStatus.Climb => MapTrackMotion.Climb,
            MotionStatus.Fly => MapTrackMotion.Fly,
            _ => MapTrackMotion.Normal
        };
        _trackRecorder.Report(
            new MapTrackSample(capturedAt, mapType, position.X, position.Y, motion, match.IsGroupLayer ? match.LayerId : null),
            IsJumpSupported);
    }

    /// <summary>
    /// 能否识别跳跃。跳跃没有画面特征，只能读取本机按键；网页版的操作可能来自触屏或手柄，不判断。
    /// 没有设置跳跃键时同样无法识别
    /// </summary>
    private bool IsJumpSupported => _runtime.Kind == GameRuntimeKind.Win32Window
                                    && _config.KeyBindingsConfig.Jump is not (KeyId.None or KeyId.Unknown);

    /// <summary>
    /// 读取跳跃键，按下时通知轨迹记录
    /// </summary>
    /// <param name="now">当前时间</param>
    private void PollJumpKey(TimeSpan now)
    {
        if (!IsJumpSupported)
        {
            return;
        }

        // 最高位表示正按着，最低位表示上次读取之后按过，用来补上两帧之间的短按
        var state = User32.GetAsyncKeyState((int)_config.KeyBindingsConfig.Jump.ToVK());
        var isRecent = !IsElapsed(_prevJumpKeyPoll, now, JumpKeyPollTimeout);
        if (isRecent && !_prevJumpKeyDown && (state & 0x8001) != 0)
        {
            _trackRecorder.ReportJumpKey();
        }

        _prevJumpKeyDown = (state & 0x8000) != 0;
        _prevJumpKeyPoll = now;
    }

    /// <summary>
    /// 距上一次是否已经超过指定间隔。上一次为 <see cref="TimeSpan.MinValue"/> 表示从未执行
    /// </summary>
    private static bool IsElapsed(TimeSpan previous, TimeSpan now, TimeSpan interval) =>
        previous == TimeSpan.MinValue || now - previous >= interval;

    /// <summary>将小地图定位中心及显示范围转换为场景原生图像视口。</summary>
    internal static Rect CreateMiniMapViewport(MiniMapMatchResult result, ISceneMap map)
    {
        // 将预处理放大的小地图像素按成功层的比例换算成游戏单位。
        var layerScale = result.LayerScale ?? 1;
        var worldUnitsPerScreenPixel = (double)MiniMapMatchConfig.ExactSize / MiniMapMatchConfig.OriginalSize / layerScale;

        // 复用地图坐标转换，取得每游戏单位对应的原生底图像素数。
        var origin = map.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f(0, 0));
        var unit = map.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f(1, 0));
        var size = MapAssets.MimiMapRect1080P.Width * worldUnitsPerScreenPixel * Math.Abs(unit.X - origin.X);
        var center = result.ImagePosition;
        return new Rect(center.X - size / 2, center.Y - size / 2, size, size);
    }

    /// <summary>
    /// 写入遮罩窗口地图点位状态。任意线程调用，立即返回；多次写入由状态对象按字段合并，
    /// 遮罩窗口侧合并后在 UI 线程刷新
    /// </summary>
    private void PublishMapState(bool? isInBigMap = null, MaskMapViewport? bigMapViewport = null, MaskMapViewport? miniMapViewport = null)
    {
        // 后台定位线程可能在本运行环境停止后才算完，此时结果已作废，直接丢弃（解绑时状态已由 GameRuntimeService 重置）
        if (_runtime.IsStopping)
        {
            return;
        }

        var mapState = _runtime.MaskWindowMapState;

        if (!_active)
        {
            mapState.Reset();
            return;
        }

        mapState.Update(isInBigMap, bigMapViewport, miniMapViewport);
    }
}
