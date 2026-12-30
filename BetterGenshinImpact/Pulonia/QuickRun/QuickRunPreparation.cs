using BetterGenshinImpact.Pulonia.Models;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>这一次运行的临时选择，不保存。</summary>
/// <param name="IgnoresCooldown">没刷新的路线也跑。</param>
/// <param name="SkipsCharacterRoutes">跳过需要特定角色的路线。</param>
/// <param name="RouteOptionKey">临时使用的路线方案，取自 <see cref="QuickRunRouteOption.Key"/>；为空时按已保存的设置选择。</param>
/// <param name="Team">临时使用的队伍，只用于路线以及秘境和首领；为空时按已保存的设置取队伍。</param>
/// <param name="Parameters">临时覆盖的参数：秘境和首领为任务参数，脚本为脚本设置；与已保存的参数同结构，合并后生效，不保存。</param>
public sealed record QuickRunOptions(bool IgnoresCooldown = false, bool SkipsCharacterRoutes = false,
    string? RouteOptionKey = null, QuickRunTeamChoice? Team = null, JObject? Parameters = null);

/// <summary>
/// 运行前检查的结果：可以运行时含临时计划；还没有选过队伍时说明缺哪一项，由界面引导用户选择后重新检查。
/// </summary>
/// <param name="Item">条目。</param>
/// <param name="Plan">临时计划；还缺队伍选择时为 null。</param>
/// <param name="Gap">缺少哪个用途的队伍。</param>
/// <param name="MissingCharacters">缺少队伍的角色要求。</param>
/// <param name="AffectedRoutes">需要这些角色的路线条数。</param>
/// <param name="TotalRoutes">这次要跑的路线条数。</param>
public sealed record QuickRunPreparation(QuickRunItem Item, PuloniaTaskPlan? Plan, QuickRunTeamGap Gap = QuickRunTeamGap.None,
    QuickRunNeeds MissingCharacters = QuickRunNeeds.None, int AffectedRoutes = 0, int TotalRoutes = 0);
