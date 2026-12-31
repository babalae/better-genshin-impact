using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 批量提交快速运行的结果；每项独立成功或失败，失败不影响其他项。
/// </summary>
public sealed class BgiQuickRunBatchStartResultDto
{
    /// <summary>
    /// 请求中的条目总数。
    /// </summary>
    public int Total { get; init; }

    /// <summary>
    /// 提交成功的条目数。
    /// </summary>
    public int Succeeded { get; init; }

    /// <summary>
    /// 提交失败的条目数。
    /// </summary>
    public int Failed { get; init; }

    /// <summary>
    /// 按请求顺序排列的逐项结果。
    /// </summary>
    public IReadOnlyList<BgiQuickRunBatchItemResultDto> Results { get; init; } = [];
}

/// <summary>
/// 批量提交中单个条目的提交结果。
/// </summary>
public sealed class BgiQuickRunBatchItemResultDto
{
    /// <summary>
    /// 该项在请求 runs 中的序号，从 0 开始。
    /// </summary>
    public int Index { get; init; }

    /// <summary>
    /// 请求中填写的条目唯一键。
    /// </summary>
    public string ItemKey { get; init; } = string.Empty;

    /// <summary>
    /// 是否提交成功。
    /// </summary>
    public bool Ok { get; init; }

    /// <summary>
    /// 提交成功时的新运行 ID。
    /// </summary>
    public string? RunId { get; init; }

    /// <summary>
    /// 提交成功时的条目名称。
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// 提交失败时的稳定错误码，取值见错误码说明。
    /// </summary>
    public string? Code { get; init; }

    /// <summary>
    /// 提交失败时的可读原因。
    /// </summary>
    public string? Error { get; init; }
}
