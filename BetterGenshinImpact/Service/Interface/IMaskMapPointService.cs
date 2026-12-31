using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.Model.MaskMap;

namespace BetterGenshinImpact.Service.Interface;

public interface IMaskMapPointService
{
    /// <summary>
    /// 查询点位类型树。所有地图共用一份，因此勾选可以跨地图使用。请求失败时抛出异常。
    /// </summary>
    Task<IReadOnlyList<MaskMapPointLabel>> GetLabelCategoriesAsync(CancellationToken ct = default);

    /// <summary>
    /// 查询指定地图上各类型的点位数，键为类型 ID。合并项的点位数是其全部 LabelIds 之和
    /// </summary>
    Task<IReadOnlyDictionary<string, int>> GetPointCountsAsync(MapTypes mapType, CancellationToken ct = default);

    /// <summary>
    /// 查询指定地图上已勾选类型的点位。成功但无匹配项时返回空列表，请求失败时抛出异常。
    /// </summary>
    Task<MaskMapPointsResult> GetPointsAsync(MapTypes mapType, IReadOnlyList<MaskMapPointLabel> selectedItems, CancellationToken ct = default);

    Task<MaskMapPointInfo> GetPointInfoAsync(MaskMapPoint point, CancellationToken ct = default);
}
