namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 快速运行条目的一套路线方案。
/// </summary>
public sealed class BgiQuickRunRouteOptionDto
{
    /// <summary>
    /// 方案稳定标识。
    /// </summary>
    public required string Key { get; init; }

    /// <summary>
    /// 方案名称。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 方案包含的路线条数。
    /// </summary>
    public int RouteCount { get; init; }

    /// <summary>
    /// 估算总数；任一路线没有写数量时为 null。
    /// </summary>
    public int? Count { get; init; }
}
