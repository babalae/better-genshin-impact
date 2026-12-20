using System;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>在战斗队伍目录的草稿上登记游戏内队伍和默认队伍；不读写文件，由调用方保存。</summary>
public static class QuickRunTeamEditor
{
    /// <summary>检查用户填写的游戏内队伍名；队伍名靠文字识别匹配，太短或含空格时容易认错。</summary>
    /// <param name="partyName">队伍名。</param>
    /// <returns>问题说明；可以使用时为 null。</returns>
    public static string? Validate(string partyName) => partyName.Trim() switch
    {
        "" => "请填写游戏内的队伍名。",
        { Length: < 2 } => "队伍名至少两个字，否则容易认错。请先在游戏里改名。",
        var name when name.Any(char.IsWhiteSpace) => "队伍名不能包含空格，请先在游戏里改名。",
        _ => null
    };

    /// <summary>取得切换到指定游戏内队伍的战斗队伍；已经登记过的直接使用，否则新增一支。</summary>
    /// <param name="teams">战斗队伍目录草稿。</param>
    /// <param name="partyName">游戏内队伍名。</param>
    /// <param name="template">新增时沿用的战斗策略和打法；为空时使用默认值，按队伍自动选择策略。</param>
    /// <returns>战斗队伍。</returns>
    public static PuloniaCombatTeam GetOrAddParty(PuloniaCombatTeamSettings teams, string partyName, CombatSetup? template = null)
    {
        partyName = partyName.Trim();
        if (teams.Teams.FirstOrDefault(team => team.Setup.PartyName == partyName) is { } existing) return existing;
        // 名称在目录内不能重复；已有同名但切换到别处的队伍时加上后缀
        var name = partyName;
        for (var suffix = 2; teams.Teams.Any(team => team.Name == name); suffix++) name = $"{partyName} {suffix}";
        var added = new PuloniaCombatTeam { Name = name, Setup = (template ?? new CombatSetup()) with { PartyName = partyName } };
        teams.Teams.Add(added);
        return added;
    }

    /// <summary>把“打秘境和首领”的选择写为全局默认战斗队伍。</summary>
    /// <param name="teams">战斗队伍目录草稿。</param>
    /// <param name="choice">选择的队伍；使用当前队伍时选用一支不切换的战斗队伍。</param>
    /// <returns>目录是否有变化。</returns>
    public static bool SetDefault(PuloniaCombatTeamSettings teams, QuickRunTeamChoice choice)
    {
        var team = choice.Mode == QuickRunTeamMode.Team
            ? teams.Find(choice.TeamId ?? teams.DefaultTeamId) ?? throw new InvalidOperationException("所选队伍已被删除，请重新选择。")
            : teams.DefaultTeam.Setup.PartyName.Length == 0 ? teams.DefaultTeam
            : teams.Teams.FirstOrDefault(item => item.Setup.PartyName.Length == 0);
        if (team is null) teams.Teams.Add(team = new PuloniaCombatTeam { Name = "当前队伍" });
        if (team.Id == teams.DefaultTeamId) return false;
        teams.DefaultTeamId = team.Id;
        return true;
    }
}
