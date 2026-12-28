namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 一种特定角色要求及其当前使用的队伍。
/// </summary>
public sealed class BgiQuickRunCharacterTeamDto
{
    /// <summary>
    /// 角色要求标识，例如 Nahida、Mining、Hydro；设置时作为 character 传入。
    /// </summary>
    public required string Need { get; init; }

    /// <summary>
    /// 角色要求的中文说明，例如“纳西妲”“能挖矿的角色”。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 这种角色要求当前使用的队伍。
    /// </summary>
    public required BgiQuickRunTeamStateDto Team { get; init; }
}
