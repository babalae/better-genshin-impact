using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

/// <summary>minimap_routes.json 的内容，由 bettergi-ops 的 map-classifier 导出，与分类模型成对更新。</summary>
internal sealed class MiniMapRoutes
{
    /// <summary>类别名，顺序与模型输出一致。</summary>
    public List<string> Classes { get; set; } = [];

    /// <summary>类别名到地图范围的映射。</summary>
    public Dictionary<string, MiniMapRoute> Routes { get; set; } = [];

    /// <summary>地表类的特征块格号。</summary>
    public MiniMapSurfaceGrid SurfaceGrid { get; set; } = new();
}

/// <summary>一个类别的映射。</summary>
internal sealed class MiniMapRoute
{
    /// <summary>类别包含的成员，合并类有多个。</summary>
    public List<MiniMapRouteMember> Members { get; set; } = [];
}

/// <summary>类别成员。地表成员只有区域 ID，范围从 <see cref="MiniMapSurfaceGrid"/> 取。</summary>
internal sealed class MiniMapRouteMember
{
    /// <summary>所属地图，地表成员为空。</summary>
    public string? MapType { get; set; }

    /// <summary>分层组 ID，非分层成员为空。</summary>
    public string? GroupId { get; set; }

    /// <summary>分层组内的楼层。</summary>
    public List<MiniMapRouteFloor> Floors { get; set; } = [];
}

/// <summary>分层组内的一个楼层。</summary>
internal sealed class MiniMapRouteFloor
{
    /// <summary>楼层，地下为负数。</summary>
    public int Floor { get; set; }
}

/// <summary>地表类覆盖的特征块，划分方式必须与地图的 SplitRow、SplitCol 一致。</summary>
internal sealed class MiniMapSurfaceGrid
{
    /// <summary>所属地图。</summary>
    public string MapType { get; set; } = string.Empty;

    /// <summary>底图宽度，像素。</summary>
    public int MapWidth { get; set; }

    /// <summary>底图高度，像素。</summary>
    public int MapHeight { get; set; }

    /// <summary>行数。</summary>
    public int Rows { get; set; }

    /// <summary>列数。</summary>
    public int Cols { get; set; }

    /// <summary>类别名到格号的映射。</summary>
    public Dictionary<string, int[]> Cells { get; set; } = [];
}
