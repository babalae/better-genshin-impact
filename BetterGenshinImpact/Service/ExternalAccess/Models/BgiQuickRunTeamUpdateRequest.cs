namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 修改快速运行某一用途队伍选择的请求体。
/// </summary>
public sealed class BgiQuickRunTeamUpdateRequest
{
    /// <summary>
    /// 用途：Combat（打秘境和首领）、RouteCombat（打怪路线）、Collect（采集）或 Characters（需要特定角色的路线）。
    /// </summary>
    public required string Purpose { get; init; }

    /// <summary>
    /// 特定角色要求，例如 Nahida；Purpose 为 Characters 时必填。
    /// </summary>
    public string? Character { get; init; }

    /// <summary>
    /// 队伍来源：Team（使用 teamId 指定的战斗队伍）、Current（用当前队伍不切换）或 Condition（按地图追踪条件配置换队，仅路线用途）；留空表示清除选择。
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>
    /// 战斗队伍 ID，Mode 为 Team 时使用；Combat 留空时使用默认战斗队伍。
    /// </summary>
    public string? TeamId { get; init; }

    /// <summary>
    /// 游戏内队伍名；填写时自动登记为战斗队伍并使用它，不能与其他来源混用。
    /// </summary>
    public string? PartyName { get; init; }
}
