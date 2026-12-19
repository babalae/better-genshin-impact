using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 预览中一个步骤的结果。
/// </summary>
public enum ResinPlanPreviewState
{
    /// <summary>会执行并使用体力（或合成浓缩）。</summary>
    Run,

    /// <summary>备用：体力预计已被秘境养成用完，养成需求提前满足时才会执行。</summary>
    Standby,

    /// <summary>不执行。</summary>
    Skip
}

/// <summary>
/// 预览中的一个步骤。
/// </summary>
/// <param name="Item">排程步骤。</param>
/// <param name="State">预计结果。</param>
/// <param name="Cost">预计消耗；不执行时为 null。</param>
/// <param name="Message">不执行的原因；执行时为空。</param>
public sealed record ResinPlanPreviewStep(ResinPlanItem Item, ResinPlanPreviewState State, ResinPlanCost? Cost, string Message = "")
{
    /// <summary>合成步骤预计合成的浓缩份数；其他步骤为 0。</summary>
    public int CraftedCount { get; init; }
}

/// <summary>
/// 按填写的体力推算体力计划会做什么：使用与执行相同的排程和预算规则，不操作游戏。
/// 秘境养成的需求只有游戏内才知道，按需求足够多推算，并把之后的步骤标为备用。
/// </summary>
/// <param name="Steps">按执行顺序排列的步骤。</param>
/// <param name="SpentPoints">预计消耗的点数，浓缩每个计 60 点。</param>
/// <param name="Left">预计剩余的树脂。</param>
public sealed record ResinPlanPreview(IReadOnlyList<ResinPlanPreviewStep> Steps, int SpentPoints, ResinPlanStock Left)
{
    /// <summary>推算一次运行。</summary>
    /// <param name="options">体力去向的选择。</param>
    /// <param name="events">当前活动。</param>
    /// <param name="stock">填写的体力。</param>
    /// <param name="getDomainType">按秘境名取类型；省略时读取 tp.json。</param>
    /// <returns>预览结果。</returns>
    public static ResinPlanPreview Create(ResinPlanOptions options, ResinPlanEventReport? events, ResinPlanStock stock,
        Func<string, string?>? getDomainType = null)
    {
        var steps = new List<ResinPlanPreviewStep>();
        var current = stock;
        var spent = 0;
        var pauseTraining = false;
        // 遇到秘境养成后，current 停在养成之前，用来推算“养成没有需求”时的备用步骤；实际剩余另存在 left 中
        ResinPlanStock? left = null;
        var spentBeforeStandby = 0;
        foreach (var item in ResinPlanSchedule.Build(options, events, getDomainType))
        {
            var remaining = ResinPlanBudget.Remaining(options.MaxResin, spent);
            if (item.OnlyWhenResinLeft && (remaining < ResinPlanBudget.MinClaimPoints || !current.CanClaim))
            {
                continue;
            }

            // 1. 开始前就能确定跳过
            if (pauseTraining && item.PausedByBurst)
            {
                steps.Add(new ResinPlanPreviewStep(item, ResinPlanPreviewState.Skip, null, ResinPlanReasons.BurstMessage(item.Name)));
                continue;
            }

            if (item.SkipCode is not null)
            {
                steps.Add(new ResinPlanPreviewStep(item, ResinPlanPreviewState.Skip, null, item.SkipMessage));
                continue;
            }

            // 2. 合成只转换树脂，不计入消耗
            if (item.Stage == ResinPlanStage.Craft)
            {
                var count = ResinPlanBudget.CraftCount(remaining, current, item.OriginalReserve);
                steps.Add(count > 0
                    ? new ResinPlanPreviewStep(item, ResinPlanPreviewState.Run, null) { CraftedCount = count }
                    : new ResinPlanPreviewStep(item, ResinPlanPreviewState.Skip, null, ResinPlanReasons.CraftNotNeededMessage));
                current = current with
                {
                    Original = current.Original - count * ResinPlanBudget.CondensedPoints,
                    Condensed = current.KnownCondensed + count
                };
                continue;
            }

            // 3. 按预算和持有量推算消耗
            var usage = remaining < item.RequiredPoints ? null : item.BuildUsage(remaining, current);
            if (usage is null)
            {
                steps.Add(new ResinPlanPreviewStep(item, ResinPlanPreviewState.Skip, null,
                    remaining < item.RequiredPoints ? ResinPlanReasons.BudgetReachedMessage : "轮到这一步时体力已经不够。"));
                continue;
            }

            var cost = ResinPlanBudget.EstimateCost(usage, current);
            steps.Add(new ResinPlanPreviewStep(item, left is null ? ResinPlanPreviewState.Run : ResinPlanPreviewState.Standby, cost));
            var after = current with
            {
                Original = current.Original - cost.OriginalPoints,
                Condensed = current.KnownCondensed - cost.CondensedClaims
            };
            if (item.DependsOnDemand)
            {
                left = after;
                spentBeforeStandby = spent + cost.Points;
                continue;
            }

            current = after;
            spent += cost.Points;
            pauseTraining |= item is { Stage: ResinPlanStage.Event, Overflow: null };
        }

        return left is null
            ? new ResinPlanPreview(steps, spent, current)
            : new ResinPlanPreview(steps, spentBeforeStandby, left);
    }
}
