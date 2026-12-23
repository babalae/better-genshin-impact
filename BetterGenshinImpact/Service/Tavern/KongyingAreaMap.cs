using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.Service.Tavern;

/// <summary>
/// 空荧酒馆的地区与地图对照。地区 ID 来自酒馆接口 api/area/get/list
/// </summary>
internal static class KongyingAreaMap
{
    /// <summary>
    /// 使用独立坐标系的地区
    /// </summary>
    private static readonly IReadOnlyDictionary<long, MapTypes> IndependentAreas = new Dictionary<long, MapTypes>
    {
        [4] = MapTypes.TheChasm,
        [15] = MapTypes.Enkanomiya,
        [32] = MapTypes.SeaOfBygoneEras,
        [48] = MapTypes.AncientSacredMountain,
        [55] = MapTypes.TempleOfSpace,
        [56] = MapTypes.MoonCanon
    };

    /// <summary>
    /// 不显示的地区：7、25、42 是父级分组；8、10 金苹果群岛，16 三界路飨祭，26 琉形蜃境，43 希穆兰卡没有底图或是限时活动
    /// </summary>
    private static readonly IReadOnlySet<long> ExcludedAreaIds = new HashSet<long> { 7, 25, 42, 8, 10, 16, 26, 43 };

    /// <summary>
    /// 返回地区所属的地图，不显示的地区返回 null。
    /// 未登记的地区按提瓦特处理，游戏新增独立地图时需要在这里登记
    /// </summary>
    /// <param name="areaId">地区 ID，为 null 时按提瓦特处理</param>
    public static MapTypes? GetMapType(long? areaId)
    {
        if (areaId is not { } id)
        {
            return MapTypes.Teyvat;
        }

        if (ExcludedAreaIds.Contains(id))
        {
            return null;
        }

        return IndependentAreas.TryGetValue(id, out var mapType) ? mapType : MapTypes.Teyvat;
    }
}
