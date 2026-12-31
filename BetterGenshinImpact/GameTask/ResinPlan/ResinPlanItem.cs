using System;
using BetterGenshinImpact.GameTask.Common.Resin;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 排程得出的一个步骤：做什么、开始前能否确定跳过，以及怎样按剩余预算和持有量生成树脂设置。
/// </summary>
/// <param name="Stage">阶段。</param>
/// <param name="Name">步骤的中文名称。</param>
/// <param name="TaskId">调用的子任务标识。</param>
/// <param name="Target">步骤对象，例如秘境名、首领名或地脉花类型。</param>
public sealed record ResinPlanItem(ResinPlanStage Stage, string Name, string TaskId, string Target)
{
    /// <summary>移涌领取对应的活动；其他步骤为 null。</summary>
    public ResinPlanOverflowStatus? Overflow { get; init; }

    /// <summary>要刷取的秘境；空表示跟随培养计划。只用于秘境类步骤。</summary>
    public string DomainName { get; init; } = string.Empty;

    /// <summary>指定秘境在周日或限时全开时的奖励序号。</summary>
    public string DomainSunday { get; init; } = string.Empty;

    /// <summary>开始前就能确定跳过时的原因码；可以执行时为 null。</summary>
    public string? SkipCode { get; init; }

    /// <summary>开始前就能确定跳过时的说明。</summary>
    public string SkipMessage { get; init; } = string.Empty;

    /// <summary>只在还有可用树脂时才需要列出的步骤：没有设置备选秘境的提示。</summary>
    public bool OnlyWhenResinLeft { get; init; }

    /// <summary>紊乱爆发期优先用掉体力后，是否暂停此步骤。</summary>
    public bool PausedByBurst { get; init; }

    /// <summary>消耗量取决于游戏内的养成需求，需求满足后剩余体力交给后面的步骤。</summary>
    public bool DependsOnDemand { get; init; }

    /// <summary>子任务是否具备奖励识别。</summary>
    public bool RewardsRecognized { get; init; }

    /// <summary>领取一次所需的最少点数。</summary>
    public int RequiredPoints { get; init; } = ResinPlanBudget.MinClaimPoints;

    /// <summary>合成浓缩前为后续只能使用原粹的步骤预留的点数；只用于合成步骤。</summary>
    public int OriginalReserve { get; init; }

    /// <summary>按剩余预算（null 表示全部）和持有量生成树脂设置；不足领取一次时返回 null。</summary>
    public Func<int?, ResinPlanStock, ResinUsage?> BuildUsage { get; init; } = ResinPlanBudget.BuildClaimUsage;
}
