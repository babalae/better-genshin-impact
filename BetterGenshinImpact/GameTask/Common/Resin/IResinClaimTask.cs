namespace BetterGenshinImpact.GameTask.Common.Resin;

/// <summary>
/// 领奖时消耗树脂的任务。树脂用掉就不能退回，而任务中途出错时没有结果可以返回，
/// 所以把记账单独公开，调用方随时能知道已经用掉多少。
/// </summary>
public interface IResinClaimTask
{
    /// <summary>本次运行的记账，点击使用后立即更新；还没有开始运行时为 null。</summary>
    ResinClaimSelector? Claims { get; }
}
