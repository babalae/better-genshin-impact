namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 提交普通计划运行的结果。
/// </summary>
public sealed class BgiPlanRunResultDto
{
    /// <summary>
    /// 新提交的运行 ID，用于查询进度或停止。
    /// </summary>
    public required string RunId { get; init; }

    /// <summary>
    /// 运行的入口计划 ID。
    /// </summary>
    public required string PlanId { get; init; }

    /// <summary>
    /// 计划名称。
    /// </summary>
    public required string Name { get; init; }
}
