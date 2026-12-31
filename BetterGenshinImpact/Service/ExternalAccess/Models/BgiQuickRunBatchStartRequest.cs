using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 批量提交快速运行的请求体。
/// </summary>
public sealed class BgiQuickRunBatchStartRequest
{
    /// <summary>
    /// 要依次提交的快速运行请求；每项与单次提交的请求体相同，最多 50 项。
    /// </summary>
    public IReadOnlyList<BgiQuickRunStartRequest> Runs { get; init; } = [];
}
