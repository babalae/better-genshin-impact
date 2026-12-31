using System.Collections.Generic;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>队伍的来源。</summary>
public enum QuickRunTeamMode
{
    /// <summary>使用一支战斗队伍。</summary>
    Team,

    /// <summary>使用游戏里当前的队伍，不切换。</summary>
    Current,

    /// <summary>按地图追踪的条件配置换队，只用于路线。</summary>
    Condition
}

/// <summary>一次队伍选择。“用当前队伍”也是明确的选择，与没有选过不同。</summary>
/// <param name="Mode">队伍来源。</param>
/// <param name="TeamId">战斗队伍 ID；<see cref="QuickRunTeamMode.Team"/> 时为 null 表示使用默认战斗队伍。</param>
public sealed record QuickRunTeamChoice(QuickRunTeamMode Mode, string? TeamId = null)
{
    /// <summary>默认战斗队伍。</summary>
    public static QuickRunTeamChoice Default { get; } = new(QuickRunTeamMode.Team);
}

/// <summary>
/// 各用途使用的队伍。“打秘境和首领”就是全局默认战斗队伍，保存在战斗队伍目录，这里只记录是否确认过。
/// </summary>
public sealed class QuickRunTeamSettings
{
    /// <summary>“打秘境和首领”是否已经确认；默认战斗队伍填过游戏内队伍名时不需要确认。</summary>
    public bool IsCombatConfirmed { get; set; }

    /// <summary>采集路线使用的队伍；没有选过时为 null。</summary>
    public QuickRunTeamChoice? Collect { get; set; }

    /// <summary>途中要战斗的路线使用的队伍；为 null 时跟随“打秘境和首领”。</summary>
    public QuickRunTeamChoice? RouteCombat { get; set; }

    /// <summary>需要特定角色的路线使用的队伍，以单项要求索引；没有选过的不在其中。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<QuickRunNeeds, QuickRunTeamChoice> Characters { get; set; } = [];
}
