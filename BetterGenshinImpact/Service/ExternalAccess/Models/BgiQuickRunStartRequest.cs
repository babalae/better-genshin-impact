namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 提交快速运行的请求体。
/// </summary>
public sealed class BgiQuickRunStartRequest
{
    /// <summary>
    /// 要运行的条目唯一键，来自搜索结果。
    /// </summary>
    public required string ItemKey { get; init; }

    /// <summary>
    /// 没刷新的路线是否也跑。
    /// </summary>
    public bool IgnoresCooldown { get; init; }

    /// <summary>
    /// 是否跳过需要特定角色的路线。
    /// </summary>
    public bool SkipsCharacterRoutes { get; init; }

    /// <summary>
    /// 条目状态为 NeedsConfirm 时是否仍要运行；确认路线时等同页面“忽略刷新，全部再跑”。
    /// </summary>
    public bool Confirm { get; init; }
}
