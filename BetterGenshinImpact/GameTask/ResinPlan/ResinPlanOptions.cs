using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 决定体力去向的全部选择，排程只依赖这些字段。执行时取自 <see cref="ResinPlanParam"/>，
/// 设置页由当前输入直接生成，因此预览与执行使用同一套规则。
/// </summary>
public sealed record ResinPlanOptions
{
    /// <summary>本次最多消耗的树脂点数；0 表示用完全部。</summary>
    public int MaxResin { get; init; }

    /// <summary>是否先合成浓缩树脂。</summary>
    public bool CraftFirst { get; init; }

    /// <summary>合成台所在地区。</summary>
    public string CraftCountry { get; init; } = string.Empty;

    /// <summary>是否优先满足活动。</summary>
    public bool EventPriority { get; init; } = true;

    /// <summary>移涌领取是否严格使用 20 档。</summary>
    public bool EventStrictResin { get; init; }

    /// <summary>是否讨伐首领。</summary>
    public bool BossEnabled { get; init; }

    /// <summary>首领名称。</summary>
    public string BossName { get; init; } = string.Empty;

    /// <summary>首领讨伐次数上限；null 表示刷至耗尽。</summary>
    public int? BossRunLimit { get; init; } = 1;

    /// <summary>是否刷取秘境。</summary>
    public bool DomainEnabled { get; init; } = true;

    /// <summary>
    /// 秘境阶段刷取的秘境：“根据提升指南选择秘境”表示跟随培养计划，空表示选了指定秘境但还没有选择，其余为秘境名。
    /// </summary>
    public string DomainName { get; init; } = AutoDomainTask.TrainingGuideOption;

    /// <summary>指定秘境在周日或限时全开时的奖励序号。</summary>
    public string DomainSunday { get; init; } = string.Empty;

    /// <summary>备选秘境；只在跟随培养计划时使用，空表示保留剩余树脂。</summary>
    public string FallbackDomain { get; init; } = string.Empty;

    /// <summary>备选秘境在周日或限时全开时的奖励序号。</summary>
    public string FallbackSunday { get; init; } = string.Empty;

    /// <summary>盛材移涌的秘境；空表示跟随秘境阶段的选择。</summary>
    public string MaterialOverflowDomain { get; init; } = string.Empty;

    /// <summary>祝圣移涌的秘境；空表示跟随秘境阶段的选择。</summary>
    public string BlessingOverflowDomain { get; init; } = string.Empty;

    /// <summary>是否挑战幽境危战。</summary>
    public bool StygianEnabled { get; init; } = true;

    /// <summary>幽境危战的首领序号。</summary>
    public int StygianBoss { get; init; } = 1;

    /// <summary>是否刷取地脉花。</summary>
    public bool LeyLineEnabled { get; init; } = true;

    /// <summary>地脉花所在国家。</summary>
    public string LeyLineCountry { get; init; } = string.Empty;

    /// <summary>地脉花类型。</summary>
    public string LeyLineType { get; init; } = string.Empty;

    /// <summary>秘境阶段是否跟随培养计划。</summary>
    public bool FollowsTrainingPlan => DomainName == AutoDomainTask.TrainingGuideOption;

    /// <summary>从任务参数读取排程所需的选择。</summary>
    /// <param name="param">体力计划参数。</param>
    /// <returns>排程选择。</returns>
    public static ResinPlanOptions From(ResinPlanParam param)
    {
        var domain = param.Domain.Param;
        return new ResinPlanOptions
        {
            MaxResin = param.MaxResin,
            CraftFirst = param.CraftCondensedFirst,
            CraftCountry = param.Craft.Country,
            EventPriority = param.EventPriority,
            EventStrictResin = param.EventStrictResin,
            BossEnabled = param.Boss.Enabled,
            BossName = param.Boss.Param.BossName,
            BossRunLimit = ResinPlanBudget.BossRunLimit(param.Boss.Param.ResinUsage),
            DomainEnabled = param.Domain.Enabled,
            DomainName = param.DomainName,
            DomainSunday = param.SundaySelectedValue,
            FallbackDomain = NormalizeDomain(domain.TrainingGuideFallbackDomainName),
            FallbackSunday = domain.TrainingGuideFallbackSundaySelectedValue,
            MaterialOverflowDomain = NormalizeDomain(domain.MaterialOverflowDomainName),
            BlessingOverflowDomain = NormalizeDomain(domain.BlessingOverflowDomainName),
            StygianEnabled = param.Stygian.Enabled,
            StygianBoss = param.Stygian.Param.BossNum,
            LeyLineEnabled = param.LeyLine.Enabled,
            LeyLineCountry = param.LeyLine.Param.Country,
            LeyLineType = param.LeyLine.Param.LeyLineOutcropType
        };
    }

    /// <summary>
    /// 统一备选秘境与移涌活动秘境的“没有指定”：空字符串、“跟随培养计划”和“根据提升指南选择秘境”都返回空字符串。
    /// </summary>
    /// <param name="value">参数中保存的秘境名。</param>
    /// <returns>指定的秘境名；没有指定时为空字符串。</returns>
    public static string NormalizeDomain(string? value)
        => string.IsNullOrWhiteSpace(value)
           || value == TrainingGuideDomainOptions.FollowTrainingPlanOption
           || value == AutoDomainTask.TrainingGuideOption
            ? string.Empty
            : value;
}
