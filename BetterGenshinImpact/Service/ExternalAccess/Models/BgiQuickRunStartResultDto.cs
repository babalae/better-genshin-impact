namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 提交快速运行的结果。
/// </summary>
public sealed class BgiQuickRunStartResultDto
{
    /// <summary>
    /// 新提交的运行 ID，用于查询状态或停止。
    /// </summary>
    public required string RunId { get; init; }

    /// <summary>
    /// 运行的条目唯一键。
    /// </summary>
    public required string ItemKey { get; init; }

    /// <summary>
    /// 运行名称。
    /// </summary>
    public required string Name { get; init; }
}
