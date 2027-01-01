using System.Collections.Generic;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;

namespace BetterGenshinImpact.GameTask.UseRedeemCode;

/// <summary>
/// 自动使用兑换码任务的结果数据。
/// </summary>
public sealed class UseRedemptionCodeData
{
    /// <summary>
    /// 已经尝试过的兑换码及其结果，按使用顺序排列；中途失败时只包含失败前已尝试的部分。
    /// </summary>
    public List<RedeemCodeResult> Results { get; set; } = [];
}
