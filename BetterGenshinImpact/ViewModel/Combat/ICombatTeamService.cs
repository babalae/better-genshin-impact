using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.ViewModel.Combat;

/// <summary>
/// 战斗队伍目录和相关窗口的入口，供任务卡片与默认战斗队伍选择使用；由视图层实现，
/// 隔离环境（例如测试）可以不提供，此时卡片只能显示引用，不能选择。
/// </summary>
public interface ICombatTeamService
{
    /// <summary>当前战斗队伍目录；尚未加载或读取失败时为 null。调用方只读取，不修改。</summary>
    PuloniaCombatTeamSettings? Teams { get; }

    /// <summary>打开“单独设置”弹窗编辑一份战斗设置，可以在弹窗中另存为战斗队伍。</summary>
    /// <param name="setup">初始内容，取当前生效的设置。</param>
    /// <param name="capability">任务支持的战斗设置范围。</param>
    /// <returns>确认后的结果；取消时为 null。</returns>
    CombatSetupEditResult? EditSetup(CombatSetup setup, CombatSetupCapability capability);

    /// <summary>打开战斗队伍管理窗口，关闭后返回；修改由编辑会话通知全部计划。</summary>
    /// <param name="selectTeamId">打开时选中的队伍；为空时选中全局默认。</param>
    void ManageTeams(string? selectTeamId = null);
}

/// <summary>“单独设置”弹窗的结果。</summary>
/// <param name="Setup">确认后的战斗设置。</param>
/// <param name="SavedTeamId">另存为战斗队伍后的队伍 ID，任务改为引用它；没有另存时为 null。</param>
public sealed record CombatSetupEditResult(CombatSetup Setup, string? SavedTeamId);
