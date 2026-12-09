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
/// 单遍聚合产出的不可变摩拉统计摘要（O(1) 字段读取，零重复 LINQ）。
/// </summary>
public sealed class MoraSummary
{
    public string Name { get; init; } = string.Empty;
    public int SmallMonsterCount { get; init; }
    public int SmallMonsterMora { get; init; }
    public string SmallMonsterDetails { get; init; } = string.Empty;
    public string LastSmallTime { get; init; } = string.Empty;

    public int EliteCount { get; init; }
    public int EliteGameCount { get; init; }
    public int EliteMora { get; init; }
    public string EliteDetails { get; init; } = string.Empty;
    public string LastEliteTime { get; init; } = string.Empty;

    public int TotalMonsterMora => SmallMonsterMora + EliteMora;
    public int EmergencyBonusMora { get; init; }
    public int EmergencyBonusCount { get; init; }
    public string EmergencyBonusText => FormatCappedBonus(EmergencyBonusMora, EmergencyBonusCount);

    public int ChestRewardMora { get; init; }
    public int ChestRewardCount { get; init; }
    public string ChestRewardText => FormatCappedBonus(ChestRewardMora, ChestRewardCount);

    public int AllMora { get; init; }
    public int OtherMora => AllMora - TotalMonsterMora;

    public static readonly MoraSummary Empty = new();

    private static string FormatCappedBonus(int total, int count)
    {
        if (count == 0)
        {
            return string.Empty;
        }

        return count >= 10 ? total.ToString() : $"{total}({count}/10)";
    }

    public static MoraSummary Aggregate(ReadOnlySpan<ActionEntry> slice, string name = "", long displayOffsetTicks = 0)
    {
        if (slice.IsEmpty)
        {
            return string.IsNullOrEmpty(name) ? Empty : new MoraSummary { Name = name };
        }

        int smallCount = 0;
        int smallMora = 0;
        long lastSmallTicks = -1;
        Dictionary<int, int>? smallBuckets = null;

        int eliteCount = 0;
        int eliteGameCount = 0;
        int eliteMora = 0;
        long lastEliteTicks = -1;
        Dictionary<int, int>? eliteBuckets = null;

        int emergencyMora = 0;
        int emergencyCount = 0;
        int chestMora = 0;
        int chestCount = 0;
        int allMora = 0;

        foreach (ref readonly var item in slice)
        {
            allMora += item.Num;
            switch (item.ActionId)
            {
                case 37: // 击杀怪物
                    if (item.Num >= 200)
                    {
                        eliteCount++;
                        eliteMora += item.Num;
                        eliteGameCount += item.Num >= 3000 ? 3 : item.Num >= 1200 ? 2 : 1;
                        if (item.Ticks > lastEliteTicks)
                        {
                            lastEliteTicks = item.Ticks;
                        }

                        eliteBuckets ??= new Dictionary<int, int>(8);
                        eliteBuckets[item.Num] = eliteBuckets.TryGetValue(item.Num, out int ec) ? ec + 1 : 1;
                    }
                    else
                    {
                        smallCount++;
                        smallMora += item.Num;
                        if (item.Ticks > lastSmallTicks)
                        {
                            lastSmallTicks = item.Ticks;
                        }

                        int bucketKey = item.Num / 10;
                        smallBuckets ??= new Dictionary<int, int>(8);
                        smallBuckets[bucketKey] = smallBuckets.TryGetValue(bucketKey, out int sc) ? sc + 1 : 1;
                    }
                    break;

                case 28: // 突发事件
                    emergencyMora += item.Num;
                    emergencyCount++;
                    break;

                case 39: // 宝箱奖励
                    chestMora += item.Num;
                    chestCount++;
                    break;
            }
        }

        return new MoraSummary
        {
            Name = name,
            SmallMonsterCount = smallCount,
            SmallMonsterMora = smallMora,
            SmallMonsterDetails = FormatBuckets(smallBuckets),
            LastSmallTime = lastSmallTicks >= 0
                ? new DateTime(lastSmallTicks - displayOffsetTicks).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : string.Empty,
            EliteCount = eliteCount,
            EliteGameCount = eliteGameCount,
            EliteMora = eliteMora,
            EliteDetails = FormatBuckets(eliteBuckets),
            LastEliteTime = lastEliteTicks >= 0
                ? new DateTime(lastEliteTicks - displayOffsetTicks).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : string.Empty,
            EmergencyBonusMora = emergencyMora,
            EmergencyBonusCount = emergencyCount,
            ChestRewardMora = chestMora,
            ChestRewardCount = chestCount,
            AllMora = allMora
        };
    }

    private static string FormatBuckets(Dictionary<int, int>? buckets)
    {
        if (buckets == null || buckets.Count == 0)
        {
            return string.Empty;
        }

        if (buckets.Count == 1)
        {
            var kv = buckets.First();
            return $"{kv.Key}*{kv.Value}";
        }

        var keys = buckets.Keys.ToArray();
        Array.Sort(keys);
        var parts = new string[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            parts[i] = $"{keys[i]}*{buckets[keys[i]]}";
        }

        return string.Join(", ", parts);
    }
}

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
