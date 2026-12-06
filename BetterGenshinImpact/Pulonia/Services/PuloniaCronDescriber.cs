using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 把五段 Cron 翻译成普通话描述，用于卡片摘要、执行预览和 Cron 输入框下方的“含义”提示。
/// 能识别为简单日程时给出简洁说法；其余按字段逐项说明。只用于展示，不参与调度。
/// </summary>
public static class PuloniaCronDescriber
{
    /// <summary>描述 Cron；表达式无效时原样返回，不抛出异常。</summary>
    /// <param name="cron">五段 Cron 表达式。</param>
    public static string Describe(string? cron)
    {
        var expression = cron?.Trim() ?? "";
        try
        {
            // 先完整校验，避免为非法表达式给出看似合理的描述
            _ = new PuloniaCronExpression(expression);
        }
        catch (FormatException)
        {
            return expression;
        }

        if (PuloniaSimpleSchedule.TryParse(expression, out var simple))
            return simple.Describe();

        var fields = expression.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var date = DescribeDate(fields[2], fields[3], fields[4]);
        var time = DescribeTime(fields[0], fields[1]);
        // “每天 每 30 分钟”读起来重复，日期不限且时间本身以“每”开头时省略日期
        return date == "每天" && time.StartsWith('每') ? time : date + " " + time;
    }

    /// <summary>描述日期部分：月份、日期和星期；都不限时为“每天”。</summary>
    private static string DescribeDate(string day, string month, string weekday)
    {
        var parts = new List<string>();
        if (month != "*")
            parts.Add("每年" + DescribeField(month, "月", "个月"));
        if (day != "*")
            parts.Add((month == "*" ? "每月" : "") + DescribeField(day, "日", "天"));
        if (weekday != "*")
            parts.Add((day != "*" ? "且为" : "每") + DescribeWeekdayField(weekday));
        return parts.Count == 0 ? "每天" : string.Join(" ", parts);
    }

    /// <summary>描述时间部分；分和时都只是数字列表且组合不多时直接列出时刻。</summary>
    private static string DescribeTime(string minute, string hour)
    {
        if (TryPlainList(minute, out var minutes) && TryPlainList(hour, out var hours) && minutes.Count * hours.Count <= 6)
            return string.Join("、", hours.SelectMany(h => minutes.Select(m => $"{h:D2}:{m:D2}")));
        // 小时不限：直接说分钟的节奏，例如“每分钟”“每 30 分钟”
        if (hour == "*" && minute == "*")
            return "每分钟";
        if (hour == "*" && minute.StartsWith("*/", StringComparison.Ordinal) && !minute.Contains(','))
            return $"每 {minute[2..]} 分钟";
        var hourText = hour == "*" ? "每小时" : DescribeField(hour, "点", "小时");
        var minuteText = minute == "*" ? "每分钟" : TryPlainList(minute, out _) ? "第 " + DescribeField(minute, " 分", "分钟") : DescribeField(minute, " 分", "分钟");
        return hourText + "，" + minuteText;
    }

    /// <summary>描述星期字段，数字转换为“周一”等名称。</summary>
    private static string DescribeWeekdayField(string field)
    {
        var parts = field.Split(',').Select(item =>
        {
            var step = item.Split('/');
            var range = step[0].Split('-');
            var text = step[0] == "*" ? "周"
                : range.Length == 2 ? Name(range[0]) + "至" + Name(range[1])
                : Name(range[0]);
            return step.Length == 2 ? $"{text}（每隔 {step[1]} 天）" : text;
        });
        return string.Join("、", parts);

        static string Name(string value) => PuloniaSimpleSchedule.WeekdayName(int.Parse(value) % 7);
    }

    /// <summary>
    /// 通用字段描述：*/N 为“每 N 单位”，a-b 为范围，a/N 为“从 a 起每 N 单位”，列表用顿号连接。
    /// </summary>
    /// <param name="field">已通过校验的 Cron 字段。</param>
    /// <param name="suffix">数值后缀，例如“点”“日”。</param>
    /// <param name="unit">间隔单位，例如“小时”“天”。</param>
    private static string DescribeField(string field, string suffix, string unit)
    {
        var parts = field.Split(',').Select(item =>
        {
            var step = item.Split('/');
            var range = step[0].Split('-');
            var baseText = step[0] == "*" ? ""
                : range.Length == 2 ? $"{range[0]}—{range[1]}{suffix}"
                : $"{range[0]}{suffix}";
            if (step.Length == 1)
                return baseText;
            return step[0] == "*" ? $"每 {step[1]} {unit}"
                : range.Length == 2 ? $"{baseText}每 {step[1]} {unit}"
                : $"从 {baseText}起每 {step[1]} {unit}";
        });
        return string.Join("、", parts);
    }

    /// <summary>判断字段是否只由逗号分隔的数字组成。</summary>
    private static bool TryPlainList(string field, out List<int> values)
    {
        values = [];
        foreach (var item in field.Split(','))
        {
            if (!int.TryParse(item, out var value) || item.Any(c => !char.IsAsciiDigit(c)))
                return false;
            values.Add(value);
        }
        values.Sort();
        return true;
    }
}
