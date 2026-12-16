using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

/// <summary>
/// 同一次成功的小地图定位结果，SIFT 和模板匹配共用。
/// 除坐标外同时保存命中的层，供导航实例在下一帧筛选候选层
/// </summary>
/// <param name="ImagePosition">定位中心在场景原生图像上的坐标。</param>
/// <param name="LayerScale">每游戏单位对应的层图像素数。没有层比例的匹配返回 null。</param>
internal sealed record MiniMapMatchResult(Point2f ImagePosition, float? LayerScale)
{
    /// <summary>所属地图，用于防止跨地图复用坐标。外部只提供坐标时为 null。</summary>
    public MapTypes? MapType { get; init; }

    /// <summary>命中层的稳定标识，未知时为空。</summary>
    public string LayerId { get; init; } = string.Empty;

    /// <summary>命中层所属分组的标识，未知时为空。</summary>
    public string LayerGroupId { get; init; } = string.Empty;

    /// <summary>命中层用于日志显示的名称，未知时为空。</summary>
    public string LayerName { get; init; } = string.Empty;

    /// <summary>命中层的楼层。同组楼层共用背景，SIFT 命中的楼层只作为下一帧的搜索提示，不保证准确。</summary>
    public int Floor { get; init; }

    /// <summary>是否命中了由分组分层清单创建的层。</summary>
    public bool IsGroupLayer { get; init; }
}
