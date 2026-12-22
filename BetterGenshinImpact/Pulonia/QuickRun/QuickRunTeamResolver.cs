using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>还没有选过队伍的用途。</summary>
public enum QuickRunTeamGap
{
    /// <summary>不缺。</summary>
    None,

    /// <summary>打秘境和首领。</summary>
    Combat,

    /// <summary>采集。</summary>
    Collect,

    /// <summary>需要特定角色。</summary>
    Characters
}

/// <summary>取队伍的结果。</summary>
/// <param name="Choice">使用的队伍；缺少选择时为 null。</param>
/// <param name="Gap">缺少哪个用途的选择。</param>
/// <param name="MissingCharacters">缺少队伍的角色要求；只在缺少特定角色时有内容。</param>
public sealed record QuickRunTeamResolution(QuickRunTeamChoice? Choice, QuickRunTeamGap Gap = QuickRunTeamGap.None,
    QuickRunNeeds MissingCharacters = QuickRunNeeds.None);

/// <summary>
/// 按用途取队伍，并判断还缺哪一项。只做计算，不读写文件，也不弹界面。
/// </summary>
/// <param name="settings">各用途的队伍。</param>
/// <param name="teams">战斗队伍目录。</param>
/// <param name="hasPartyConditions">地图追踪的条件配置里是否有换队规则；有时“采集”默认沿用它。</param>
public sealed class QuickRunTeamResolver(QuickRunTeamSettings settings, PuloniaCombatTeamSettings teams, bool hasPartyConditions)
{
    /// <summary>
    /// “打秘境和首领”是否已经选好：确认过，或默认战斗队伍填了游戏内队伍名。
    /// 程序无法区分“选了当前队伍”和“从来没设置过”，所以前者需要单独记录。
    /// </summary>
    public bool IsCombatReady => settings.IsCombatConfirmed || teams.DefaultTeam.Setup.PartyName.Length > 0;

    /// <summary>采集实际使用的队伍；还没有选过时为 null。</summary>
    public QuickRunTeamChoice? Collect => Validate(settings.Collect)
                                          ?? (hasPartyConditions ? new QuickRunTeamChoice(QuickRunTeamMode.Condition) : null);

    /// <summary>途中要战斗的路线实际使用的队伍；默认跟随“打秘境和首领”，它还没有选好时为 null。</summary>
    public QuickRunTeamChoice? RouteCombat => Validate(settings.RouteCombat) ?? (IsCombatReady ? QuickRunTeamChoice.Default : null);

    /// <summary>某个特定角色要求实际使用的队伍；没有选过时为 null。</summary>
    /// <param name="need">单项角色要求。</param>
    /// <returns>队伍选择。</returns>
    public QuickRunTeamChoice? GetCharacter(QuickRunNeeds need) => Validate(settings.Characters.GetValueOrDefault(need));

    /// <summary>秘境和首领：条目自己指定过战斗设置就用它，否则用默认战斗队伍。</summary>
    /// <param name="hasOwnCombat">条目是否自己指定了战斗设置。</param>
    /// <returns>取队伍的结果。</returns>
    public QuickRunTeamResolution ResolveCombat(bool hasOwnCombat)
        => hasOwnCombat || IsCombatReady
            ? new QuickRunTeamResolution(QuickRunTeamChoice.Default)
            : new QuickRunTeamResolution(null, QuickRunTeamGap.Combat);

    /// <summary>
    /// 路线：依次取条目自己选的、特定角色的、途中要战斗的和采集的队伍。一次运行只用一支队伍，
    /// 同时需要几种角色时，只有它们都指定了同一支队伍才能直接使用，否则需要用户为这一条选一支。
    /// </summary>
    /// <param name="ownChoice">条目自己选择的队伍。</param>
    /// <param name="needs">要跑的路线对队伍的要求。</param>
    /// <returns>取队伍的结果。</returns>
    public QuickRunTeamResolution ResolveRoute(QuickRunTeamChoice? ownChoice, QuickRunNeeds needs)
    {
        // 1. 这一条目单独选的：即使路线需要特定角色也不再询问，是否真的带了由进入游戏后的检查判断
        if (Validate(ownChoice) is { } own)
            return new QuickRunTeamResolution(own);

        // 2. 需要特定角色
        var characters = needs.GetCharacters();
        if (characters.Count > 0)
        {
            var choices = characters.Select(GetCharacter).Distinct().ToArray();
            return choices is [{ } shared]
                ? new QuickRunTeamResolution(shared)
                : new QuickRunTeamResolution(null, QuickRunTeamGap.Characters,
                    characters.Aggregate(QuickRunNeeds.None, (all, need) => all | need));
        }

        // 3. 途中要战斗
        if (needs.HasFlag(QuickRunNeeds.Fight))
            return RouteCombat is { } combat
                ? new QuickRunTeamResolution(combat)
                : new QuickRunTeamResolution(null, QuickRunTeamGap.Combat);

        // 4. 采集
        return Collect is { } collect
            ? new QuickRunTeamResolution(collect)
            : new QuickRunTeamResolution(null, QuickRunTeamGap.Collect);
    }

    /// <summary>说明一个选择，例如“采集队”“当前队伍”。</summary>
    /// <param name="choice">队伍选择。</param>
    /// <returns>界面文字。</returns>
    public string Describe(QuickRunTeamChoice choice) => choice.Mode switch
    {
        QuickRunTeamMode.Current => "当前队伍",
        QuickRunTeamMode.Condition => "按地图追踪条件配置",
        _ => Describe(choice.TeamId is null ? teams.DefaultTeam : teams.Find(choice.TeamId) ?? teams.DefaultTeam)
    };

    /// <summary>说明一支战斗队伍；没有填写游戏内队伍名的队伍不会切换，写明实际使用当前队伍。</summary>
    /// <param name="team">战斗队伍。</param>
    /// <returns>界面文字。</returns>
    public static string Describe(PuloniaCombatTeam team)
        => team.Setup.PartyName.Length == 0 ? $"{team.Name}（当前队伍）" : team.Name;

    /// <summary>选择的战斗队伍已被删除时视为没有选过，下次运行时重新询问。</summary>
    private QuickRunTeamChoice? Validate(QuickRunTeamChoice? choice)
        => choice is { Mode: QuickRunTeamMode.Team, TeamId: { } teamId } && teams.Find(teamId) is null ? null : choice;
}
