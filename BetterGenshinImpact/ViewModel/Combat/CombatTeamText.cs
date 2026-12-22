using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Combat;

/// <summary>战斗队伍取值结果的界面文字，任务摘要、参数来源与执行记录共用同一套说法。</summary>
public static class CombatTeamText
{
    /// <summary>引用的战斗队伍已不存在时的短说明。</summary>
    public const string Missing = "已不存在";

    /// <summary>任务摘要中的战斗队伍：“雷抗队”“主队（默认）”或“单独设置 · 主力”。</summary>
    /// <param name="value">节点参数中该位置的值。</param>
    /// <param name="planTeamId">计划默认战斗队伍。</param>
    /// <param name="teams">战斗队伍目录；未加载时只区分是否使用默认。</param>
    /// <returns>摘要文字。</returns>
    public static string Describe(JToken? value, string? planTeamId, PuloniaCombatTeamSettings? teams)
    {
        PuloniaCombatTeamResolution resolution;
        try
        {
            resolution = PuloniaCombatTeamResolver.Resolve(value, planTeamId, teams ?? new PuloniaCombatTeamSettings());
        }
        catch (JsonException)
        {
            return "参数格式无效";
        }
        if (resolution is { Source: PuloniaCombatTeamSource.Custom, Setup: { } setup })
            return "单独设置 · " + CombatSetupText.PartyName(setup);
        var isDefault = resolution.Source != PuloniaCombatTeamSource.Task;
        if (teams is null)
            return isDefault ? "默认" : "已指定";
        var name = resolution.Team?.Name ?? Missing;
        return isDefault ? name + "（默认）" : name;
    }

    /// <summary>参数来源：队伍名加取值层级，例如“主队，来自计划默认”。</summary>
    /// <param name="resolution">取值结果。</param>
    /// <returns>来源文字。</returns>
    public static string DescribeSource(PuloniaCombatTeamResolution resolution)
        => DescribeSource(resolution.Source, resolution.Team?.Name ?? Missing);

    /// <summary>把运行快照记录的来源（<c>combat_team/plan/主队</c>）转换为与编辑界面相同的文字。</summary>
    /// <param name="source">快照中的来源文本。</param>
    /// <returns>来源文字；不是战斗队伍来源时为 null。</returns>
    public static string? DescribeRecordedSource(string source)
    {
        // 队伍名可能包含斜杠，只按前两段拆分
        var parts = source.Split('/', 3);
        if (parts.Length < 2 || parts[0] != "combat_team"
                             || !System.Enum.TryParse<PuloniaCombatTeamSource>(parts[1], ignoreCase: true, out var kind))
            return null;
        return DescribeSource(kind, parts.Length > 2 ? parts[2] : string.Empty);
    }

    /// <summary>按取值层级生成来源文字。</summary>
    private static string DescribeSource(PuloniaCombatTeamSource source, string teamName) => source switch
    {
        PuloniaCombatTeamSource.Custom => "本任务单独设置",
        PuloniaCombatTeamSource.Task => teamName + "，由本任务选择",
        PuloniaCombatTeamSource.Shared => teamName + "，由共享设置选择",
        PuloniaCombatTeamSource.Plan => teamName + "，来自计划默认",
        _ => teamName + "，来自全局默认"
    };
}
