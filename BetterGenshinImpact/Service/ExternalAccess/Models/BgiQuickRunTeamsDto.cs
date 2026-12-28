using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 快速运行各用途当前的队伍选择与可选队伍。
/// </summary>
public sealed class BgiQuickRunTeamsDto
{
    /// <summary>
    /// 地图追踪的条件配置里是否有换队规则；只有这时才能选择按条件换队。
    /// </summary>
    public bool HasPartyConditions { get; init; }

    /// <summary>
    /// 全局默认战斗队伍 ID。
    /// </summary>
    public required string DefaultTeamId { get; init; }

    /// <summary>
    /// 可选的全部战斗队伍。
    /// </summary>
    public IReadOnlyList<BgiQuickRunCombatTeamDto> Teams { get; init; } = [];

    /// <summary>
    /// “打秘境和首领”是否已经选好队伍。
    /// </summary>
    public bool IsCombatReady { get; init; }

    /// <summary>
    /// “打秘境和首领”当前使用的队伍。
    /// </summary>
    public required BgiQuickRunTeamStateDto Combat { get; init; }

    /// <summary>
    /// 途中要战斗的路线当前使用的队伍。
    /// </summary>
    public required BgiQuickRunTeamStateDto RouteCombat { get; init; }

    /// <summary>
    /// 采集路线当前使用的队伍。
    /// </summary>
    public required BgiQuickRunTeamStateDto Collect { get; init; }

    /// <summary>
    /// 各种特定角色要求当前使用的队伍。
    /// </summary>
    public IReadOnlyList<BgiQuickRunCharacterTeamDto> Characters { get; init; } = [];
}
