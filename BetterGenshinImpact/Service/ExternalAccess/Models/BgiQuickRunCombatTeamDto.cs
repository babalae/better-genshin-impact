namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 战斗队伍目录中的一支队伍。
/// </summary>
public sealed class BgiQuickRunCombatTeamDto
{
    /// <summary>
    /// 战斗队伍 ID，设置队伍选择时作为 teamId 传入。
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// 队伍名称。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 游戏内的队伍名；为空时表示不切换队伍，直接使用游戏当前队伍。
    /// </summary>
    public required string PartyName { get; init; }

    /// <summary>
    /// 是否为全局默认战斗队伍。
    /// </summary>
    public bool IsDefault { get; init; }
}
