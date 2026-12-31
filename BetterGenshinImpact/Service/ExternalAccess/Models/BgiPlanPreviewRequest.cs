namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 预测一次普通计划运行的请求；不传请求体时按计划当前配置预测整个计划。
/// </summary>
public sealed class BgiPlanPreviewRequest
{
    /// <summary>
    /// 可选编辑树子任务或分组 ID；为空时预测整个计划。
    /// </summary>
    public string? TargetTaskId { get; init; }

    /// <summary>
    /// 从哪个任务开始运行的任务地址；为空时从头预测。
    /// </summary>
    public string? StartTaskAddress { get; init; }

    /// <summary>
    /// 临时查看的账户 ID；为空时按计划的运行账户设置、最近一次运行的账户或列表第一个账户预测。
    /// </summary>
    public string? AccountId { get; init; }
}
