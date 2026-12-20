using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.Common.Reward;

/// <summary>
/// 秘境轮换掉落中的一组材料。每个天赋书或武器材料秘境有三组：第 1 组周一、周四开放，第 2 组周二、周五，
/// 第 3 组周三、周六，周日全部开放。
/// </summary>
/// <param name="DomainName">秘境名称。</param>
/// <param name="DomainType">秘境类型。</param>
/// <param name="Group">第几组，1 到 3；周日和限时全开时也是自动秘境的奖励序号。</param>
/// <param name="Items">该组的材料名称，按稀有度从低到高。</param>
public sealed record DomainDropGroup(string DomainName, RewardDomainType DomainType, int Group, IReadOnlyList<string> Items)
{
    /// <summary>该组在指定服务器时间是否开放；凌晨 4 点换日。</summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>是否开放。</returns>
    public bool IsOpen(DateTimeOffset serverTime) => GetOpenGroup(serverTime) is not { } open || open == Group;

    /// <summary>距离下次开放还有几天，今天开放时为 0。</summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>天数，0 到 2。</returns>
    public int GetDaysUntilOpen(DateTimeOffset serverTime)
    {
        var days = 0;
        while (!IsOpen(serverTime.AddDays(days))) days++;
        return days;
    }

    /// <summary>指定服务器时间开放第几组。</summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>组序号；周日全部开放时为 null。</returns>
    public static int? GetOpenGroup(DateTimeOffset serverTime) => serverTime.AddHours(-4).DayOfWeek switch
    {
        DayOfWeek.Sunday => null,
        DayOfWeek.Monday or DayOfWeek.Thursday => 1,
        DayOfWeek.Tuesday or DayOfWeek.Friday => 2,
        _ => 3
    };
}
