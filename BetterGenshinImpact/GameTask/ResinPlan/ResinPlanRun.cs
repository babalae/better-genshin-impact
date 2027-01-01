using System;
using BetterGenshinImpact.GameTask.SoloTask;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 一次体力计划运行的内存状态：结果数据、最近一次读取的树脂和已消耗的点数。只在本次运行中存在，不落盘。
/// </summary>
internal sealed class ResinPlanRun
{
    /// <summary>本次运行的结果数据，阶段记录按执行顺序追加。</summary>
    public ResinPlanData Data { get; } = new();

    /// <summary>最近一次读取到的树脂持有量；尚未读取时为 null。</summary>
    public ResinPlanStock? Stock { get; private set; }

    /// <summary>子任务执行后持有量已经变化，下一阶段开始前需要重新读取。</summary>
    public bool StockStale { get; private set; } = true;

    /// <summary>失败的领奖阶段已经计入的点数，等下一次读到持有量时核对；没有要核对的为 null。</summary>
    private int? _unverifiedPoints;

    /// <summary>剩余预算；全部模式为 null。</summary>
    public int? Remaining => ResinPlanBudget.Remaining(Data.Budget.MaxResin, Data.Budget.SpentPoints);

    /// <summary>建立运行状态。</summary>
    /// <param name="maxResin">本次最多消耗的点数；0 表示全部。</param>
    public ResinPlanRun(int maxResin) => Data.Budget.MaxResin = Math.Max(0, maxResin);

    /// <summary>记录开始时的持有量。</summary>
    /// <param name="stock">开始时读取到的持有量。</param>
    public void Start(ResinPlanStock stock)
    {
        Data.Budget.StartOriginal = stock.Original;
        Data.Budget.StartCondensed = stock.Condensed;
        UpdateStock(stock);
    }

    /// <summary>
    /// 保存最新读取到的持有量。上一个领奖阶段失败时，可能已经点了使用却没有来得及记账，
    /// 持有量减少得比记账多就按实际减少的补上，不会超出用户设置的上限。
    /// </summary>
    /// <param name="stock">持有量。</param>
    /// <returns>补记的点数；没有时为 0。</returns>
    public int UpdateStock(ResinPlanStock stock)
    {
        var missing = _unverifiedPoints is { } points && Stock is { } previous
            ? Math.Max(0, ResinPlanBudget.ConsumedPoints(previous, stock) - points)
            : 0;
        Data.Budget.SpentPoints += missing;
        _unverifiedPoints = null;
        Stock = stock;
        StockStale = false;
        return missing;
    }

    /// <summary>子任务即将执行，之后的持有量需要重新读取。</summary>
    public void MarkStockStale() => StockStale = true;

    /// <summary>按排程步骤追加一个阶段记录。</summary>
    /// <param name="item">排程步骤。</param>
    /// <returns>新的阶段记录，默认结果为跳过。</returns>
    public ResinPlanStep AddStep(ResinPlanItem item)
    {
        var step = new ResinPlanStep
        {
            Stage = item.Stage, Name = item.Name, TaskId = item.TaskId, Target = item.Target, RewardsRecognized = item.RewardsRecognized
        };
        Data.Steps.Add(step);
        return step;
    }

    /// <summary>把已执行阶段的消耗与合成份数计入合计。</summary>
    /// <param name="step">已执行的阶段。</param>
    public void Complete(ResinPlanStep step)
    {
        var points = ResinPlanBudget.Points(step.Resin);
        Data.Budget.SpentPoints += points;
        // 合成只是把原粹换成浓缩，不核对
        _unverifiedPoints = step.Kind == SoloTaskResultKind.Failed && step.Stage != ResinPlanStage.Craft ? points : null;
        if (step.CraftedCount is { } crafted)
        {
            Data.Budget.CraftedCondensed += crafted;
        }
    }
}
