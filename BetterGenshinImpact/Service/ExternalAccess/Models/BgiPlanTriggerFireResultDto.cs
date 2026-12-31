namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 手动触发一次计划热键后的处理结果。
/// </summary>
public sealed class BgiPlanTriggerFireResultDto
{
    /// <summary>
    /// 所属计划 ID。
    /// </summary>
    public required string PlanId { get; init; }

    /// <summary>
    /// 被触发的热键触发器 ID。
    /// </summary>
    public required string TriggerId { get; init; }

    /// <summary>
    /// 最近一次处理结果：Submitted、Merged 或 PrepareFailed。
    /// </summary>
    public string? Outcome { get; init; }

    /// <summary>
    /// 处理说明；关联运行时为该运行的当前消息。
    /// </summary>
    public string? Message { get; init; }

    /// <summary>
    /// 本次触发生成的运行 ID；被合并或准备失败时为空。
    /// </summary>
    public string? RunId { get; init; }
}
