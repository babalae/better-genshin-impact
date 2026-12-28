using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 快速运行条目信息，供外部 AI 了解能运行什么以及当前能否运行。
/// </summary>
public sealed class BgiQuickRunItemDto
{
    /// <summary>
    /// 条目唯一键，启动运行时使用，例如 <c>talent:笃行</c>。
    /// </summary>
    public required string Key { get; init; }

    /// <summary>
    /// 条目种类，如 Talent、Boss、Specialty、Script。
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// 界面标题，通常是材料名称。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 来源说明，例如秘境、首领或怪物名称。
    /// </summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>
    /// 任务目标：秘境名称、首领名称或独立任务类型；路线和脚本为空。
    /// </summary>
    public string? Target { get; init; }

    /// <summary>
    /// 自动任务是否支持。
    /// </summary>
    public bool IsSupported { get; init; }

    /// <summary>
    /// 是否由地图追踪路线执行。
    /// </summary>
    public bool IsRoute { get; init; }

    /// <summary>
    /// 是否由自动秘境执行。
    /// </summary>
    public bool IsDomain { get; init; }

    /// <summary>
    /// 能否运行：Ready、NeedsConfirm、NeedsRepository、Open 或 Unavailable。
    /// </summary>
    public required string Availability { get; init; }

    /// <summary>
    /// 状态说明，例如“可跑 4/6 条，约 30 个”“今天开放”。
    /// </summary>
    public required string StatusText { get; init; }

    /// <summary>
    /// 仍要运行时的确认说明；不需要确认时为 null。
    /// </summary>
    public string? ConfirmText { get; init; }

    /// <summary>
    /// 条目将使用的队伍说明；不使用队伍的条目为 null。
    /// </summary>
    public string? Team { get; init; }

    /// <summary>
    /// 可以选择的路线方案；不是路线或仓库里没有路线时为空。
    /// </summary>
    public IReadOnlyList<BgiQuickRunRouteOptionDto> RouteOptions { get; init; } = [];
}
