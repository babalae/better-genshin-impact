using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 确定每个任务使用的战斗设置，运行准备与界面预览共用，纯函数、不读存储。
/// 取值顺序：任务自己的选择 → 计划默认（被引用时由内到外）→ 全局默认；取到哪一层就整份使用，不逐项合并。
/// </summary>
public static class PuloniaCombatTeamResolver
{
    /// <summary>节点参数中引用战斗队伍的字段名。</summary>
    public const string TeamIdField = "team_id";

    /// <summary>
    /// 解析一个战斗设置位置。参数缺失或为 null 使用默认，含 <see cref="TeamIdField"/> 为引用战斗队伍，其他对象为单独设置。
    /// </summary>
    /// <param name="value">节点参数中该位置的值。</param>
    /// <param name="planTeamId">计划默认战斗队伍；被引用计划没有设置时由调用方传入外层计划的默认。</param>
    /// <param name="teams">战斗队伍目录。</param>
    /// <returns>取值结果；引用的队伍不存在时没有战斗设置。</returns>
    /// <exception cref="JsonException">单独设置的内容格式无效。</exception>
    public static PuloniaCombatTeamResolution Resolve(JToken? value, string? planTeamId, PuloniaCombatTeamSettings teams)
    {
        // 1. 任务自己的选择
        if (value is not null && value.Type != JTokenType.Null)
        {
            if (value is not JObject combat)
                throw new JsonSerializationException("战斗设置必须是对象。");
            return GetTeamId(combat) is { } teamId
                ? FromTeam(PuloniaCombatTeamSource.Task, teamId)
                : new PuloniaCombatTeamResolution(PuloniaCombatTeamSource.Custom, null, ReadSetup(combat));
        }

        // 2. 计划默认，最后是全局默认
        return planTeamId is not null
            ? FromTeam(PuloniaCombatTeamSource.Plan, planTeamId)
            : FromTeam(PuloniaCombatTeamSource.Global, teams.DefaultTeamId);

        PuloniaCombatTeamResolution FromTeam(PuloniaCombatTeamSource source, string teamId)
        {
            var team = teams.Find(teamId);
            return new PuloniaCombatTeamResolution(source, team, team?.Setup);
        }
    }

    /// <summary>
    /// 把能力声明的全部战斗设置位置换成具体值，并返回各位置的来源文本；文本记名称而不是 ID，队伍改名或删除后历史仍可读。
    /// </summary>
    /// <param name="parameters">节点的有效参数，原地改写。</param>
    /// <param name="paths">战斗设置位置。</param>
    /// <param name="planTeamId">计划默认战斗队伍。</param>
    /// <param name="teams">战斗队伍目录。</param>
    /// <param name="address">节点运行地址，用于报错。</param>
    /// <returns>参数路径到来源文本，形如 <c>combat_team/plan/主队</c>；单独设置记为 <c>combat_team/custom</c>。</returns>
    /// <exception cref="PuloniaTaskValidationException">引用的战斗队伍不存在，或单独设置的内容无效。</exception>
    public static IReadOnlyDictionary<string, string> Expand(JObject parameters, IReadOnlyList<string> paths,
        string? planTeamId, PuloniaCombatTeamSettings teams, string address)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            PuloniaCombatTeamResolution resolution;
            try
            {
                resolution = Resolve(PuloniaParameterResolver.GetPath(parameters, path), planTeamId, teams);
            }
            catch (JsonException ex)
            {
                throw new PuloniaTaskValidationException(address + "/parameters/" + path, "战斗设置无效：" + ex.Message, ex);
            }
            if (resolution.Setup is not { } setup)
                throw new PuloniaTaskValidationException(address, resolution.Source == PuloniaCombatTeamSource.Plan
                    ? "计划默认战斗队伍已不存在，请重新选择。"
                    : "任务选择的战斗队伍已不存在，请重新选择。");
            PuloniaParameterResolver.SetPath(parameters, path, ToParameter(setup));
            sources[path] = "combat_team/" + resolution.Source.ToString().ToLowerInvariant()
                            + (resolution.Team is { } team ? "/" + team.Name : string.Empty);
        }
        return sources;
    }

    /// <summary>
    /// 地图追踪和 JS 的共享设置选择“使用战斗队伍”时，把队伍名、策略和打法换成该队伍的具体值；其他来源不改动参数。
    /// 角色位、切换方式、战斗超时和拾取等不属于战斗队伍，仍使用共享设置。
    /// </summary>
    /// <param name="parameters">节点的有效参数，原地改写。</param>
    /// <param name="planTeamId">计划默认战斗队伍。</param>
    /// <param name="teams">战斗队伍目录。</param>
    /// <param name="address">节点运行地址，用于报错。</param>
    /// <returns>来源文本，形如 <c>combat_team/shared/主队</c>；没有使用战斗队伍时为 null。</returns>
    /// <exception cref="PuloniaTaskValidationException">选择的战斗队伍不存在。</exception>
    public static string? ExpandHostSettings(JObject parameters, string? planTeamId, PuloniaCombatTeamSettings teams, string address)
    {
        if (!UsesHostTeam(parameters))
            return null;
        var resolution = ResolveHostTeam(parameters.Value<string?>(PuloniaTaskCommonSettings.PartyTeamIdParameter), planTeamId, teams);
        if (resolution.Setup is not { } setup)
            throw new PuloniaTaskValidationException(address, resolution.Source == PuloniaCombatTeamSource.Plan
                ? "计划默认战斗队伍已不存在，请重新选择。"
                : "共享设置选择的战斗队伍已不存在，请重新选择。");
        foreach (var property in ToSharedSettings(setup).Properties())
            PuloniaParameterResolver.SetPath(parameters, PuloniaSettingCatalog.Get(property.Name).ParameterPath, property.Value);
        return "combat_team/" + resolution.Source.ToString().ToLowerInvariant() + "/" + resolution.Team!.Name;
    }

    /// <summary>有效参数是否让地图追踪或 JS 使用战斗队伍。</summary>
    /// <param name="parameters">节点的有效参数。</param>
    public static bool UsesHostTeam(JObject parameters)
        => parameters[PuloniaTaskCommonSettings.PartySourceParameter] is JValue { Value: PuloniaTaskCommonSettings.TeamPartySource };

    /// <summary>取得共享设置“战斗队伍”一项对应的队伍：指定的队伍，其次计划默认、全局默认。</summary>
    /// <param name="teamId">设置项的值；空字符串或 null 表示使用默认。</param>
    /// <param name="planTeamId">计划默认战斗队伍。</param>
    /// <param name="teams">战斗队伍目录。</param>
    /// <returns>取值结果；队伍不存在时没有战斗设置。</returns>
    public static PuloniaCombatTeamResolution ResolveHostTeam(string? teamId, string? planTeamId, PuloniaCombatTeamSettings teams)
    {
        if (string.IsNullOrEmpty(teamId))
            return Resolve(null, planTeamId, teams);
        var team = teams.Find(teamId);
        return new PuloniaCombatTeamResolution(PuloniaCombatTeamSource.Shared, team, team?.Setup);
    }

    /// <summary>战斗设置到共享设置项的对应关系；选择“使用战斗队伍”后这些项由战斗队伍决定。</summary>
    /// <param name="setup">战斗设置。</param>
    /// <returns>设置项 ID 到值。</returns>
    public static JObject ToSharedSettings(CombatSetup setup) => new()
    {
        ["party.party_name"] = setup.PartyName,
        ["fight.strategy_name"] = setup.Strategy,
        ["fight.action_scheduler_by_cd"] = setup.ActionSchedulerByCd,
        ["fight.guardian_avatar"] = setup.GuardianAvatar,
        ["fight.guardian_combat_skip"] = setup.GuardianCombatSkip,
        ["fight.burst_enabled"] = setup.GuardianBurstEnabled,
        ["fight.guardian_avatar_hold"] = setup.GuardianAvatarHold
    };

    /// <summary>建立引用战斗队伍的节点参数值。</summary>
    /// <param name="teamId">战斗队伍 ID。</param>
    /// <returns>参数值。</returns>
    public static JObject CreateReference(string teamId) => new() { [TeamIdField] = teamId };

    /// <summary>把战斗设置转换为节点参数值，即“单独设置”。</summary>
    /// <param name="setup">战斗设置。</param>
    /// <returns>参数值。</returns>
    public static JObject ToParameter(CombatSetup setup) => PuloniaTaskJson.Read<JObject>(PuloniaTaskJson.Write(setup));

    /// <summary>计划的默认队伍或任何节点（包括禁用节点）是否使用了指定战斗队伍。</summary>
    /// <param name="plan">计划。</param>
    /// <param name="teamId">战斗队伍 ID。</param>
    /// <returns>使用时返回 true。</returns>
    public static bool UsesTeam(PuloniaTaskPlan plan, string teamId)
        => plan.CombatTeamId == teamId || UsesTeam(plan.RootTask, teamId);

    /// <summary>共享设置（节点自身或设置方案的设置项）是否引用了指定战斗队伍。</summary>
    /// <param name="settings">设置项 ID 到值。</param>
    /// <param name="teamId">战斗队伍 ID。</param>
    public static bool UsesTeam(JObject settings, string teamId)
        => settings[PuloniaSettingCatalog.PartyTeamKey] is JValue { Value: string value } && value == teamId;

    /// <summary>逐节点查找引用；队伍 ID 全局唯一，按字段名和值匹配即可覆盖体力计划的嵌套参数。</summary>
    private static bool UsesTeam(PuloniaTask task, string teamId)
        => UsesTeam(task.Settings, teamId)
           || task.Parameters.Descendants().OfType<JProperty>()
               .Any(property => property.Name == TeamIdField && property.Value.Type == JTokenType.String
                                                             && property.Value.Value<string>() == teamId)
           || task.Children.Any(child => UsesTeam(child, teamId));

    /// <summary>读取引用的队伍 ID；没有引用时为 null。</summary>
    private static string? GetTeamId(JObject combat)
        => combat[TeamIdField] is JValue { Value: string { Length: > 0 } teamId } ? teamId : null;

    /// <summary>读取单独设置的内容；值为 null 的字段使用默认值。</summary>
    private static CombatSetup ReadSetup(JObject combat)
    {
        var values = new JObject(combat.Properties().Where(property =>
            property.Name != TeamIdField && property.Value.Type != JTokenType.Null));
        return PuloniaTaskJson.Read<CombatSetup>(values.ToString(Formatting.None));
    }
}
