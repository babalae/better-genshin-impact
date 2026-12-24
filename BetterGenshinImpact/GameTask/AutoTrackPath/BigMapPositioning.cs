using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OpenCv;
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
    // 各场景直接用世界坐标拟合。1080P、缩放等级 1 时的像素比例固定，
    // 不使用可能保留旧值 2.661 的拖图配置 MapScaleFactor。
    private const double LandmarkPixelsPerUnit = 2.361;

    // 仅在两种优先模式中启用网络和原定位校验。
    public bool Enabled => _mode is BigMapPositioningMode.OriginalFirst or BigMapPositioningMode.LandmarkFirst;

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

    // 固定该帧滑块的基准坐标，后台无需访问配置或原始截图区域。
    private readonly int _zoomStart = config.ZoomStartY;
    private readonly int _zoomEnd = config.ZoomEndY;

    // 归一化可能把超宽的低矮窗口放大，按区域树中的原始捕获尺寸判断网络是否可用。
    public bool CanUseLandmarks(ImageRegion frame) => Enabled && frame.GetAssetScale() == 1;

    // 沿用原有按钮判定。仅网络定位复用滑块中心，不影响背景定位。
    public bool CheckMap(ImageRegion frame, out double? zoom, bool allowSettingsOnly = false)
    {
        zoom = null;
        if (frame.SrcMat.Empty()) return false;
        var slider = RecognitionAssets.Get("QuickTeleport", "MapScaleButton", frame);
        if (slider.RegionOfInterest != slider.RegionOfInterest.ClampTo(frame.SrcMat)) return false;
        using var button = frame.Find(slider);
        if (button.IsExist())
        {
            if (CanUseLandmarks(frame)) zoom = Zoom(button.Y + button.Height / 2d);
            return true;
        }

        // 未分类的遮罩帧也可通过设置按钮确认地图界面。
        if (!allowSettingsOnly) return false;
        using var settings = frame.Find(RecognitionAssets.Get("QuickTeleport", "MapSettingsButton", frame));
        return settings.IsExist();
    }

    // 任务与遮罩均使用已归一到 1080P 的整帧坐标。
    private double Zoom(double centerY) => 6 - 5 * (_zoomEnd - centerY) / (_zoomEnd - _zoomStart);

    // 遮罩已知处于地图时，在后台真正需要网络定位时才读取同帧灰度图。
    public double? ReadZoom(Mat gray)
    {
        if (!Enabled || gray.Width < 1920 || gray.Height < 1080) return null;
        var slider = RecognitionAssets.Get("QuickTeleport", "MapScaleButton", gray.Width, gray.Height);
        using var roi = new Mat(gray, slider.RegionOfInterest);
        var template = slider.TemplateImageGreyMat!;
        var match = MatchTemplateHelper.FindBestMatch(roi, template, slider.TemplateMatchMode, slider.MaskMat, slider.Threshold);
        return match is { } hit ? Zoom(slider.RegionOfInterest.Y + hit.Location.Y + template.Height / 2d) : null;
    }

    // 用同帧图像和缩放读数计算世界坐标与屏幕像素之间的映射。
    public LandmarkGrid? GetGrid(Mat gray, string mapName, double? zoom)
    {
        if (!Enabled || gray.Width < 1920 || gray.Height < 1080 ||
            zoom is not double level || !double.IsFinite(level) || level is < .95 or > 6.05 ||
            !Enum.TryParse<MapTypes>(mapName, true, out var map) || !Enum.IsDefined(map)) return null;

        var grid = FitGrid(MapLandmarkDetector.Detect(gray), gray.Size(), map, level, out var networkZoom, out var scale);
        logger?.LogDebug("传送点网络定位，地图 {Map}，滑块读数 {Zoom:F2}，网络档位 {NetworkZoom:F2}，网络比例 {Scale:F4}，内点 {Count}，误差 {Rms:F2} px",
            mapName, level, networkZoom, scale, grid?.LandmarkCount ?? 0, grid?.ErrorPx);
        return grid;
    }

    // 遮罩没有目标地图。只检测一次图标，再分别按各地图的滑块先验拟合。
    public (MapTypes Map, LandmarkGrid Grid)? GetSceneGrid(Mat gray, double? zoom)
    {
        if (!Enabled || gray.Width < 1920 || gray.Height < 1080 ||
            zoom is not double level || !double.IsFinite(level) || level is < .95 or > 6.05) return null;

        var icons = MapLandmarkDetector.Detect(gray);
        if (icons.Count < 3) return null;

        (MapTypes Map, LandmarkGrid Grid)? result = null;
        double networkZoom = 0;
        var size = gray.Size();
        foreach (var map in Enum.GetValues<MapTypes>())
        {
            var grid = FitGrid(icons, size, map, level, out var candidateZoom, out var scale);
            if (grid == null)
            {
                // 只要四个内点仍能达到最低支持率，搜索范围内的拟合解就能否决其他地图，但不能直接输出。
                if (icons.Count * LandmarkLocator.MinInlierRatio <= 4 && scale is double fitted &&
                    Math.Abs(fitted * candidateZoom / LandmarkPixelsPerUnit - 1) <= LandmarkLocator.SearchScaleDeviation)
                    return null;
                continue;
            }

            // 上次地图只能提示背景搜索顺序。多图成立或仅凭部分图标组成的三角形，均交给背景定位。
            if (result.HasValue || (grid.LandmarkCount == 3 && icons.Count > 3)) return null;
            result = (map, grid);
            networkZoom = candidateZoom;
        }

        if (result is { } match)
            logger?.LogDebug("遮罩网络定位，地图 {Map}，滑块读数 {Zoom:F2}，网络档位 {NetworkZoom:F2}，网络比例 {Scale:F4}，内点 {Count}，误差 {Rms:F2} px",
                match.Map, level, networkZoom, match.Grid.PixelsPerUnit, match.Grid.LandmarkCount, match.Grid.ErrorPx);
        return result;
    }

    // 已知地图与自动判图共用比例换算及几何校验。
    private static LandmarkGrid? FitGrid(List<MapLandmark> icons, Size size, MapTypes map, double level,
        out double networkZoom, out double? scale)
    {
        // 同一滑块行程对应的网络档位因地图而异，仅对已实测的独立地图换算。
        networkZoom = map switch
        {
            MapTypes.TheChasm or MapTypes.Enkanomiya or MapTypes.SeaOfBygoneEras or
                MapTypes.AncientSacredMountain or MapTypes.TempleOfSpace => 1 + (level - 1) * 3 / 5,
            MapTypes.MoonCanon => 1 + (level - 1) * 8 / 5,
            _ => level
        };
        // 霜月的网络档位可超过 6。仍用原始读数校验滑块，拟合先验为 2.361 / 网络档位。
        double scaleFactor = LandmarkPixelsPerUnit * (level / networkZoom);
        return LandmarkLocator.ForMap(map.ToString()).EstimateGrid(icons, size.Width, level, scaleFactor, out scale, size.Height);
    }
}
