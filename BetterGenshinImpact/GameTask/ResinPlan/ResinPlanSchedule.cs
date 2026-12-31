using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Job;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 体力计划的排程：根据选择和活动列出本次依次执行的步骤。纯计算，执行与设置页预览共用，保证两者一致。
/// 顺序：合成浓缩（可选）→ 活动（移涌领取 → 紊乱爆发期）→ 首领 → 秘境 → 剩余树脂（幽境危战 → 地脉花 → 备选秘境）。
/// </summary>
public static class ResinPlanSchedule
{
    /// <summary>tp.json 中祝圣秘境的类型。</summary>
    private const string BlessDomainType = "BlessDomain";

    /// <summary>列出本次的步骤；未开启的任务不列出，能提前确定跳过的步骤附带原因。</summary>
    /// <param name="options">体力去向的选择。</param>
    /// <param name="events">当前活动；null 表示没有识别到活动。</param>
    /// <param name="getDomainType">按秘境名取类型；省略时读取 tp.json。</param>
    /// <returns>按执行顺序排列的步骤。</returns>
    public static IReadOnlyList<ResinPlanItem> Build(ResinPlanOptions options, ResinPlanEventReport? events,
        Func<string, string?>? getDomainType = null)
    {
        getDomainType ??= GetDomainType;
        var items = new List<ResinPlanItem>();

        // 1. 活动优先：按地脉移涌 → 盛材移涌 → 祝圣移涌领取双倍，再处理紊乱爆发期
        var burst = events?.StygianBurst;
        var burstFirst = options.EventPriority && burst == StygianBurstState.Active;
        if (options.EventPriority && events is not null)
        {
            items.AddRange(events.Overflows.OrderBy(overflow => overflow.Event)
                .Select(overflow => CreateOverflow(options, overflow, getDomainType)));
        }

        // 2. 合成浓缩排在最前，为首领与移涌领取留出原粹：前者只能用原粹，后者只有原粹享受双倍
        if (options.CraftFirst)
        {
            // 爆发期优先时首领会被暂停，没有选择首领时不会讨伐，都不预留
            var bossRuns = options.BossEnabled && options.BossName.Length > 0 && !(burstFirst && options.StygianEnabled);
            var bossReserve = ResinPlanBudget.BossReserve(bossRuns, options.BossRunLimit);
            var overflowReserve = items.Where(item => item.SkipCode is null)
                .Sum(item => ResinPlanBudget.OverflowReserve(GetDoubles(item.Overflow!), options.EventStrictResin));
            items.Insert(0, new ResinPlanItem(ResinPlanStage.Craft, "合成浓缩树脂", GoToCraftingBenchTask.TaskId, options.CraftCountry)
            {
                OriginalReserve = ResinPlanBudget.SaturatingAdd(bossReserve, overflowReserve)
            });
        }

        if (burstFirst)
        {
            var item = new ResinPlanItem(ResinPlanStage.Event, "紊乱爆发期·幽境危战", AutoStygianOnslaughtTask.TaskId, $"首领 {options.StygianBoss}");
            items.Add(options.StygianEnabled
                ? item
                : item with { SkipCode = ResinPlanReasons.EventTaskDisabled, SkipMessage = "紊乱爆发期需要开启自动幽境危战，本次不优先使用树脂。" });
        }

        // 3. 首领：只用原粹，次数沿用首领自己的设置
        if (options.BossEnabled)
        {
            items.Add(new ResinPlanItem(ResinPlanStage.Boss, "首领讨伐", AutoBossTask.TaskId, options.BossName)
            {
                PausedByBurst = true,
                RewardsRecognized = true,
                SkipCode = options.BossName.Length > 0 ? null : ResinPlanReasons.BossNotSelected,
                SkipMessage = options.BossName.Length > 0 ? string.Empty : "还没有选择要讨伐的首领。",
                RequiredPoints = ResinPlanBudget.BossClaimPoints,
                BuildUsage = (remaining, stock) => ResinPlanBudget.BuildBossUsage(remaining, stock, options.BossRunLimit)
            });
        }

        // 4. 秘境：跟随培养计划，或刷指定秘境
        if (options.DomainEnabled)
        {
            items.Add(CreateDomain(options));
        }

        // 5. 剩余树脂：幽境危战（活动阶段已安排时不重复）→ 地脉花 → 备选秘境
        if (options.StygianEnabled && !burstFirst)
        {
            var item = new ResinPlanItem(ResinPlanStage.Stygian, "幽境危战", AutoStygianOnslaughtTask.TaskId, $"首领 {options.StygianBoss}");
            // 明确不在爆发期时不再前往；没有识别到状态时仍由危战任务自行判断
            items.Add(burst == StygianBurstState.Ended
                ? item with { SkipCode = AutoStygianOnslaughtTask.EventEndedReason, SkipMessage = "当前不在紊乱爆发期，跳过幽境危战。" }
                : item);
        }

        if (options.LeyLineEnabled)
        {
            items.Add(new ResinPlanItem(ResinPlanStage.LeyLine, "地脉花", AutoLeyLineOutcropTask.TaskId, LeyLineTarget(options)));
        }

        if (options is { DomainEnabled: true, FollowsTrainingPlan: true })
        {
            var item = new ResinPlanItem(ResinPlanStage.FallbackDomain, "备选秘境", AutoDomainTask.TaskId, options.FallbackDomain)
            {
                RewardsRecognized = true,
                DomainName = options.FallbackDomain,
                DomainSunday = options.FallbackSunday
            };
            items.Add(options.FallbackDomain.Length > 0
                ? item
                : item with
                {
                    OnlyWhenResinLeft = true,
                    SkipCode = ResinPlanReasons.NoFallbackDomain,
                    SkipMessage = "未设置备选秘境，剩余树脂保留。"
                });
        }

        return items;
    }

    /// <summary>今日剩余双倍次数；读不到时按每日次数安排，多出的领取按普通奖励结算，树脂不会浪费。</summary>
    /// <param name="overflow">移涌活动。</param>
    /// <returns>剩余双倍次数。</returns>
    public static int GetDoubles(ResinPlanOverflowStatus overflow)
        => Math.Max(0, overflow.RemainingClaims ?? ResinPlanBudget.OverflowDailyClaims);

    /// <summary>判断秘境是否为祝圣秘境（圣遗物秘境）；祝圣移涌只在祝圣秘境中生效。</summary>
    /// <param name="name">秘境名。</param>
    /// <returns>是祝圣秘境时返回 true。</returns>
    public static bool IsBlessDomain(string name) => GetDomainType(name) == BlessDomainType;

    /// <summary>秘境阶段：跟随培养计划时消耗量取决于养成需求；指定秘境时用完剩余体力。</summary>
    /// <param name="options">体力去向的选择。</param>
    /// <returns>秘境步骤。</returns>
    private static ResinPlanItem CreateDomain(ResinPlanOptions options)
    {
        if (options.FollowsTrainingPlan)
        {
            return new ResinPlanItem(ResinPlanStage.TrainingDomain, "秘境养成", AutoDomainTask.TaskId, AutoDomainTask.TrainingGuideOption)
            {
                PausedByBurst = true,
                RewardsRecognized = true,
                DependsOnDemand = true
            };
        }

        var item = new ResinPlanItem(ResinPlanStage.TrainingDomain, "指定秘境", AutoDomainTask.TaskId, options.DomainName)
        {
            PausedByBurst = true,
            RewardsRecognized = true,
            DomainName = options.DomainName,
            DomainSunday = options.DomainSunday
        };
        return options.DomainName.Length > 0
            ? item
            : item with { SkipCode = ResinPlanReasons.DomainNotSelected, SkipMessage = "还没有选择要刷取的秘境。" };
    }

    /// <summary>
    /// 移涌领取：在活动适用的内容里先用原粹领取，把当天的双倍次数用掉。
    /// 前提不满足（对应任务未开启、秘境类型不符、双倍已用完）时附带跳过原因。
    /// </summary>
    /// <param name="options">体力去向的选择。</param>
    /// <param name="overflow">移涌活动。</param>
    /// <param name="getDomainType">按秘境名取类型。</param>
    /// <returns>移涌领取步骤。</returns>
    private static ResinPlanItem CreateOverflow(ResinPlanOptions options, ResinPlanOverflowStatus overflow,
        Func<string, string?> getDomainType)
    {
        var name = ResinPlanEventDetector.DisplayName(overflow.Event);
        ResinPlanItem item;
        string? skipCode = null;
        var skipMessage = string.Empty;
        if (overflow.Event == ResinPlanOverflowEvent.LeyLineOverflow)
        {
            // 1. 地脉移涌：使用地脉花的国家与类型
            item = new ResinPlanItem(ResinPlanStage.Event, $"{name}·地脉花", AutoLeyLineOutcropTask.TaskId, LeyLineTarget(options));
            if (!options.LeyLineEnabled)
            {
                (skipCode, skipMessage) = (ResinPlanReasons.EventTaskDisabled, $"{name}需要开启自动地脉花，本次不单独领取。");
            }
        }
        else
        {
            // 2. 盛材移涌只对精通与炼武秘境生效，祝圣移涌只对祝圣秘境生效；
            //    没有单独指定时，秘境阶段指定的秘境类型合适就使用它，否则跟随培养计划
            var isMaterial = overflow.Event == ResinPlanOverflowEvent.MaterialOverflow;
            var chosen = isMaterial ? options.MaterialOverflowDomain : options.BlessingOverflowDomain;
            var sunday = string.Empty;
            if (chosen.Length == 0 && !options.FollowsTrainingPlan && IsSuitable(options.DomainName))
            {
                (chosen, sunday) = (options.DomainName, options.DomainSunday);
            }

            var follow = chosen.Length == 0;
            item = new ResinPlanItem(ResinPlanStage.Event,
                isMaterial ? follow ? $"{name}·秘境养成" : $"{name}·指定秘境" : $"{name}·祝圣秘境", AutoDomainTask.TaskId,
                !follow ? chosen : isMaterial ? AutoDomainTask.TrainingGuideOption : TrainingGuideDomainOptions.FollowTrainingPlanOption)
            {
                RewardsRecognized = true,
                DomainName = chosen,
                DomainSunday = sunday
            };
            if (!options.DomainEnabled)
            {
                (skipCode, skipMessage) = (ResinPlanReasons.EventTaskDisabled, $"{name}需要开启自动秘境，本次不单独领取。");
            }
            else if (!follow && !IsSuitable(chosen))
            {
                (skipCode, skipMessage) = (ResinPlanReasons.EventDomainMissing,
                    $"{name}只对{(isMaterial ? "精通秘境和炼武秘境" : "祝圣秘境（圣遗物秘境）")}生效，所选的“{chosen}”不适用。");
            }

            bool IsSuitable(string domain) => getDomainType(domain) is { } type
                && (isMaterial ? type is "MasteryDomain" or "ForgeryDomain" : type == BlessDomainType);
        }

        // 3. 今日双倍已用完时不单独领取
        var doubles = GetDoubles(overflow);
        if (skipCode is null && doubles == 0)
        {
            (skipCode, skipMessage) = (ResinPlanReasons.EventClaimsUsedUp, $"{name}今日双倍次数已用完，不再单独领取。");
        }

        return item with
        {
            Overflow = overflow,
            SkipCode = skipCode,
            SkipMessage = skipMessage,
            BuildUsage = (remaining, stock) => ResinPlanBudget.BuildOverflowUsage(remaining, stock, doubles, options.EventStrictResin)
        };
    }

    /// <summary>地脉花步骤的对象。</summary>
    /// <param name="options">体力去向的选择。</param>
    /// <returns>国家与类型。</returns>
    private static string LeyLineTarget(ResinPlanOptions options) => $"{options.LeyLineCountry}·{options.LeyLineType}";

    /// <summary>读取 tp.json 中的秘境类型。</summary>
    /// <param name="name">秘境名。</param>
    /// <returns>秘境类型；秘境不存在时为 null。</returns>
    private static string? GetDomainType(string name)
        => name.Length > 0 && MapLazyAssets.Get().DomainPositionMap.TryGetValue(name, out var position) ? position.Type : null;
}
