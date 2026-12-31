using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 同步脚本仓库的结果。
/// </summary>
public sealed class BgiQuickRunRepositorySyncResultDto
{
    /// <summary>
    /// 尝试同步的远程仓库数量。
    /// </summary>
    public int Total { get; init; }

    /// <summary>
    /// 拉到新内容的仓库数量。
    /// </summary>
    public int Updated { get; init; }

    /// <summary>
    /// 同步失败的仓库及原因；全部成功时为空。
    /// </summary>
    public IReadOnlyList<BgiQuickRunRepositoryFailureDto> Failures { get; init; } = [];

    /// <summary>
    /// 重建索引后是否有可用的脚本仓库。
    /// </summary>
    public bool HasRepository { get; init; }
}

/// <summary>
/// 同步失败的脚本仓库。
/// </summary>
public sealed class BgiQuickRunRepositoryFailureDto
{
    /// <summary>
    /// 仓库 ID。
    /// </summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// 仓库名称。
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// 失败原因。
    /// </summary>
    public string Message { get; init; } = string.Empty;
}
