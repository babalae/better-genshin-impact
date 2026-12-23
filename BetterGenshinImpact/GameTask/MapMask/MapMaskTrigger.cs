using System;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Layer;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Rect = System.Windows.Rect;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 地图遮罩触发器
/// </summary>
public class MapMaskTrigger : ITaskTrigger
{
    private readonly ILogger<MapMaskTrigger> _logger = App.GetLogger<MapMaskTrigger>();

    public string Name => "地图遮罩";
    public bool IsEnabledByConfig => _maskConfig.Enabled;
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
    private readonly MapMaskConfig _maskConfig;

    private readonly string _mapMatchingMethod;

    private readonly TemplateMatchStabilityDetector _detector = new();

    private DateTime _prevExecute = DateTime.MinValue;

    // 图像连续稳定次数
    private int _stableCount = 0;

    private ISceneMap _teyvatMap => MapManager.GetMap(MapTypes.Teyvat, _mapMatchingMethod);
    private OpenCvSharp.Rect _prevRect = default;
    private readonly object _prevRectLock = new();

    private const int RectDebounceThreshold = 3;

    private readonly NavigationInstance _navigationInstance = new();

    /// <summary>
    /// 创建地图遮罩触发器
    /// </summary>
    /// <param name="runtime">本触发器所属的运行环境</param>
    /// <param name="config">配置根</param>
    public MapMaskTrigger(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _config = config;
        _maskConfig = config.MapMaskConfig;
        _mapMatchingMethod = config.PathingConditionConfig.MapMatchingMethod;
    }


    private sealed class ComputeWorkItem : IDisposable
    {
        public required string MapMatchingMethod { get; init; }
        // 与入队的地图截图绑定的定位配置。
        public BigMapPositioning Positioning { get; init; }
        // 当前截图对应的滑块缩放等级。
        public double? BigMapZoom { get; init; }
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
            Rect? miniMapViewport = null;

            if (inBigMapUi)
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
            else
            {
                // 主界面上展示小地图
                if (_maskConfig.MiniMapMaskEnabled)
                {
                    if (Bv.IsInMainUi(region))
                    {
                        var srcMat = region.SrcMat.Clone();
                        EnqueueMiniMapCompute(new ComputeWorkItem
                        {
                            MapMatchingMethod = mapMatchingMethod,
                            Mat = srcMat
                        });

                        // 自动记录路径
                        if (_maskConfig.PathAutoRecordEnabled)
                        {
                            // ...
                        }
                    }
                    else
                    {
                        miniMapViewport = new Rect(0, 0, 0, 0);
                    }
                }

                lock (_prevRectLock)
                {
                    _prevRect = default;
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

        OpenCvSharp.Rect prevRect;
        lock (_prevRectLock)
        {
            prevRect = _prevRect;
        }

        var sceneMap = (SceneBaseMap)MapManager.GetMap(MapTypes.Teyvat, workItem.MapMatchingMethod);
        var positioning = workItem.Positioning;
        var rect256 = ResolveViewport(sceneMap, positioning, workItem.Mat.Width, workItem.Mat.Height,
            () => positioning.GetGrid(workItem.Mat, nameof(MapTypes.Teyvat), workItem.BigMapZoom ?? positioning.ReadZoom(workItem.Mat)),
            () => BigMapTeyvat256Layer.GetInstance(sceneMap).GetBigMapRect(workItem.Mat, prevRect,
                positioning.ErrorLimit(nameof(MapTypes.Teyvat))), out var rect2048);
        if (rect256 != default)
        {
            if (IsAbnormalViewport(rect256, positioning, workItem.Mat.Width, workItem.Mat.Height))
            {
                lock (_prevRectLock)
                {
                    _prevRect = default;
                }
                return;
            }

            lock (_prevRectLock)
            {
                _prevRect = rect256;
            }
        }

        PublishMapState(bigMapViewport: rect2048);
    }

    // 按 256 级图层尺寸排除异常视口。
    private static bool IsAbnormalViewport(OpenCvSharp.Rect rect, BigMapPositioning positioning, int width, int height)
    {
        if (!positioning.Enabled)
            return rect is { Width: < 50, Height: < 40 } or { Width: > 3000, Height: > 1800 };

        // 两轴应等比缩放，允许底图取整和四角校验各自的误差。
        return rect.Width is < 50 or > 3000 || rect.Height is < 40 or > 1800 ||
               Math.Abs(rect.Width * (double)height - rect.Height * (double)width) > 11d * (width + height);
    }

    // 遮罩使用 2048 图层，原背景算法的局部搜索缓存使用 256 图层。
    internal static OpenCvSharp.Rect ResolveViewport(ISceneMap map, BigMapPositioning positioning, int width, int height,
        Func<LandmarkGrid?> landmarks, Func<OpenCvSharp.Rect> background, out Rect viewport)
    {
        const int s = TeyvatMap.BigMap256ScaleTo2048;
        static OpenCvSharp.Rect To256(OpenCvSharp.Rect r) => new(r.X / s, r.Y / s, r.Width / s, r.Height / s);

        // 在尝试备用方法前检查视口尺寸。均失败时保留异常矩形，让上层按原逻辑清空局部搜索缓存。
        OpenCvSharp.Rect rejected = default;
        OpenCvSharp.Rect? Check(OpenCvSharp.Rect image)
        {
            if (image.Width <= 0 || image.Height <= 0) return null;
            if (!IsAbnormalViewport(To256(image), positioning, width, height)) return image;
            rejected = image;
            return null;
        }

        var image = positioning.Resolve<OpenCvSharp.Rect>(() =>
        {
            var rect = background();
            return Check(new OpenCvSharp.Rect(rect.X * s, rect.Y * s, rect.Width * s, rect.Height * s));
        }, () => landmarks() is { } grid
            ? Check(map.ConvertGenshinMapCoordinatesToImageCoordinates(grid.WorldRect(width, height)))
            : null) ?? rejected;

        viewport = new Rect(image.X, image.Y, image.Width, image.Height);
        return To256(image);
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

        // 遮罩会持续收到新帧，分类的分区都匹配失败时等下一帧，不做耗时数秒的全图匹配
        _navigationInstance.GetPositionStable(imageRegion, nameof(MapTypes.Teyvat), workItem.MapMatchingMethod, out var result, allowFullSearch: false);
        if (result != null)
        {
            var sceneMap = MapManager.GetMap(MapTypes.Teyvat, workItem.MapMatchingMethod);
            PublishMapState(miniMapViewport: CreateMiniMapViewport(result, sceneMap));
        }
        else
        {
            PublishMapState(miniMapViewport: new Rect(0, 0, 0, 0));
        }
    }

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
    private void PublishMapState(bool? isInBigMap = null, Rect? bigMapViewport = null, Rect? miniMapViewport = null)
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
