using System.Collections.Generic;

namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 一份已保存的普通计划（Pulonia 计划）的概要。
/// </summary>
public sealed class BgiPlanDto
{
    /// <summary>
    /// 计划 ID。
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// 计划名称。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 计划说明。
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// 计划用途：General（普通计划）或 OneDragon（一条龙）。
    /// </summary>
    public required string Purpose { get; init; }

    /// <summary>
    /// 计划内容修订号；保存成功后递增。
    /// </summary>
    public long Revision { get; init; }

    /// <summary>
    /// 计划指定的运行账户 ID；为空表示跟随游戏里登录的账户。
    /// </summary>
    public string? AccountId { get; init; }

    /// <summary>
    /// 计划默认战斗队伍 ID；为空时使用外层计划或全局默认队伍。
    /// </summary>
    public string? CombatTeamId { get; init; }

    /// <summary>
    /// 计划内叶子任务的数量。
    /// </summary>
    public int TaskCount { get; init; }

    /// <summary>
    /// 计划内的定时与热键触发器。
    /// </summary>
    public IReadOnlyList<BgiPlanTriggerDto> Triggers { get; init; } = [];
}

/// <summary>
/// 计划内的定时或热键触发器配置。
/// </summary>
public sealed class BgiPlanTriggerDto
{
    /// <summary>
    /// 触发器 ID。
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// 触发入口：Schedule（定时）或 Hotkey（热键）。
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// 是否启用。
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// 触发器展示文本：定时为日程的普通话描述，热键为快捷键。
    /// </summary>
    public required string DisplayText { get; init; }

    /// <summary>
    /// 五段 Cron 表达式；仅定时触发器使用。
    /// </summary>
    public string? Cron { get; init; }

    /// <summary>
    /// 快捷键文本；仅热键触发器使用。
    /// </summary>
    public string? Hotkey { get; init; }

    /// <summary>
    /// 可选的编辑树节点 ID；为空时运行整个计划。
    /// </summary>
    public string? TargetTaskId { get; init; }
}
