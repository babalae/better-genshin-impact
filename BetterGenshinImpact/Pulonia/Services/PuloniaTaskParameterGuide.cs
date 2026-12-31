using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.Pulonia.Executors;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 任务参数的可选项与说明，界面的设置卡片和对外接口共用。只用于填写参数时的提示，不改变执行器 Schema。
/// 键均为蛇形参数名；中文名称见 <see cref="PuloniaTaskFieldNames"/>。
/// </summary>
public static class PuloniaTaskParameterGuide
{
    /// <summary>
    /// 自动秘境的任务类型；与独立自动战斗一样允许选择自动连招。
    /// </summary>
    private static readonly string DomainTaskType = PuloniaSoloTaskExecutor.ToTaskType(AutoDomainTask.TaskId);

    /// <summary>
    /// 独立自动战斗的任务类型。
    /// </summary>
    private static readonly string FightTaskType = PuloniaSoloTaskExecutor.ToTaskType(AutoFightEntryTask.TaskId);

    /// <summary>
    /// 自动地脉花的任务类型；只有自动地脉花的国家使用地脉花国家列表。
    /// </summary>
    private static readonly string LeyLineTaskType = PuloniaSoloTaskExecutor.ToTaskType(AutoLeyLineOutcropTask.TaskId);

    /// <summary>参数可以选择的固定内容；没有固定内容时为 null。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="taskType">任务类型。</param>
    public static IReadOnlyList<string>? GetChoices(string key, string taskType) => key switch
    {
        "domain_name" => ["", .. MapLazyAssets.Get().DomainNameList],
        "training_guide_fallback_sunday_selected_value" => ["", "1", "2", "3"],
        "boss_name" => ["", .. AutoBossData.SupportedBossNames],
        "country" when taskType == LeyLineTaskType => AutoLeyLineOutcropTask.SupportedCountries,
        "ley_line_outcrop_type" => ["启示之花", "藏金之花"],
        "sunday_selected_value" => ["", "1", "2", "3"],
        "max_artifact_star" => ["1", "2", "3", "4"],
        _ => null
    };

    /// <summary>参数使用的秘境选项列表，取值见 <see cref="TrainingGuideDomainOptions.ForPicker"/>；不是这类参数时为 null。</summary>
    /// <param name="key">参数名。</param>
    public static string? GetDomainPicker(string key) => key switch
    {
        "training_guide_fallback_domain_name" => TrainingGuideDomainOptions.FallbackPicker,
        "material_overflow_domain_name" => TrainingGuideDomainOptions.MaterialOverflowPicker,
        "blessing_overflow_domain_name" => TrainingGuideDomainOptions.BlessingOverflowPicker,
        _ => null
    };

    /// <summary>任务可以使用的战斗策略类型。</summary>
    /// <param name="taskType">任务类型。</param>
    public static CombatStrategyKind GetStrategyKinds(string taskType)
        => taskType == DomainTaskType || taskType == FightTaskType ? CombatStrategyKind.All : CombatStrategyKind.WithoutCombo;

    /// <summary>参数的说明；没有登记时为 null。</summary>
    /// <param name="key">参数名。</param>
    public static string? GetDescription(string key) => key switch
    {
        "domain_name" => "选择要刷取的秘境。",
        "boss_name" => "选择要讨伐的首领。",
        "country" => "选择任务前往的国家。",
        "party_name" => "填写游戏内队伍名称，留空时使用当前队伍。",
        "friendship_team" => "领取奖励前切换到的队伍，领奖后切回战斗队伍；留空不切换。",
        "revive_retry_count" => "角色死亡后复活并重新挑战的次数，0 表示不重试。",
        "timeout" => "单次战斗超过这个时间后结束本次战斗。",
        "auto_eat" => "挑战期间自动使用便携营养袋中的食物恢复。",
        "one_dragon_mode" => "关闭时先传送到七天神像再开始；开启后直接前往地脉花。",
        "seek_enemy_enabled" => "实验功能：战斗中没有锁定敌人时，按间隔转动视角寻找敌人。",
        "dire_prestige_target" => "勋望达到目标后停止领取，0 表示不限制。",
        "target_items" => "按材料名称和数量提前停止；不填写时不限制。",
        "fight_end_delay" => "战斗结束后等待几秒再寻找石化古树。",
        "short_movement" => "寻找石化古树时只用短距离移动，适合识别较慢的电脑。",
        "walk_to_f" => "走向钥匙或石化古树时只步行，不冲刺。",
        "left_right_move_times" => "寻找石化古树时左右移动达到该次数即视为已对准。",
        "strategy_name" or "combat_strategy_path" => "选择当前任务使用的战斗策略。",
        "boss_num" => "选择幽境危战中的首领序号（1—3）。",
        "finish_detect_config" => "展开设置当前任务的战斗与结束检测方式。",
        "training_guide_run_preference" => "0：适量刷取，依靠合成天赋收益补足材料；1：充分刷取，直到满足养成计划需求。",
        "training_guide_crafting_bonus_reserve_percent" => "适量刷取时为合成额外收益预留的比例，范围 0–20。",
        "training_guide_reward_recognition_enabled" => "每轮领奖后识别奖励并更新库存，减少多刷；需要 1920×1080 分辨率。",
        "training_guide_reward_failure_budget_enabled" => "奖励识别失败时按首次估算的预算继续，关闭时识别失败即结束。",
        "training_guide_low_ar_adaptation_enabled" => "冒险等阶较低时检查入口是否解锁，并自动降低难度。",
        "training_guide_fallback_domain_name" => "养成需求全部满足后，用剩余树脂刷取的秘境；留空则保留剩余树脂。",
        "training_guide_fallback_sunday_selected_value" => "备选秘境在周日或限时全开时领取的奖励序号。",
        // 移涌活动秘境的来源说明随单选项变化，见 PuloniaOneDragonParameterFieldViewModel.DomainSourceDescription
        "material_overflow_domain_name" => "盛材移涌期间用原粹领取当天的双倍。",
        "blessing_overflow_domain_name" => "祝圣移涌期间用原粹领取当天的双倍。",
        _ => null
    };
}
