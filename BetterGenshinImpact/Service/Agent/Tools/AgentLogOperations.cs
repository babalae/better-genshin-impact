using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BetterGenshinImpact.Service.Agent.Tools;

/// <summary>日志级别。</summary>
public enum AgentLogLevel
{
    /// <summary>调试。</summary>
    Debug,

    /// <summary>信息。</summary>
    Information,

    /// <summary>警告。</summary>
    Warning,

    /// <summary>错误。</summary>
    Error
}

/// <summary>读取日志的参数。</summary>
/// <param name="Date">日期。</param>
/// <param name="From">开始时间。</param>
/// <param name="To">结束时间。</param>
/// <param name="MinimumLevel">最低级别。</param>
/// <param name="Keyword">关键字。</param>
/// <param name="Limit">最多返回的条数。</param>
public sealed record ReadLogsRequest(
    [property: Description("日期，格式 2026-01-31；不填则为今天")] string? Date = null,
    [property: Description("开始时间，格式 22:46 或 22:46:21")] string? From = null,
    [property: Description("结束时间，格式同上")] string? To = null,
    [property: Description("最低级别")] AgentLogLevel MinimumLevel = AgentLogLevel.Information,
    [property: Description("只返回含有这段文字的日志，不区分大小写")] string? Keyword = null,
    [property: Description("最多返回最后多少条，默认 80，上限 200")] int Limit = 80);

/// <summary>读取日志文件的操作，只供助手使用。对外接口的 logs.list 只有本次启动后的日志，这里可以读到以前的。</summary>
/// <param name="directory">日志目录。</param>
public sealed partial class AgentLogOperations(string directory)
{
    /// <summary>日志文件名中日期之前的部分，与 App 中的设置一致。</summary>
    private const string FilePrefix = "better-genshin-impact";

    /// <summary>最多返回的条数。</summary>
    private const int MaxLimit = 200;

    /// <summary>单条日志最多保留的长度，异常的调用栈可能很长。</summary>
    private const int MaxEntryLength = 1500;

    /// <summary>读取日志。</summary>
    [ExternalOperation("logs.read", ExternalAccessLevel.Read, "读取 BetterGI 的日志文件，按时间从旧到新；日志保留最近 21 天。先用较小的范围或关键字查找，再按时间读取前后内容")]
    public string Read(ReadLogsRequest request, CancellationToken ct)
    {
        // 1. 找到当天的文件；超过大小上限时会有带序号的后续文件
        var date = request.Date is null ? DateOnly.FromDateTime(DateTime.Now)
            : DateOnly.TryParse(request.Date, CultureInfo.InvariantCulture, out var parsedDate) ? parsedDate
            : throw new ArgumentException("date 的格式应为 2026-01-31。");
        var files = Directory.Exists(directory)
            ? Directory.GetFiles(directory, $"{FilePrefix}{date:yyyyMMdd}*.log").Order(StringComparer.Ordinal).ToArray()
            : [];
        if (files.Length == 0)
        {
            var dates = Directory.Exists(directory)
                ? Directory.GetFiles(directory, FilePrefix + "*.log").Select(file => Path.GetFileNameWithoutExtension(file)[FilePrefix.Length..]).Order().ToArray()
                : [];
            throw new KeyNotFoundException($"{date:yyyy-MM-dd} 没有日志。有日志的日期：{string.Join('、', dates)}");
        }

        // 2. 筛选，只保留最后若干条
        var from = ParseTime(request.From, nameof(request.From)) ?? TimeOnly.MinValue;
        var to = ParseTime(request.To, nameof(request.To)) ?? TimeOnly.MaxValue;
        var limit = Math.Clamp(request.Limit, 1, MaxLimit);
        var matches = new Queue<string>();
        var count = 0;
        foreach (var entry in files.SelectMany(ReadEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Time < from || entry.Time > to || entry.Level < request.MinimumLevel
                || request.Keyword is { Length: > 0 } keyword && !entry.Text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            count++;
            matches.Enqueue(entry.Text.Length > MaxEntryLength ? entry.Text[..MaxEntryLength] + "…" : entry.Text);
            if (matches.Count > limit)
            {
                matches.Dequeue();
            }
        }

        return count == 0 ? "没有符合条件的日志。"
            : $"{date:yyyy-MM-dd} 共 {count} 条{(count > limit ? $"，以下是最后 {limit} 条" : string.Empty)}\n" + string.Join('\n', matches);
    }

    /// <summary>一条日志。</summary>
    /// <param name="Time">时间。</param>
    /// <param name="Level">级别。</param>
    /// <param name="Text">整理后的内容。</param>
    private sealed record Entry(TimeOnly Time, AgentLogLevel Level, string Text);

    /// <summary>逐条读取一个日志文件；程序正在写入时也能读取。</summary>
    private static IEnumerable<Entry> ReadEntries(string filePath)
    {
        using var reader = new StreamReader(new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        Match? header = null;
        var body = new StringBuilder();
        while (true)
        {
            var line = reader.ReadLine();
            var next = line is null ? null : HeaderPattern().Match(line);
            if (next is { Success: false })
            {
                // 日志内容和异常，去掉条目之间的空行
                if (header is not null && line!.Length > 0)
                {
                    body.Append(' ').AppendLine(line);
                }

                continue;
            }

            // 遇到下一条或文件结尾，输出上一条
            if (header is not null)
            {
                yield return CreateEntry(header, body.ToString().TrimEnd());
                body.Clear();
            }

            if (next is null)
            {
                yield break;
            }

            header = next;
        }
    }

    /// <summary>由标题行和内容建立一条日志；去掉主程序的标识，它几乎每条都相同。</summary>
    private static Entry CreateEntry(Match header, string body)
    {
        var level = header.Groups["level"].Value switch
        {
            "VRB" or "DBG" => AgentLogLevel.Debug,
            "INF" => AgentLogLevel.Information,
            "WRN" => AgentLogLevel.Warning,
            _ => AgentLogLevel.Error
        };
        var instance = header.Groups["instance"].Value;
        instance = instance.StartsWith("Primary:", StringComparison.Ordinal) ? string.Empty : $"[{instance.Split(':')[0]}] ";
        // 类名只保留最后一段，仍可用来搜索源码
        var source = header.Groups["source"].Value.Split('.')[^1];
        return new Entry(TimeOnly.ParseExact(header.Groups["time"].Value, "HH:mm:ss.fff", CultureInfo.InvariantCulture), level,
            $"[{header.Groups["time"].Value}] [{header.Groups["level"].Value}] {instance}{source}:{body}");
    }

    /// <summary>解析时间；没有填写时为 null。</summary>
    private static TimeOnly? ParseTime(string? text, string name)
        => string.IsNullOrWhiteSpace(text) ? null
            : TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out var time) ? time
            : throw new ArgumentException($"{name} 的格式应为 22:46 或 22:46:21。");

    /// <summary>匹配每条日志的标题行，格式见 App 中的 outputTemplate。</summary>
    [GeneratedRegex(@"^\[(?<time>\d\d:\d\d:\d\d\.\d{3})\] \[(?<level>\w{3})\] \[(?<instance>[^\]]*)\] (?<source>.*)$")]
    private static partial Regex HeaderPattern();
}
