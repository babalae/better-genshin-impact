using System.Windows;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.Core.Mask;

/// <summary>
/// 地图视口及其所属地图。两者放在一起更新，避免把一张地图的点位画到另一张地图上
/// </summary>
/// <param name="MapType">所属地图</param>
/// <param name="Rect">视口，使用该地图的底图坐标（提瓦特为 2048 级，其他地图为 1024 级），空矩形表示不显示</param>
public readonly record struct MaskMapViewport(MapTypes MapType, Rect Rect)
{
    /// <summary>
    /// 是否有可显示的范围。没有定位结果时为 false，此时 <see cref="MapType"/> 没有意义
    /// </summary>
    public bool HasArea => Rect is { Width: > 0, Height: > 0 };
}
