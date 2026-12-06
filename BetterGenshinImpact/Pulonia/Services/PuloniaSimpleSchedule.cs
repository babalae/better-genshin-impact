using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>简单日程的重复方式。</summary>
public enum PuloniaSimpleRepeat
{
    /// <summary>每天固定时间。</summary>
    Daily,
    /// <summary>每周选定的几天，固定时间。</summary>
    Weekly,
    /// <summary>每月固定日期和时间。</summary>
    Monthly,
    /// <summary>每隔固定小时数，从指定时间起循环。</summary>
    EveryHours
}

/// <summary>
/// 面向普通用户的简单日程：“重复方式 + 时间”。
/// 它只是 Cron 的一种友好表示，与 Cron 双向转换、不单独持久化：调度器和存储仍只认 Cron；
/// 打开已有触发器时，能被识别的 Cron 回到简单设置，其余保持 Cron 模式。
/// </summary>
public sealed class PuloniaSimpleSchedule
{
    /// <summary>“每隔几小时”的可选值，只提供能整除 24 的值，保证跨天后节奏不变。</summary>
    public static IReadOnlyList<int> IntervalHourOptions { get; } = [1, 2, 3, 4, 6, 8, 12];

    /// <summary>星期按周一在前的展示顺序（Cron 数值，0 为周日）。</summary>
    public static IReadOnlyList<int> WeekdayDisplayOrder { get; } = [1, 2, 3, 4, 5, 6, 0];

    /// <summary>重复方式。</summary>
    public PuloniaSimpleRepeat Repeat { get; set; }

    /// <summary>执行的小时；“每隔几小时”时为起始小时。</summary>
    public int Hour { get; set; } = 4;

    /// <summary>执行的分钟。</summary>
    public int Minute { get; set; }

    /// <summary>每周执行的星期集合，0 为周日。</summary>
    public HashSet<int> Weekdays { get; set; } = [1];

    /// <summary>每月执行的日期，没有该日期的月份跳过。</summary>
    public int MonthDay { get; set; } = 1;

    /// <summary>“每隔几小时”的间隔。</summary>
    public int IntervalHours { get; set; } = 6;

    /// <summary>转换为调度器使用的五段 Cron；每周未选择任何一天时抛出 <see cref="FormatException"/>。</summary>
    public string ToCron()
    {
        var m = Minute.ToString(CultureInfo.InvariantCulture);
        var h = Hour.ToString(CultureInfo.InvariantCulture);
        switch (Repeat)
        {
            case PuloniaSimpleRepeat.Weekly:
                if (Weekdays.Count == 0)
                    throw new FormatException("请至少选择一天。");
                // 七天全选等价于每天，写成更简洁的 *
                return Weekdays.Count >= 7 ? $"{m} {h} * * *" : $"{m} {h} * * {FormatWeekdays(Weekdays)}";
            case PuloniaSimpleRepeat.Monthly:
                return $"{m} {h} {MonthDay.ToString(CultureInfo.InvariantCulture)} * *";
            case PuloniaSimpleRepeat.EveryHours:
                if (IntervalHours <= 1)
                    return $"{m} * * * *";
                // 起始小时取余后作为步长起点：N 能整除 24，所以每天的执行时刻固定
                var start = Hour % IntervalHours;
                var interval = IntervalHours.ToString(CultureInfo.InvariantCulture);
                return start == 0 ? $"{m} */{interval} * * *" : $"{m} {start.ToString(CultureInfo.InvariantCulture)}/{interval} * * *";
            default:
                return $"{m} {h} * * *";
        }
    }

    /// <summary>用普通话描述日程，例如“每天 04:00”“每周一、周三 04:00”。</summary>
    public string Describe()
    {
        var time = $"{Hour:D2}:{Minute:D2}";
        return Repeat switch
        {
            PuloniaSimpleRepeat.Weekly when Weekdays.Count >= 7 => "每天 " + time,
            PuloniaSimpleRepeat.Weekly => "每" + DescribeWeekdays(Weekdays) + " " + time,
            PuloniaSimpleRepeat.Monthly => $"每月 {MonthDay} 日 {time}",
            PuloniaSimpleRepeat.EveryHours => DescribeEveryHours(),
            _ => "每天 " + time
        };
    }

    /// <summary>
    /// 尝试把 Cron 识别为简单日程；只识别能无损往返的写法：
    /// “分 时 * * *”、“分 时 * * 星期列表”、“分 时 日 * *”、“分 */N * * *”或“分 S/N * * *”（N 整除 24，S &lt; N）。
    /// </summary>
    /// <param name="cron">五段 Cron 表达式。</param>
    /// <param name="schedule">识别结果。</param>
    public static bool TryParse(string? cron, [NotNullWhen(true)] out PuloniaSimpleSchedule? schedule)
    {
        schedule = null;
        if (string.IsNullOrWhiteSpace(cron))
            return false;
        var fields = cron.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // 月份必须不限，分钟必须是单个数字
        if (fields.Length != 5 || fields[3] != "*" || !TryNumber(fields[0], 0, 59, out var minute))
            return false;

        // 1. 每隔几小时：小时为 * / */N / S/N，日期与星期都不限
        if (fields[2] == "*" && fields[4] == "*" && TryParseHourStep(fields[1], out var start, out var interval))
        {
            schedule = new PuloniaSimpleSchedule
            {
                Repeat = PuloniaSimpleRepeat.EveryHours, Hour = start, Minute = minute, IntervalHours = interval
            };
            return true;
        }

        // 其余方式都要求固定的单个小时
        if (!TryNumber(fields[1], 0, 23, out var hour))
            return false;

        // 2. 每月固定日期：星期不限
        if (fields[2] != "*")
        {
            if (fields[4] != "*" || !TryNumber(fields[2], 1, 31, out var day))
                return false;
            schedule = new PuloniaSimpleSchedule { Repeat = PuloniaSimpleRepeat.Monthly, Hour = hour, Minute = minute, MonthDay = day };
            return true;
        }

        // 3. 每天
        if (fields[4] == "*")
        {
            schedule = new PuloniaSimpleSchedule { Repeat = PuloniaSimpleRepeat.Daily, Hour = hour, Minute = minute };
            return true;
        }

        // 4. 每周选定的几天；七天全选也视为每天
        if (!TryParseWeekdays(fields[4], out var weekdays))
            return false;
        schedule = new PuloniaSimpleSchedule
        {
            Repeat = weekdays.Count >= 7 ? PuloniaSimpleRepeat.Daily : PuloniaSimpleRepeat.Weekly,
            Hour = hour, Minute = minute, Weekdays = weekdays
        };
        return true;
    }

    /// <summary>星期名称，0 为周日。</summary>
    public static string WeekdayName(int value) => value switch
    {
        1 => "周一", 2 => "周二", 3 => "周三", 4 => "周四", 5 => "周五", 6 => "周六", _ => "周日"
    };

    /// <summary>
    /// 按周一在前描述星期集合：连续三天及以上合并为“周一至周五”，其余用顿号分隔。
    /// </summary>
    /// <param name="weekdays">星期集合，0 为周日。</param>
    public static string DescribeWeekdays(IReadOnlyCollection<int> weekdays)
    {
        var ordered = WeekdayDisplayOrder.Where(weekdays.Contains).ToList();
        var parts = new List<string>();
        for (var i = 0; i < ordered.Count;)
        {
            // 在周一优先的顺序中寻找连续段
            var j = i;
            while (j + 1 < ordered.Count && DisplayIndex(ordered[j + 1]) == DisplayIndex(ordered[j]) + 1)
                j++;
            if (j - i >= 2)
                parts.Add(WeekdayName(ordered[i]) + "至" + WeekdayName(ordered[j]));
            else
                for (var k = i; k <= j; k++)
                    parts.Add(WeekdayName(ordered[k]));
            i = j + 1;
        }
        return string.Join("、", parts);
    }

    /// <summary>描述“每隔几小时”：一天内次数不多时列出全部时刻。</summary>
    private string DescribeEveryHours()
    {
        if (IntervalHours <= 1)
            return Minute == 0 ? "每小时整点" : $"每小时的 {Minute:D2} 分";
        var start = Hour % IntervalHours;
        var count = 24 / IntervalHours;
        if (count > 6)
            return $"每 {IntervalHours} 小时（从 {start:D2}:{Minute:D2} 起）";
        var times = Enumerable.Range(0, count).Select(index => $"{start + index * IntervalHours:D2}:{Minute:D2}");
        return $"每 {IntervalHours} 小时（{string.Join("、", times)}）";
    }

    /// <summary>星期在周一优先顺序中的位置。</summary>
    private static int DisplayIndex(int weekday) => weekday == 0 ? 6 : weekday - 1;

    /// <summary>按 Cron 数值顺序输出星期，连续三天及以上写成范围，例如 1-5。</summary>
    private static string FormatWeekdays(IEnumerable<int> weekdays)
    {
        var ordered = weekdays.Select(value => value % 7).Distinct().Order().ToList();
        var parts = new List<string>();
        for (var i = 0; i < ordered.Count;)
        {
            var j = i;
            while (j + 1 < ordered.Count && ordered[j + 1] == ordered[j] + 1)
                j++;
            if (j - i >= 2)
                parts.Add($"{ordered[i]}-{ordered[j]}");
            else
                for (var k = i; k <= j; k++)
                    parts.Add(ordered[k].ToString(CultureInfo.InvariantCulture));
            i = j + 1;
        }
        return string.Join(",", parts);
    }

    /// <summary>识别小时步长：* 视为每 1 小时，*/N 从 0 点起，S/N 从 S 点起（要求 S &lt; N）。</summary>
    private static bool TryParseHourStep(string field, out int start, out int interval)
    {
        start = 0;
        interval = 1;
        if (field == "*")
            return true;
        var parts = field.Split('/');
        if (parts.Length != 2 || !TryNumber(parts[1], 1, 24, out interval) || !IntervalHourOptions.Contains(interval))
            return false;
        if (parts[0] == "*")
            return true;
        return TryNumber(parts[0], 0, 23, out start) && start < interval;
    }

    /// <summary>识别只由数字和范围组成的星期列表（0—7，7 等同于周日）。</summary>
    private static bool TryParseWeekdays(string field, out HashSet<int> weekdays)
    {
        weekdays = [];
        foreach (var item in field.Split(','))
        {
            var range = item.Split('-');
            if (range.Length == 1 && TryNumber(range[0], 0, 7, out var single))
                weekdays.Add(single % 7);
            else if (range.Length == 2 && TryNumber(range[0], 0, 7, out var from) && TryNumber(range[1], 0, 7, out var to) && from <= to)
                for (var value = from; value <= to; value++)
                    weekdays.Add(value % 7);
            else
                return false;
        }
        return weekdays.Count > 0;
    }

    /// <summary>解析有界的非负十进制整数。</summary>
    private static bool TryNumber(string value, int min, int max, out int result)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= min && result <= max;
}
