using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 快速运行条目搜索结果。
/// </summary>
public sealed class BgiQuickRunSearchResultDto
{
    /// <summary>
    /// 搜索文字；按分类浏览时为 null。
    /// </summary>
    public string? Query { get; init; }

    /// <summary>
    /// 分类；按搜索文字查找时为 null。
    /// </summary>
    public string? Category { get; init; }

    /// <summary>
    /// 本机是否有可用的脚本仓库。
    /// </summary>
    public bool HasRepository { get; init; }

    /// <summary>
    /// 匹配到的可运行条目。
    /// </summary>
    public IReadOnlyList<BgiQuickRunItemDto> Items { get; init; } = [];
}
