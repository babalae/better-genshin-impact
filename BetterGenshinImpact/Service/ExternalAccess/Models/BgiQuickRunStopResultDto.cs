namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 停止快速运行的结果。
/// </summary>
public sealed class BgiQuickRunStopResultDto
{
    /// <summary>
    /// 已请求停止的运行 ID。
    /// </summary>
    public required string RunId { get; init; }
}
