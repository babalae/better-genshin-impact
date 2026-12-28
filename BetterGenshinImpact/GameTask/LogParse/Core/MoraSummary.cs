using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterGenshinImpact.GameTask.LogParse.Core;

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
