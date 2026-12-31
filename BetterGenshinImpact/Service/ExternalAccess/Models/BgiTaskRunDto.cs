using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 一次普通计划运行的状态与结果。
/// </summary>
public sealed class BgiTaskRunDto
{
    /// <summary>
    /// 运行 ID。
    /// </summary>
    public required string RunId { get; init; }

    /// <summary>
    /// 入口计划 ID。
    /// </summary>
    public required string PlanId { get; init; }

    /// <summary>
    /// 入口计划名称，取自提交时固定的计划快照。
    /// </summary>
    public required string PlanName { get; init; }

    /// <summary>
    /// 调用来源短文本，例如 external、hotkey 或 schedule。
    /// </summary>
    public required string Source { get; init; }

    /// <summary>
    /// 自动触发时的触发器 ID；人工提交为空。
    /// </summary>
    public string? TriggerId { get; init; }

    /// <summary>
    /// 本次请求限定的子树节点 ID；为空表示整个计划。
    /// </summary>
    public string? TargetTaskId { get; init; }

    /// <summary>
    /// 从哪个任务开始运行；为空时从头运行。
    /// </summary>
    public string? StartTaskAddress { get; init; }

    /// <summary>
    /// 运行状态：Queued、Running、Cancelling、Succeeded、Failed、Cancelled、Interrupted、NeedsAttention 或 Expired。
    /// </summary>
    public required string State { get; init; }

    /// <summary>
    /// 是否还没有结束（排队、运行中或停止中）。
    /// </summary>
    public bool IsActive { get; init; }

    /// <summary>
    /// 当前状态摘要或最终原因。
    /// </summary>
    public required string Message { get; init; }

    /// <summary>
    /// 当前正在执行或最近结束的节点地址。
    /// </summary>
    public string? CurrentTaskAddress { get; init; }

    /// <summary>
    /// 运行账户 ID；不含游戏节点或尚未确定时为空。
    /// </summary>
    public string? AccountId { get; init; }

    /// <summary>
    /// 请求提交并完成快照固定的时间，使用 UTC。
    /// </summary>
    public DateTimeOffset SubmittedAt { get; init; }

    /// <summary>
    /// 真正开始执行的时间，尚未开始时为空。
    /// </summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>
    /// 完成时间，未完成时为空。
    /// </summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>
    /// 已结束的节点尝试结果，按完成顺序排列。
    /// </summary>
    public IReadOnlyList<BgiTaskNodeResultDto> Nodes { get; init; } = [];
}

/// <summary>
/// 运行中一个节点的一次执行尝试结果。
/// </summary>
public sealed class BgiTaskNodeResultDto
{
    /// <summary>
    /// 快照中的稳定任务地址。
    /// </summary>
    public required string TaskAddress { get; init; }

    /// <summary>
    /// 快照固定的节点名称。
    /// </summary>
    public required string TaskName { get; init; }

    /// <summary>
    /// 节点任务类型。
    /// </summary>
    public required string TaskType { get; init; }

    /// <summary>
    /// 从 1 开始的尝试次数；禁用节点为 0。
    /// </summary>
    public int Attempt { get; init; }

    /// <summary>
    /// 本次尝试的最终状态：Skipped、Succeeded、Failed、Cancelled 或 NeedsAttention。
    /// </summary>
    public required string Status { get; init; }

    /// <summary>
    /// 执行结果、异常、取消或超时原因。
    /// </summary>
    public required string Message { get; init; }

    /// <summary>
    /// 尝试开始时间，使用 UTC。
    /// </summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// 尝试结束时间，使用 UTC。
    /// </summary>
    public DateTimeOffset FinishedAt { get; init; }
}
