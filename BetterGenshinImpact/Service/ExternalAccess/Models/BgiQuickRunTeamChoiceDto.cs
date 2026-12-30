namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 提交快速运行时临时使用的队伍选择。
/// </summary>
public sealed class BgiQuickRunTeamChoiceDto
{
    /// <summary>
    /// 队伍来源：Team（使用 teamId 指定的战斗队伍）、Current（用当前队伍不切换）或 Condition（按地图追踪条件配置换队，仅路线且条件配置里有换队规则时可用）。
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>
    /// 战斗队伍 ID，来自 get_quick_run_teams；Mode 为 Team 时可省略，省略时使用默认战斗队伍。
    /// </summary>
    public string? TeamId { get; init; }
}
