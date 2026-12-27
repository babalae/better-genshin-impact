using BetterGenshinImpact.GameTask.SoloTask;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 领取邮件任务的结果数据。
/// </summary>
public sealed class ClaimMailRewardsData
{
    /// <summary>
    /// 是否确认领取到了邮件附件：点击“全部领取”后出现“获得”弹窗时为 true。
    /// </summary>
    public bool Claimed { get; set; }

    /// <summary>
    /// 识别到的附件物品。已领取但没有识别出物品（例如分辨率不支持）时为空。
    /// </summary>
    public RewardSummary Rewards { get; set; } = new();
}
