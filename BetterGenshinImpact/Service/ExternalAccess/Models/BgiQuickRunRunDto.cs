namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 一次快速运行所处的阶段或结果。
/// </summary>
public sealed class BgiQuickRunRunDto
{
    /// <summary>
    /// 运行 ID。
    /// </summary>
    public required string RunId { get; init; }

    /// <summary>
    /// 运行的条目唯一键；条目已经不在索引中时为 null。
    /// </summary>
    public string? ItemKey { get; init; }

    /// <summary>
    /// 运行名称。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 阶段或结果：Queued、Running、Stopping、Completed、TeamProblem、Failed 或 Stopped。
    /// </summary>
    public required string State { get; init; }

    /// <summary>
    /// 进度、结果或原因。
    /// </summary>
    public required string Detail { get; init; }

    /// <summary>
    /// 已经结束的路线条数，包括没刷新而跳过的。
    /// </summary>
    public int Finished { get; init; }

    /// <summary>
    /// 路线总条数；秘境、首领和脚本为 1。
    /// </summary>
    public int Total { get; init; }

    /// <summary>
    /// 是否还没有结束。
    /// </summary>
    public bool IsActive { get; init; }
}
