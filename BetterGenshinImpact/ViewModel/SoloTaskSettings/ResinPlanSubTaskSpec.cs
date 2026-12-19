using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 体力计划中一个子任务的设置说明：参数键与隐藏字段。
/// 隐藏字段与 ResinPlanTask 在运行时改写的字段一致，界面不让用户编辑不会生效的值。
/// </summary>
/// <param name="Key">体力计划参数中的键。</param>
/// <param name="TaskId">子任务标识。</param>
/// <param name="DisplayName">子任务显示名。</param>
/// <param name="Description">在体力计划中的作用说明。</param>
/// <param name="HiddenFields">设置弹窗中不显示的字段：由体力计划决定的、决定体力去向并已在设置页直接选择的，以及适配这台电脑的。</param>
public sealed record ResinPlanSubTaskSpec(
    string Key,
    string TaskId,
    string DisplayName,
    string Description,
    IReadOnlyList<string> HiddenFields)
{
    /// <summary>自动秘境：秘境阶段、移涌活动与备选秘境共用的队伍和战斗设置；刷哪个秘境在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec Domain { get; } = new("domain", AutoDomainTask.TaskId, "秘境",
        "跟随培养计划时按游戏内养成计划（冒险之证 → 提升指南）选择秘境，需求满足后剩余体力交给后面的任务；指定秘境时用完剩余体力。",
        ["resin_usage", "domain_name", "sunday_selected_value", "training_guide_calculate_runs_enabled",
            "reward_recognition_enabled", "target_items", "training_targets_json",
            "training_guide_fallback_domain_name", "training_guide_fallback_sunday_selected_value",
            "material_overflow_domain_name", "blessing_overflow_domain_name",
            // 适配这台电脑的参数始终使用独立任务页的配置
            "fight_end_delay", "short_movement", "walk_to_f", "left_right_move_times"]);

    /// <summary>自动首领讨伐：只用原粹，不使用须臾、脆弱补充；首领与次数在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec Boss { get; } = new("boss", AutoBossTask.TaskId, "首领讨伐",
        "只使用原粹树脂，每次 40；战斗不稳定，默认不开启。",
        ["resin_usage", "boss_name", "reward_recognition_enabled", "target_items"]);

    /// <summary>自动幽境危战：剩余树脂的第一项，紊乱爆发期结束后自动跳过；首领在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec Stygian { get; } = new("stygian", AutoStygianOnslaughtTask.TaskId, "幽境危战",
        "只有紊乱爆发期能领取；其余时间自动跳过。",
        ["resin_usage", "boss_num", "dire_prestige_target"]);

    /// <summary>自动地脉花：在幽境危战之后用完剩余树脂；国家与类型在设置页直接选择。</summary>
    public static ResinPlanSubTaskSpec LeyLine { get; } = new("ley_line", AutoLeyLineOutcropTask.TaskId, "地脉花",
        "用完剩余体力；关闭后剩余体力交给备选秘境。",
        ["resin_usage", "target_items", "country", "ley_line_outcrop_type"]);
}
