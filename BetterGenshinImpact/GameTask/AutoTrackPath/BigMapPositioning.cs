using System;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

/// <summary>
/// 同一帧的中心、范围与异步遮罩使用相同的定位规则。首选成功后不执行备用算法。
/// </summary>
internal readonly struct BigMapPositioning(TpConfig config, ILogger? logger = null)
{
    // 固定当前帧的模式，避免排队时用户修改设置影响该帧。
    private readonly BigMapPositioningMode _mode = config.BigMapPositioningMode;
    // 缩放为 1 时每个世界单位对应的屏幕像素数。
    private readonly double _mapScaleFactor = config.MapScaleFactor;

    // 仅在两种优先模式中启用网络和原定位校验。
    private bool Enabled => _mode is BigMapPositioningMode.OriginalFirst or BigMapPositioningMode.LandmarkFirst;

    // JS 允许传入不同大小写的地图名。两种方法必须按同一地图名执行图层换算。
    public string NormalizeMapName(string name) =>
        Enabled && Enum.TryParse<MapTypes>(name, true, out var map) && Enum.IsDefined(map) ? map.ToString() : name;

    // 同一个世界距离在提瓦特的 256 级底图上为 5 px，在独立地图的 1024 级底图上为 20 px。
    public double? ErrorLimit(string mapName) =>
        Enabled ? (mapName == nameof(MapTypes.Teyvat) ? 5d : 20d) : null;

    // 按配置顺序尝试定位，首选有结果时跳过另一种方法。
    public T? Resolve<T>(Func<T?> original, Func<T?> landmarks) where T : struct
    {
        if (!Enabled) return original();

        var networkFirst = _mode == BigMapPositioningMode.LandmarkFirst;
        var first = networkFirst ? landmarks : original;
        var second = networkFirst ? original : landmarks;
        var result = Try(first);
        if (result.HasValue) return result;

        logger?.LogDebug("大地图首选定位未获得可信结果，切换至{Method}", networkFirst ? "原有定位" : "传送点网络");
        return Try(second);
    }

    // 把识别异常转换为空结果，任务停止信号除外。
    private T? Try<T>(Func<T?> locate) where T : struct
    {
        try
        {
            return locate();
        }
        catch (Exception ex) when (!TpTask.IsTaskStopException(ex))
        {
            logger?.LogDebug(ex, "大地图定位异常");
            return null;
        }
    }

    // 遮罩的灰度图在后台处理，滑块必须从入队时的同一帧读取。
    public double? ReadZoom(ImageRegion frame)
    {
        if (!Enabled) return null;
        try
        {
            return TpTask.ReadBigMapZoomLevel(frame);
        }
        catch (Exception ex) when (!TpTask.IsTaskStopException(ex))
        {
            logger?.LogDebug(ex, "无法读取传送点网络定位所需的地图缩放");
            return null;
        }
    }

    // 同步定位时按需读取当前帧的滑块。
    public LandmarkGrid? GetGrid(ImageRegion frame, string mapName) =>
        GetGrid(frame.CacheGreyMat, mapName, ReadZoom(frame));

    // 用同帧图像和缩放读数计算世界坐标与屏幕像素之间的映射。
    public LandmarkGrid? GetGrid(Mat gray, string mapName, double? zoom)
    {
        if (!Enabled || zoom is not double level || !double.IsFinite(level) || level is < .95 or > 6.05 ||
            !Enum.TryParse<MapTypes>(mapName, true, out var map) || !Enum.IsDefined(map)) return null;

        var locator = LandmarkLocator.ForMap(map.ToString());
        var icons = MapLandmarkDetector.Detect(gray);
        var grid = locator.EstimateGrid(icons, gray.Width, level, _mapScaleFactor, out var scale);
        logger?.LogDebug("传送点网络定位，地图 {Map}，缩放 {Zoom:F2}，网络比例 {Scale:F4}，内点 {Count}，误差 {Rms:F2} px",
            mapName, zoom, scale, grid?.LandmarkCount ?? 0, grid?.ErrorPx);
        return grid;
    }
}
