using System;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing;

public class NavigationInstance
{
    /// <summary>上一次成功的定位结果，包含坐标和命中的层，没有时为 null。地图实例由多个调用方共享，因此保存在这里。</summary>
    private MiniMapMatchResult? _previousMatch;
    private DateTime _captureTime = DateTime.MinValue;

    // 按原消息类型发送，地图查看器仍可直接读取 NewValue 中的图像坐标。
    internal static void PublishPosition(string mapName, Point2f position, DateTime capturedAt)
        => WeakReferenceMessenger.Default.Send<PropertyChangedMessage<object>>(
            new NavigationPositionMessage(mapName, position, capturedAt));

    public void Reset()
    {
        _previousMatch = null;
    }
    
    public void SetPrevPosition(float x, float y)
    {
        // 外部只提供坐标，所属地图和层未知
        _previousMatch = new MiniMapMatchResult(new Point2f(x, y), null);
    }

    public Point2f GetPosition(ImageRegion imageRegion, string mapName, string mapMatchMethod)
    {
        using var colorMat = new Mat(imageRegion.SrcMat, MapAssets.Get(imageRegion).MimiMapRect);
        var captureTime = DateTime.UtcNow;
        var sceneMap = (SceneBaseMap)MapManager.GetMap(mapName, mapMatchMethod);
        var result = MatchPosition(sceneMap, colorMat, GetPreviousMatch(sceneMap.Type), 2, true);
        var p = result?.ImagePosition ?? default;
        SavePosition(result, captureTime);
        PublishPosition(mapName, p, captureTime);
        return p;
    }

    /// <summary>
    /// 稳定获取当前位置坐标，优先使用全地图匹配，适用于不需要高效率但需要高稳定性的场景
    /// </summary>
    /// <param name="imageRegion">图像区域</param>
    /// <param name="mapName">地图名字</param>
    /// <param name="mapMatchMethod">地图匹配方式</param>
    /// <returns>当前位置坐标</returns>
    public Point2f GetPositionStable(ImageRegion imageRegion, string mapName, string mapMatchMethod)
    {
        return GetPositionStable(imageRegion, mapName, mapMatchMethod, out _);
    }

    /// <summary>稳定定位并返回同一次成功匹配的元信息，全图重试时以重试结果为准。</summary>
    /// <param name="imageRegion">图像区域</param>
    /// <param name="mapName">地图名字</param>
    /// <param name="mapMatchMethod">地图匹配方式</param>
    /// <param name="matchResult">成功匹配的元信息，失败为 null</param>
    /// <param name="allowFullSearch">SIFT 区域分类的结果全部匹配失败时，是否继续耗时数秒的全图匹配</param>
    internal Point2f GetPositionStable(ImageRegion imageRegion, string mapName, string mapMatchMethod, out MiniMapMatchResult? matchResult,
        bool allowFullSearch = true)
    {
        using var colorMat = new Mat(imageRegion.SrcMat, MapAssets.Get(imageRegion).MimiMapRect);
        var captureTime = DateTime.UtcNow;

        // 先尝试使用局部匹配
        var sceneMap = (SceneBaseMap)MapManager.GetMap(mapName, mapMatchMethod);
        var previous = GetPreviousMatch(sceneMap.Type);
        // 提高局部匹配的阈值，以解决在沙漠录制点位时，移动过远不会触发全局匹配的情况
        matchResult = MatchPosition(sceneMap, colorMat, previous, 0, allowFullSearch);

        // 如果局部匹配失败或者点位跳跃过大，再尝试全地图匹配
        if (matchResult == null ||
            (previous is { ImagePosition: { X: > 0, Y: > 0 } } && matchResult.ImagePosition.DistanceTo(previous.ImagePosition) > 150))
        {
            Reset();
            // SIFT 没有上一个点位时，首次匹配已经是全局匹配，不重复执行
            if (previous != null || sceneMap is SceneBaseMapByTemplateMatch)
            {
                matchResult = MatchPosition(sceneMap, colorMat, null, 2, allowFullSearch);
            }
        }

        var p = matchResult?.ImagePosition ?? default;
        SavePosition(matchResult, captureTime);

        PublishPosition(mapName, p, captureTime);
        return p;
    }

    /// <summary>获取可供指定地图继续使用的上一次结果。没有有效坐标，或坐标属于其他地图时返回 null。</summary>
    private MiniMapMatchResult? GetPreviousMatch(MapTypes mapType)
    {
        var previous = _previousMatch;
        return previous == null ||
               (previous.ImagePosition.X <= 0 && previous.ImagePosition.Y <= 0) ||
               (previous.MapType != null && previous.MapType != mapType)
            ? null
            : previous;
    }

    /// <summary>按地图的匹配方式定位，失败返回 null。有上一个点位时只在附近匹配。</summary>
    /// <param name="sceneMap">地图</param>
    /// <param name="colorMat">彩色小地图</param>
    /// <param name="previous">上一次成功的结果，没有时为 null</param>
    /// <param name="rank">模板匹配的置信度等级，SIFT 不使用</param>
    /// <param name="allowFullSearch">SIFT 区域分类的结果全部匹配失败时，是否全图匹配</param>
    private static MiniMapMatchResult? MatchPosition(SceneBaseMap sceneMap, Mat colorMat, MiniMapMatchResult? previous, int rank, bool allowFullSearch)
    {
        if (sceneMap is not SceneBaseMapByTemplateMatch templateMap)
        {
            return sceneMap.LocateMiniMap(colorMat, previous, allowFullSearch);
        }

        var prevPosition = previous?.ImagePosition ?? new Point2f(-1, -1);
        var position = templateMap.GetMiniMapPosition(colorMat, prevPosition.X, prevPosition.Y, rank, out var layer);
        return position == default
            ? null
            : new MiniMapMatchResult(position, layer?.Scale)
            {
                MapType = sceneMap.Type,
                LayerId = layer?.LayerId ?? string.Empty,
                LayerGroupId = layer?.LayerGroupId ?? string.Empty,
                LayerName = layer?.Name ?? string.Empty,
                Floor = layer?.Floor ?? 0
            };
    }

    /// <summary>保存成功的定位结果，供下一次在附近匹配。进出分组分层或切换楼层时记录日志。</summary>
    private void SavePosition(MiniMapMatchResult? result, DateTime captureTime)
    {
        if (result == null || captureTime <= _captureTime)
        {
            return;
        }

        if (_previousMatch is { } previous && (previous.IsGroupLayer || result.IsGroupLayer) && previous.LayerId != result.LayerId)
        {
            SceneBaseMap.Logger?.LogInformation("[SIFT] 已切换至 {Name}（group={GroupId}, floor={Floor}）",
                result.LayerName, result.LayerGroupId, result.Floor);
        }

        _previousMatch = result;
        _captureTime = captureTime;
    }

    public Point2f GetPositionStableByCache(ImageRegion imageRegion, string mapName, string mapMatchingMethod, int cacheTimeMs = 900)
    {
        var captureTime = DateTime.UtcNow;
        if (captureTime - _captureTime < TimeSpan.FromMilliseconds(cacheTimeMs) &&
            GetPreviousMatch(MapTypesExtensions.ParseFromName(mapName)) is { ImagePosition: { X: > 0, Y: > 0 } } previous)
        {
            return previous.ImagePosition;
        }

        return GetPositionStable(imageRegion, mapName, mapMatchingMethod);
    }
}

internal sealed class NavigationPositionMessage(string mapName, Point2f position, DateTime capturedAt)
    : PropertyChangedMessage<object>(typeof(Navigation), "SendCurrentPosition", new object(), position)
{
    internal string MapName { get; } = mapName;
    internal DateTime CapturedAt { get; } = capturedAt;
}
