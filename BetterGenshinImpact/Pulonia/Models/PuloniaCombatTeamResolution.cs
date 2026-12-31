using BetterGenshinImpact.GameTask.Common.Combat;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>战斗设置取自哪一层；取到哪一层就整份使用，不逐项合并。</summary>
public enum PuloniaCombatTeamSource
{
    /// <summary>任务单独设置，不引用任何战斗队伍。</summary>
    Custom,

    /// <summary>任务选择的战斗队伍。</summary>
    Task,

    /// <summary>共享设置选择的战斗队伍，用于地图追踪和 JS。</summary>
    Shared,

    /// <summary>计划的默认战斗队伍，包括外层引用计划的默认。</summary>
    Plan,

    /// <summary>账号的默认战斗队伍。</summary>
    Global
}

/// <summary>一个任务位置的战斗设置取值结果，运行准备与界面预览共用。</summary>
/// <param name="Source">取值层级。</param>
/// <param name="Team">使用的战斗队伍；单独设置或目录未加载时为 null。</param>
/// <param name="Setup">实际生效的战斗设置；目录未加载时为 null。</param>
/// <param name="IsFallback">所选的队伍不在这个账号的目录中，改用了账号的默认队伍。</param>
public sealed record PuloniaCombatTeamResolution(PuloniaCombatTeamSource Source, PuloniaCombatTeam? Team, CombatSetup? Setup,
    bool IsFallback = false)
{
    /// <summary>
    /// 写入运行快照的来源文本，形如 <c>combat_team/plan/主队</c>，单独设置为 <c>combat_team/custom</c>。
    /// 记名称而不是 ID，队伍改名或删除后历史仍可读。
    /// </summary>
    public string SourceText => "combat_team/" + Source.ToString().ToLowerInvariant() + (Team is null ? string.Empty : "/" + Team.Name);
}
