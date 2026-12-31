using System;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 由页面、触发器、命令行或程序内调用提交的 Pulonia 运行请求。
/// </summary>
public sealed class PuloniaTaskRequest
{
    /// <summary>
    /// 要运行的已保存计划 ID。
    /// </summary>
    public string PlanId { get; init; } = string.Empty;

    /// <summary>
    /// 服务器相对 UTC 的分钟偏移，用于计算路线 CD 的日、周重置窗口。
    /// 新运行入队时由任务服务按应用配置的服务器时区（ServerTimeHelper）统一填写，调用方的取值会被覆盖。
    /// </summary>
    public int ServerUtcOffsetMinutes { get; init; } = 8 * 60;

    /// <summary>
    /// 便于界面区分来源的短文本，不参与执行逻辑。
    /// </summary>
    public string Source { get; init; } = "csharp";

    /// <summary>可选编辑树子任务/分组 ID。</summary>
    public string? TargetTaskId { get; init; }
    /// <summary>
    /// 从哪个任务开始运行：快照中的任务或分组地址，它之前的任务全部跳过；为空时从头运行。
    /// 按提交时的当前计划查找，计划已改动、找不到该地址时拒绝提交。
    /// </summary>
    public string? StartTaskAddress { get; init; }
    /// <summary>自动触发身份；手动运行为空。</summary>
    public string? TriggerId { get; init; }
    /// <summary>用于持久化去重的发生时刻。</summary>
    public DateTimeOffset? OccurrenceUtc { get; init; }
    /// <summary>最晚开始时间；超过后不再启动，不限制已经开始的运行。</summary>
    public DateTimeOffset? DeadlineUtc { get; init; }
    /// <summary>自动触发配置的生效时间，禁用或编辑后不能启动旧排队请求。</summary>
    public DateTimeOffset? TriggerActivatedAtUtc { get; init; }
    /// <summary>本次自动请求的繁忙策略。</summary>
    public PuloniaTaskBusyPolicy BusyPolicy { get; init; }

    // 请求不携带账号和在哪里执行：由 AccountRunScheduler 决定，执行进程从 PuloniaRunContext 得知账号。

    /// <summary>
    /// 创建一次快速运行的请求，要运行的内容由不保存的计划提供。
    /// </summary>
    public static PuloniaTaskRequest CreateQuickRun() => new() { PlanId = PuloniaId.QuickRunPlanId, Source = "quick_run" };
}
