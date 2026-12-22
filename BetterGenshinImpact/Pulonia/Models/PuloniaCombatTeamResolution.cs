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

    /// <summary>全局默认战斗队伍。</summary>
    Global
}

/// <summary>一个任务位置的战斗设置取值结果，运行准备与界面预览共用。</summary>
/// <param name="Source">取值层级。</param>
/// <param name="Team">使用的战斗队伍；单独设置或引用的队伍不存在时为 null。</param>
/// <param name="Setup">实际生效的战斗设置；引用的队伍不存在时为 null。</param>
public sealed record PuloniaCombatTeamResolution(PuloniaCombatTeamSource Source, PuloniaCombatTeam? Team, CombatSetup? Setup);
