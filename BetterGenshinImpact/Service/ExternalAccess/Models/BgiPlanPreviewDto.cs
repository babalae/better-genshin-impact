using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 按计划当前配置预测的一次运行结果；只读，不入队、不写运行状态。
/// </summary>
public sealed class BgiPlanPreviewDto
{
    /// <summary>
    /// 计划名称。
    /// </summary>
    public required string PlanName { get; init; }

    /// <summary>
    /// 本次预测读取完成记录的账户 ID。
    /// </summary>
    public required string AccountId { get; init; }

    /// <summary>
    /// 该账户的名称。
    /// </summary>
    public required string AccountName { get; init; }

    /// <summary>
    /// 计划没有指定账户、按最近一次运行的账户或列表第一个账户预测时的说明；账户已确定时为空。
    /// </summary>
    public string? AccountNotice { get; init; }

    /// <summary>
    /// 判定日切使用的服务器偏移（该账户的服务器时区），单位分钟。
    /// </summary>
    public int ServerUtcOffsetMinutes { get; init; }

    /// <summary>
    /// 预测时刻。
    /// </summary>
    public DateTimeOffset PreparedAt { get; init; }

    /// <summary>
    /// 预计执行的节点数。
    /// </summary>
    public int ExecuteCount { get; init; }

    /// <summary>
    /// 预计因路线冷却跳过（含本次重复）的节点数。
    /// </summary>
    public int CooldownSkipCount { get; init; }

    /// <summary>
    /// 预计执行、但刷新规则未识别的地图追踪节点数。
    /// </summary>
    public int UnmatchedCount { get; init; }

    /// <summary>
    /// 按执行顺序排列的叶子节点。
    /// </summary>
    public IReadOnlyList<BgiPlanPreviewItemDto> Items { get; init; } = [];
}

/// <summary>
/// 运行预览中一个叶子节点的预测结果。
/// </summary>
public sealed class BgiPlanPreviewItemDto
{
    /// <summary>
    /// 快照中的节点地址。
    /// </summary>
    public required string TaskAddress { get; init; }

    /// <summary>
    /// 节点名称。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 任务类型。
    /// </summary>
    public required string TaskType { get; init; }

    /// <summary>
    /// 预测结果：Execute、Disabled、CoolingDown、Completed 或 RepeatedInRun。
    /// </summary>
    public required string Outcome { get; init; }

    /// <summary>
    /// 预测为本次重复时，前面同一文件的节点名称。
    /// </summary>
    public string? RepeatedTaskName { get; init; }
}
