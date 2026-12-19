using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 体力计划中一个子任务的设置说明：参数键、隐藏字段、摘要字段及战斗策略字段的联动方式。
/// 隐藏字段与 ResinPlanTask 在运行时改写的字段一致，界面不让用户编辑不会生效的值。
/// </summary>
/// <param name="Key">体力计划参数中的键。</param>
/// <param name="TaskId">子任务标识。</param>
/// <param name="DisplayName">子任务显示名。</param>
/// <param name="Description">在体力计划中的作用说明。</param>
/// <param name="HiddenFields">设置弹窗中不显示的字段：由体力计划决定的，以及决定体力去向、已在设置页直接选择的。</param>
/// <param name="SummaryFields">卡片摘要展示的字段及标签。</param>
/// <param name="StrategyField">设置弹窗中展示的战斗策略字段；没有联动时为 null。</param>
/// <param name="StrategyMirrorField">与战斗策略联动的隐藏字段；任务优先使用它，修改策略时一并更新。</param>
/// <param name="ClearMirror">修改策略时清空联动字段（true），或写入相同的策略（false）。</param>
public sealed record ResinPlanSubTaskSpec(
    string Key,
    string TaskId,
    string DisplayName,
    string Description,
    IReadOnlyList<string> HiddenFields,
    IReadOnlyList<(string Field, string Label)> SummaryFields,
    string? StrategyField = null,
    string? StrategyMirrorField = null,
    bool ClearMirror = false)
{
    /// <summary>自动秘境：秘境阶段、移涌活动与备选秘境共用的队伍和战斗设置；刷哪个秘境在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec Domain { get; } = new("domain", AutoDomainTask.TaskId, "秘境",
        "跟随培养计划时按游戏内养成计划（冒险之证 → 提升指南）选择秘境，需求满足后剩余体力交给后面的任务；指定秘境时用完剩余体力。",
        ["resin_usage", "domain_name", "sunday_selected_value", "training_guide_calculate_runs_enabled",
            "reward_recognition_enabled", "target_items", "training_targets_json",
            "training_guide_fallback_domain_name", "training_guide_fallback_sunday_selected_value",
            "material_overflow_domain_name", "blessing_overflow_domain_name"],
        [("party_name", "队伍")]);

    /// <summary>自动首领讨伐：只用原粹，不使用须臾、脆弱补充；首领与次数在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec Boss { get; } = new("boss", AutoBossTask.TaskId, "首领讨伐",
        "只使用原粹树脂，每次 40；战斗不稳定，默认不开启。",
        ["resin_usage", "boss_name", "reward_recognition_enabled", "target_items", "combat_strategy_path"],
        [("team_name", "队伍"), ("strategy_name", "策略")],
        "strategy_name", "combat_strategy_path");

    /// <summary>自动幽境危战：剩余树脂的第一项，紊乱爆发期结束后自动跳过；首领在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec Stygian { get; } = new("stygian", AutoStygianOnslaughtTask.TaskId, "幽境危战",
        "只有紊乱爆发期能领取；其余时间自动跳过。",
        ["resin_usage", "boss_num", "combat_script_bag_path", "dire_prestige_target"],
        [("fight_team_name", "队伍"), ("strategy_name", "策略")],
        "strategy_name", "combat_script_bag_path", ClearMirror: true);

    /// <summary>自动地脉花：在幽境危战之后用完剩余树脂；国家与类型在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec LeyLine { get; } = new("ley_line", AutoLeyLineOutcropTask.TaskId, "地脉花",
        "用完剩余体力；关闭后剩余体力交给备选秘境。",
        ["resin_usage", "target_items", "country", "ley_line_outcrop_type"],
        [("team", "队伍")]);
}
