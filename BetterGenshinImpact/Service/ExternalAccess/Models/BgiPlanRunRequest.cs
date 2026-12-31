namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 提交一次普通计划运行的请求；不传请求体时运行整个计划。
/// </summary>
public sealed class BgiPlanRunRequest
{
    /// <summary>
    /// 可选编辑树子任务或分组 ID；为空时运行整个计划。
    /// </summary>
    public string? TargetTaskId { get; init; }

    /// <summary>
    /// 从哪个任务开始运行的任务地址；它之前的任务全部跳过，为空时从头运行。
    /// </summary>
    public string? StartTaskAddress { get; init; }
}
