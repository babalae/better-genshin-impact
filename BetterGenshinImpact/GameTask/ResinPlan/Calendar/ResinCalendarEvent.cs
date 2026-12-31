using System;

namespace BetterGenshinImpact.GameTask.ResinPlan.Calendar;

/// <summary>
/// 活动日历收录的活动：只包含会影响体力用法的活动，声明顺序即界面展示顺序。
/// </summary>
public enum ResinCalendarEvent
{
    /// <summary>地脉移涌：地脉花双倍。</summary>
    LeyLineOverflow,

    /// <summary>盛材移涌：天赋与武器突破素材双倍。</summary>
    MaterialOverflow,

    /// <summary>祝圣移涌：圣遗物双倍。</summary>
    BlessingOverflow,

    /// <summary>幽境危战的紊乱爆发期：只有在此期间危战能消耗体力。</summary>
    StygianBurst
}

/// <summary>
/// 一次活动的开放时间。时间为游戏服务器时间，不带时区；在 [Start, End) 内开放。
/// </summary>
/// <param name="Event">活动。</param>
/// <param name="Start">开始时间。</param>
/// <param name="End">结束时间。</param>
public sealed record ResinEventWindow(ResinCalendarEvent Event, DateTime Start, DateTime End)
{
    /// <summary>指定时刻是否开放。</summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>开放时返回 true。</returns>
    public bool Contains(DateTime serverTime) => serverTime >= Start && serverTime < End;

    /// <summary>是否与一段时间有重叠，供日历按天绘制。</summary>
    /// <param name="from">时段开始。</param>
    /// <param name="to">时段结束（不含）。</param>
    /// <returns>有重叠时返回 true。</returns>
    public bool Overlaps(DateTime from, DateTime to) => Start < to && End > from;
}
