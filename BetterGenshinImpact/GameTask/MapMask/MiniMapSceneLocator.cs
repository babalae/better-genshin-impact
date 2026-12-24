using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 识别角色所在的地图，并在该地图内定位小地图。
/// 不参考大地图界面识别到的地图，因为玩家可以在大地图中查看别的地图。只在小地图后台线程上使用，不支持并发
/// </summary>
internal sealed class MiniMapSceneLocator
{
    /// <summary>按分类结果尝试的地图数。</summary>
    private const int CandidateCount = 2;

    /// <summary>小地图定位，保存上一次的点位和楼层，换地图时自动丢弃。</summary>
    private readonly NavigationInstance _navigation = new();

    /// <summary>上一帧定位成功的地图，失败后为 null。</summary>
    private MapTypes? _currentMap;

    /// <summary>识别地图并定位，全部候选地图都失败时返回 null。</summary>
    /// <param name="imageRegion">主界面截图。</param>
    /// <param name="mapMatchingMethod">用户设置的地图匹配方式。</param>
    public (MapTypes MapType, MiniMapMatchResult Match)? Locate(ImageRegion imageRegion, string mapMatchingMethod)
    {
        // 已知所在地图时只在该地图内定位，绝大多数帧到此为止
        var lastMap = _currentMap;
        if (lastMap is { } current && LocateIn(current) is { } match)
        {
            return (current, match);
        }

        // 不知道在哪张地图，或传送到了别的地图：按可能性依次尝试
        _currentMap = null;
        using var miniMap = new Mat(imageRegion.SrcMat, MapAssets.Get(imageRegion).MimiMapRect);
        foreach (var mapType in GetCandidates(miniMap).Where(type => type != lastMap))
        {
            if (LocateIn(mapType) is { } candidateMatch)
            {
                _currentMap = mapType;
                return (mapType, candidateMatch);
            }
        }

        return null;

        // 遮罩会持续收到新帧，分类的分区都匹配失败时等下一帧，不做耗时数秒的全图匹配
        MiniMapMatchResult? LocateIn(MapTypes mapType)
        {
            _navigation.GetPositionStable(imageRegion, mapType.ToString(), mapMatchingMethod, out var result, allowFullSearch: false);
            return result;
        }
    }

    /// <summary>
    /// 返回候选地图。分类只看小地图内容，可能把提瓦特认成其他地图，因此最后总会再试提瓦特；
    /// 分类资源缺失时也只剩提瓦特
    /// </summary>
    /// <param name="miniMap">小地图外接正方形，BGR 三通道。</param>
    internal static IEnumerable<MapTypes> GetCandidates(Mat miniMap)
    {
        var classified = MiniMapRegionClassifier.Shared?.ClassifyMaps(miniMap, CandidateCount) ?? [];
        return classified.Append(MapTypes.Teyvat).Distinct();
    }
}
