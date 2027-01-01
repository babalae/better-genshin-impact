using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>这一次运行的临时选择，不保存。</summary>
/// <param name="IgnoresCooldown">没刷新的路线也跑。</param>
/// <param name="SkipsCharacterRoutes">跳过需要特定角色的路线。</param>
public sealed record QuickRunOptions(bool IgnoresCooldown = false, bool SkipsCharacterRoutes = false);

/// <summary>
/// 运行前检查的结果：可以运行时含临时计划；还没有选过队伍时说明缺哪一项，由界面引导用户选择后重新检查。
/// </summary>
/// <param name="AccountId">按哪个账号的选择、队伍和完成记录检查；提交和记录都用它，检查期间窗口可能换了账号。</param>
/// <param name="Item">条目。</param>
/// <param name="Plan">临时计划；还缺队伍选择时为 null。</param>
/// <param name="Gap">缺少哪个用途的队伍。</param>
/// <param name="MissingCharacters">缺少队伍的角色要求。</param>
/// <param name="AffectedRoutes">需要这些角色的路线条数。</param>
/// <param name="TotalRoutes">这次要跑的路线条数。</param>
public sealed record QuickRunPreparation(string AccountId, QuickRunItem Item, PuloniaTaskPlan? Plan, QuickRunTeamGap Gap = QuickRunTeamGap.None,
    QuickRunNeeds MissingCharacters = QuickRunNeeds.None, int AffectedRoutes = 0, int TotalRoutes = 0);
