using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.Model.MaskMap;

/// <summary>
/// 网页地图坐标换算为游戏坐标。每个数据源的每张地图各有一组参数，标定方法见 Docs/design/map-mask-scenes.md 第 4 节
/// </summary>
public static class GameWebMapCoordinateConverter
{
    /// <summary>
    /// 米游社与 HoYoLAB 的换算参数，两个站点的坐标一致
    /// </summary>
    private static readonly IReadOnlyDictionary<MapTypes, WebMapTransform> MysTransforms = new Dictionary<MapTypes, WebMapTransform>
    {
        [MapTypes.Teyvat] = new(1, -749.75, 2322),
        [MapTypes.Enkanomiya] = new(1, 199, 269),
        [MapTypes.TheChasm] = new(1, 544, 604),
        [MapTypes.SeaOfBygoneEras] = new(1, 4000, 1444),
        [MapTypes.AncientSacredMountain] = new(1, -152, 225),
        [MapTypes.TempleOfSpace] = new(1.05305, 416, 166.15),
        [MapTypes.MoonCanon] = new(1.7417, 6920.8, -614.6)
    };

    /// <summary>
    /// 空荧酒馆的换算参数
    /// </summary>
    private static readonly IReadOnlyDictionary<MapTypes, WebMapTransform> KongyingTavernTransforms = new Dictionary<MapTypes, WebMapTransform>
    {
        [MapTypes.Teyvat] = new(0.75, 396.125, -619.9375),
        [MapTypes.Enkanomiya] = new(0.25, 1157, 478),
        [MapTypes.TheChasm] = new(0.25, 1155, 478),
        [MapTypes.SeaOfBygoneEras] = new(0.5, 3341, -654.5),
        [MapTypes.AncientSacredMountain] = new(0.5, 264, -1092),
        [MapTypes.TempleOfSpace] = new(0.5067, 64.7, -1530.5),
        [MapTypes.MoonCanon] = new(1, 7697, -2188)
    };

    /// <summary>
    /// 米游社、HoYoLAB 坐标换算为游戏坐标
    /// </summary>
    public static (double x, double y) MysWebToGame(MapTypes mapType, double webX, double webY)
    {
        return MysTransforms[mapType].ToGame(webX, webY);
    }

    /// <summary>
    /// 空荧酒馆坐标换算为游戏坐标
    /// </summary>
    public static (double x, double y) KongyingTavernToGame(MapTypes mapType, double webX, double webY)
    {
        return KongyingTavernTransforms[mapType].ToGame(webX, webY);
    }

    /// <summary>
    /// 一张网页地图的换算参数：游戏坐标 = 偏移 - 比例 × 网页坐标
    /// </summary>
    /// <param name="Scale">每个网页坐标单位对应的游戏单位数</param>
    /// <param name="OffsetX">X 偏移，即网页原点的游戏坐标</param>
    /// <param name="OffsetY">Y 偏移，即网页原点的游戏坐标</param>
    private readonly record struct WebMapTransform(double Scale, double OffsetX, double OffsetY)
    {
        /// <summary>换算为游戏坐标</summary>
        public (double x, double y) ToGame(double webX, double webY) => (OffsetX - webX * Scale, OffsetY - webY * Scale);
    }
}
