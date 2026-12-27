using System.Collections.Generic;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 领取兑换码与邮件任务的结果数据。
/// </summary>
public sealed class ClaimRedeemCodeAndMailData
{
    /// <summary>
    /// 本次尝试的兑换码及其结果，没有新兑换码时为空。
    /// </summary>
    public List<RedeemCodeResult> RedeemCodes { get; set; } = [];

    /// <summary>
    /// 是否确认领取到了邮件附件。
    /// </summary>
    public bool Claimed { get; set; }

    /// <summary>
    /// 从邮件领取到的物品。
    /// </summary>
    public RewardSummary Rewards { get; set; } = new();
}
