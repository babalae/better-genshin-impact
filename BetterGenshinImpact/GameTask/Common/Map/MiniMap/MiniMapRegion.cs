using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

/// <summary>
/// 分类模型的一个类别对应的搜索范围。
/// 有分层时匹配这些分层，有地表格号时匹配这些格子，两者都没有时匹配整张底图
/// </summary>
/// <param name="ClassKey">类别名。</param>
/// <param name="MapType">所属地图。</param>
/// <param name="SurfaceCells">地表特征块格号，等于行 × 列数 + 列。</param>
/// <param name="GroupLayers">分组分层的组 ID 和楼层，已展开合并类的全部成员。</param>
internal sealed record MiniMapRegion(
    string ClassKey,
    MapTypes MapType,
    IReadOnlyList<int> SurfaceCells,
    IReadOnlyList<(string LayerGroupId, int Floor)> GroupLayers);
