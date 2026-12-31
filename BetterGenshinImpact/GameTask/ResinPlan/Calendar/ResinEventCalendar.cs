using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.ResinPlan.Calendar;

/// <summary>
/// 体力活动日历：移涌活动使用已公布的时间，紊乱爆发期按版本周期推算。纯计算，不联网、不操作游戏。
/// </summary>
public sealed class ResinEventCalendar
{
    /// <summary>推算紊乱爆发期的起点：幽境危战首次开放（5.7 版本第 8 天 10:00）。</summary>
    private static readonly DateTime BurstAnchor = new(2025, 6, 25, 10, 0, 0);

    /// <summary>
    /// 版本周期。自 5.7 至 7.3 每个版本都是 42 天；若官方调整版本长度，推算会偏移，需要更新起点。
    /// 实际运行仍以游戏活动页的识别结果为准，偏移只影响日历与预览。
    /// </summary>
    private static readonly TimeSpan VersionCycle = TimeSpan.FromDays(42);

    /// <summary>紊乱爆发期时长：第 8 天 10:00 至第 18 天 03:59。</summary>
    private static readonly TimeSpan BurstDuration = new(9, 17, 59, 0);

    /// <summary>随程序内置的移涌活动时间，离线或 wiki 不可用时使用；来源为原神 WIKI（BWIKI）活动页。</summary>
    public static ResinEventCalendar BuiltIn { get; } = new(
    [
        Week(ResinCalendarEvent.LeyLineOverflow, 2026, 2, 16),
        Week(ResinCalendarEvent.MaterialOverflow, 2026, 3, 30),
        Week(ResinCalendarEvent.LeyLineOverflow, 2026, 5, 11),
        Week(ResinCalendarEvent.LeyLineOverflow, 2026, 8, 3),
        Week(ResinCalendarEvent.MaterialOverflow, 2026, 9, 14),
        Week(ResinCalendarEvent.BlessingOverflow, 2026, 10, 26),
        Week(ResinCalendarEvent.LeyLineOverflow, 2026, 12, 7)
    ]);

    /// <summary>移涌活动的开放时间，按开始时间排序。</summary>
    private readonly IReadOnlyList<ResinEventWindow> _overflows;

    /// <summary>建立日历。</summary>
    /// <param name="overflows">移涌活动的开放时间。</param>
    public ResinEventCalendar(IEnumerable<ResinEventWindow> overflows)
        => _overflows = overflows.OrderBy(window => window.Start).ToArray();

    /// <summary>用联网取得的移涌活动时间补充日历；同一活动同一天开始的以新数据为准。</summary>
    /// <param name="overflows">联网取得的移涌活动时间。</param>
    /// <returns>合并后的日历。</returns>
    public ResinEventCalendar Merge(IEnumerable<ResinEventWindow> overflows)
        => new(overflows.Concat(_overflows).DistinctBy(window => (window.Event, window.Start.Date)));

    /// <summary>正在进行或即将开始的一期。</summary>
    /// <param name="kind">活动。</param>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>开放时间；移涌活动没有已公布的后续安排时为 null。</returns>
    public ResinEventWindow? FindCurrentOrNext(ResinCalendarEvent kind, DateTime serverTime)
        => kind == ResinCalendarEvent.StygianBurst
            ? Burst(serverTime) is var burst && burst.End > serverTime ? burst : Burst(serverTime + VersionCycle)
            : _overflows.FirstOrDefault(window => window.Event == kind && window.End > serverTime);

    /// <summary>最近一次已经结束的一期。</summary>
    /// <param name="kind">移涌活动。</param>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>开放时间；没有记录时为 null。</returns>
    public ResinEventWindow? FindPrevious(ResinCalendarEvent kind, DateTime serverTime)
        => _overflows.LastOrDefault(window => window.Event == kind && window.End <= serverTime);

    /// <summary>判断一段时间内活动是否开放，供日历按天绘制。</summary>
    /// <param name="kind">活动。</param>
    /// <param name="from">时段开始。</param>
    /// <param name="to">时段结束（不含）。</param>
    /// <returns>有重叠时返回 true。</returns>
    public bool IsOpen(ResinCalendarEvent kind, DateTime from, DateTime to)
        => kind == ResinCalendarEvent.StygianBurst
            ? Burst(to).Overlaps(from, to)
            : _overflows.Any(window => window.Event == kind && window.Overlaps(from, to));

    /// <summary>
    /// 生成指定时刻的活动报告，格式与活动页识别结果相同；日历不知道今日已领次数，按当天双倍都还没有领取计算。
    /// </summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>活动报告。</returns>
    public ResinPlanEventReport CreateReport(DateTime serverTime)
    {
        var report = new ResinPlanEventReport
        {
            Recognized = true,
            StygianBurst = Burst(serverTime).Contains(serverTime) ? StygianBurstState.Active : StygianBurstState.Ended
        };
        foreach (var window in _overflows.Where(window => window.Contains(serverTime)))
        {
            report.Overflows.Add(new ResinPlanOverflowStatus
            {
                Event = window.Event switch
                {
                    ResinCalendarEvent.LeyLineOverflow => ResinPlanOverflowEvent.LeyLineOverflow,
                    ResinCalendarEvent.MaterialOverflow => ResinPlanOverflowEvent.MaterialOverflow,
                    _ => ResinPlanOverflowEvent.BlessingOverflow
                },
                RemainingClaims = ResinPlanBudget.OverflowDailyClaims,
                DailyClaims = ResinPlanBudget.OverflowDailyClaims
            });
        }

        return report;
    }

    /// <summary>取不晚于指定时刻开始的最近一期紊乱爆发期。</summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>推算的开放时间。</returns>
    private static ResinEventWindow Burst(DateTime serverTime)
    {
        var start = BurstAnchor + Math.Floor((serverTime - BurstAnchor) / VersionCycle) * VersionCycle;
        return new ResinEventWindow(ResinCalendarEvent.StygianBurst, start, start + BurstDuration);
    }

    /// <summary>移涌活动固定开放 7 天：当天 04:00 至第 8 天 03:59。</summary>
    /// <param name="kind">移涌活动。</param>
    /// <param name="year">开始年份。</param>
    /// <param name="month">开始月份。</param>
    /// <param name="day">开始日期。</param>
    /// <returns>开放时间。</returns>
    private static ResinEventWindow Week(ResinCalendarEvent kind, int year, int month, int day)
    {
        var start = new DateTime(year, month, day, 4, 0, 0);
        return new ResinEventWindow(kind, start, start.AddDays(7).AddMinutes(-1));
    }
}
