using System.Text.Json;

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

    /// <summary>
    /// 临时使用的路线方案 Key，来自搜索结果的 routeOptions；留空时按已保存的设置选择。只对路线有效，不保存。
    /// </summary>
    public string? RouteOption { get; init; }

    /// <summary>
    /// 临时使用的队伍，只对路线以及秘境和首领有效，不保存；留空时按已保存的设置取队伍。
    /// </summary>
    public BgiQuickRunTeamChoiceDto? Team { get; init; }

    /// <summary>
    /// 临时覆盖的参数，与条目已保存的参数同结构：秘境和首领为任务参数，脚本为脚本设置；合并后只对本次运行生效，不保存。
    /// </summary>
    public JsonElement? Parameters { get; init; }
}
