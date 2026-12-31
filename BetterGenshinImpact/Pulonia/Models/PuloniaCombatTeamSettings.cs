using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 一个账号的战斗队伍目录，保存为 <c>User/Pulonia/accounts/&lt;账号 ID&gt;/teams.json</c>。
/// 目录至少有一支队伍，并且始终有且只有一支是全局默认。
/// </summary>
public sealed class PuloniaCombatTeamSettings
{
    /// <summary>当前支持的目录格式版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>目录格式版本，缺失或不同时拒绝读取。</summary>
    [JsonProperty("schema_version", Required = Required.Always)]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>耐久保存的修订号，用于拒绝旧编辑副本覆盖。</summary>
    public long Revision { get; set; }

    /// <summary>全局默认战斗队伍的 ID；任务和计划都没有选择队伍时使用。</summary>
    public string DefaultTeamId { get; set; } = string.Empty;

    /// <summary>战斗队伍，列表顺序就是界面显示顺序。</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<PuloniaCombatTeam> Teams { get; set; } = [];

    /// <summary>全局默认战斗队伍；已通过校验的目录一定存在。</summary>
    [JsonIgnore]
    public PuloniaCombatTeam DefaultTeam => Find(DefaultTeamId)
                                            ?? throw new InvalidOperationException("战斗队伍目录没有有效的默认队伍。");

    /// <summary>按 ID 查找战斗队伍。</summary>
    /// <param name="teamId">战斗队伍 ID。</param>
    /// <returns>战斗队伍；不存在时为 null。</returns>
    public PuloniaCombatTeam? Find(string? teamId) => Teams.FirstOrDefault(team => team.Id == teamId);

    /// <summary>建立首次使用时的目录：只含“默认队伍”，它使用当前队伍并自动选择策略。</summary>
    /// <returns>修订号为 0 的新目录。</returns>
    public static PuloniaCombatTeamSettings CreateInitial()
    {
        var team = new PuloniaCombatTeam { Name = PuloniaCombatTeam.InitialName };
        return new PuloniaCombatTeamSettings { DefaultTeamId = team.Id, Teams = [team] };
    }
}
