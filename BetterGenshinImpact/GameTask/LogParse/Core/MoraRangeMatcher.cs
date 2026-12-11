using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterGenshinImpact.GameTask.LogParse.Core;

/// <summary>
/// 紧凑、无托管字符串开销的札记条目。
/// </summary>
public readonly record struct ActionEntry(long Ticks, int ActionId, int Num);

/// <summary>
/// 基于排序数组 + 二分查找的 O(log N) 摩拉区间匹配器。
/// 彻底替代原版 O(G*N + T*M) 线性扫描与百万次 DateTime.Parse。
/// </summary>
public sealed class MoraRangeMatcher
{
    private readonly ActionEntry[] _entries;

    public int Count => _entries.Length;
    public ReadOnlySpan<ActionEntry> Entries => _entries;

    public MoraRangeMatcher(IEnumerable<ActionItem> items)
    {
        var list = new List<ActionEntry>();
        foreach (var item in items)
        {
            if (item != null && TryParseTimestamp(item.Time, out long ticks))
            {
                list.Add(new ActionEntry(ticks, item.ActionId, item.Num));
            }
        }

        list.Sort(static (a, b) => a.Ticks.CompareTo(b.Ticks));
        _entries = list.ToArray();
    }

    public MoraRangeMatcher(ActionEntry[] sortedEntries)
    {
        // 拷贝并校验外部数组，调用方之后的修改不能破坏二分查找顺序。
        _entries = sortedEntries.Where(e => (ulong)e.Ticks <= (ulong)DateTime.MaxValue.Ticks)
            .OrderBy(e => e.Ticks).ToArray();
    }

    /// <summary>
    /// 在 O(log N + K) 内查询 [start + delay, end + delay] 的摩拉聚合结果。
    /// 通过偏移查询窗口替代修改原始时间戳字符串。
    /// </summary>
    public MoraSummary QueryRange(DateTime? start, DateTime? end, int delaySeconds = 0)
    {
        if (_entries.Length == 0 || start == null || end == null)
        {
            return MoraSummary.Empty;
        }

        long delayTicks = delaySeconds * TimeSpan.TicksPerSecond;
        long loTicks = start.Value.Ticks + delayTicks;
        long hiTicks = end.Value.Ticks + delayTicks;
        if (hiTicks < loTicks)
        {
            return MoraSummary.Empty;
        }

        int lo = LowerBound(loTicks);
        int hi = UpperBound(hiTicks);
        if (lo >= hi)
        {
            return MoraSummary.Empty;
        }

        return MoraSummary.Aggregate(_entries.AsSpan(lo, hi - lo), displayOffsetTicks: delayTicks);
    }

    /// <summary>
    /// 按凌晨 4 点自定义日分组统计（单遍扫描，倒序返回最新日期在前）。
    /// </summary>
    public List<MoraSummary> SummarizeByCustomDay(int delaySeconds = 0)
    {
        if (_entries.Length == 0)
        {
            return [];
        }

        long delayTicks = delaySeconds * TimeSpan.TicksPerSecond;
        long fourHoursTicks = 4 * TimeSpan.TicksPerHour;

        var dailyBuckets = new Dictionary<DateOnly, List<ActionEntry>>();
        foreach (ref readonly var entry in _entries.AsSpan())
        {
            long adjusted = entry.Ticks - delayTicks;
            if ((ulong)adjusted > (ulong)DateTime.MaxValue.Ticks || adjusted < fourHoursTicks) continue;
            var day = DateOnly.FromDateTime(new DateTime(adjusted - fourHoursTicks));
            if (!dailyBuckets.TryGetValue(day, out var list))
            {
                list = [];
                dailyBuckets[day] = list;
            }

            list.Add(entry);
        }

        var result = new List<MoraSummary>(dailyBuckets.Count);
        foreach (var day in dailyBuckets.Keys.OrderByDescending(d => d))
        {
            var arr = dailyBuckets[day].ToArray();
            result.Add(MoraSummary.Aggregate(arr, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), delayTicks));
        }

        return result;
    }

    private int LowerBound(long targetTicks)
    {
        int lo = 0;
        int hi = _entries.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_entries[mid].Ticks < targetTicks)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private int UpperBound(long targetTicks)
    {
        int lo = 0;
        int hi = _entries.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_entries[mid].Ticks <= targetTicks)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    public static bool TryParseTimestamp(string? timeStr, out long ticks)
    {
        ticks = 0;
        if (string.IsNullOrEmpty(timeStr))
        {
            return false;
        }

        if (DateTime.TryParseExact(timeStr, ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt))
        {
            ticks = dt.Ticks;
            return true;
        }

        return false;
    }
}
