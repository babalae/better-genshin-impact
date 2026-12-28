namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 一类用途当前实际使用的队伍。
/// </summary>
public sealed class BgiQuickRunTeamStateDto
{
    /// <summary>
    /// 队伍来源：Team、Current 或 Condition；没有选择或不能使用时为 null。
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>
    /// 使用的战斗队伍 ID；只有来源为 Team 时有值。
    /// </summary>
    public string? TeamId { get; init; }

    /// <summary>
    /// 状态说明，例如“采集队”“当前队伍”“还没选”。
    /// </summary>
    public required string Text { get; init; }
}
