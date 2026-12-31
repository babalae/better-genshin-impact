using System;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 触发器最近一次调度处理结果。
/// </summary>
public sealed class BgiTaskTriggerStatusDto
{
    /// <summary>
    /// 所属计划 ID。
    /// </summary>
    public required string PlanId { get; init; }

    /// <summary>
    /// 触发器 ID。
    /// </summary>
    public required string TriggerId { get; init; }

    /// <summary>
    /// 反馈对应的触发配置生效时间。
    /// </summary>
    public DateTimeOffset TriggerActivatedAtUtc { get; init; }

    /// <summary>
    /// 最近一次处理结果：Waiting、Submitted、Missed、Merged 或 PrepareFailed。
    /// </summary>
    public required string Outcome { get; init; }

    /// <summary>
    /// 具体原因；关联运行时为该运行的当前消息。
    /// </summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// 最近一次提交的运行 ID；未产生运行时为空。
    /// </summary>
    public string? RunId { get; init; }

    /// <summary>
    /// 关联运行的当前状态；未关联或运行不存在时为空。
    /// </summary>
    public string? RunStatus { get; init; }

    /// <summary>
    /// 下一个日程时刻；热键入口或未来无有效时间时为空。
    /// </summary>
    public DateTimeOffset? NextOccurrenceUtc { get; init; }
}
