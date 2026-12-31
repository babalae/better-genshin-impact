namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 请求停止一次普通计划运行的结果。
/// </summary>
public sealed class BgiTaskRunStopResultDto
{
    /// <summary>
    /// 已请求停止的运行 ID。
    /// </summary>
    public required string RunId { get; init; }
}
