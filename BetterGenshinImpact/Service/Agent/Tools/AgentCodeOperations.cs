using BetterGenshinImpact.Service.Agent.Source;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BetterGenshinImpact.Service.Agent.Tools;

/// <summary>搜索源码的参数。</summary>
/// <param name="Query">要找的内容。</param>
/// <param name="IsRegex">是否为正则表达式。</param>
/// <param name="Path">路径中包含的文字。</param>
/// <param name="Limit">最多返回的条数。</param>
public sealed record SearchCodeRequest(
    [property: Description("要找的文字，不区分大小写；适合直接搜日志原文、设置名称、类名")] string Query,
    [property: Description("query 是否为正则表达式")] bool IsRegex = false,
    [property: Description("只搜索路径中含有这段文字的文件，例如 AutoDomain 或 .xaml")] string? Path = null,
    [property: Description("最多返回多少条，默认 30，上限 50")] int Limit = 30);

/// <summary>读取源码的参数。</summary>
/// <param name="Path">文件路径。</param>
/// <param name="StartLine">开始行。</param>
/// <param name="EndLine">结束行。</param>
public sealed record ReadCodeRequest(
    [property: Description("文件路径，取自 code_search 或 code_list；只写文件名也可以")] string Path,
    [property: Description("开始行，从 1 开始")] int StartLine = 1,
    [property: Description("结束行；不填则读到最多允许的行数，一次最多 200 行")] int? EndLine = null);

/// <summary>列出源码目录的参数。</summary>
/// <param name="Directory">目录。</param>
public sealed record ListCodeRequest(
    [property: Description("目录路径，例如 BetterGenshinImpact/GameTask；不填则列出最上层")] string? Directory = null);

/// <summary>阅读当前版本源码的操作，只供助手使用。返回带行号的文字，比 JSON 更省篇幅。</summary>
public sealed class AgentCodeOperations
{
    /// <summary>搜索最多返回的条数。</summary>
    private const int MaxMatches = 50;

    /// <summary>一次最多读取的行数。</summary>
    private const int MaxReadLines = 200;

    /// <summary>单行最多保留的长度。</summary>
    private const int MaxLineLength = 300;

    /// <summary>正则表达式匹配一行的最长时间，避免有问题的表达式长时间占用处理器。</summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>搜索源码。</summary>
    [ExternalOperation("code.search", ExternalAccessLevel.Read, "在 BetterGI 当前版本的源码中搜索，返回文件、行号和该行内容")]
    public string Search(SearchCodeRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new ArgumentException("query 不能为空。");
        }

        var regex = request.IsRegex ? new Regex(request.Query, RegexOptions.IgnoreCase, RegexTimeout) : null;
        var limit = Math.Clamp(request.Limit, 1, MaxMatches);
        var result = new StringBuilder();
        var count = 0;
        using var archive = AgentSourceArchive.Open();
        foreach (var file in archive.Files.Where(file => request.Path is null || file.Path.Contains(NormalizePath(request.Path), StringComparison.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var (number, line) in file.ReadLines().Index())
            {
                if (!(regex?.IsMatch(line) ?? line.Contains(request.Query, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (++count > limit)
                {
                    return result.Append("还有更多结果没有列出，请用更具体的文字或 path 缩小范围。").ToString();
                }

                result.Append(file.Path).Append(':').Append(number + 1).Append(": ").AppendLine(Shorten(line.Trim()));
            }
        }

        return count == 0 ? "没有找到。" : result.ToString();
    }

    /// <summary>读取源码。</summary>
    [ExternalOperation("code.read", ExternalAccessLevel.Read, "读取 BetterGI 当前版本的一个源码文件，返回带行号的内容")]
    public string Read(ReadCodeRequest request)
    {
        using var archive = AgentSourceArchive.Open();
        var file = Find(archive.Files, request.Path);
        var start = Math.Max(1, request.StartLine);
        var end = Math.Min(request.EndLine ?? int.MaxValue, start + MaxReadLines - 1);
        var lines = file.ReadLines().ToArray();
        if (start > lines.Length)
        {
            throw new ArgumentException($"{file.Path} 只有 {lines.Length} 行。");
        }

        end = Math.Min(end, lines.Length);
        var result = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{file.Path}，第 {start}～{end} 行，共 {lines.Length} 行\n"));
        for (var number = start; number <= end; number++)
        {
            result.Append(number).Append(": ").AppendLine(Shorten(lines[number - 1]));
        }

        return result.ToString();
    }

    /// <summary>列出目录。</summary>
    [ExternalOperation("code.list", ExternalAccessLevel.Read, "列出 BetterGI 当前版本源码的一个目录")]
    public string List(ListCodeRequest request)
    {
        using var archive = AgentSourceArchive.Open();
        var prefix = NormalizePath(request.Directory ?? string.Empty).Trim('/');
        prefix = prefix.Length == 0 ? prefix : prefix + "/";
        var children = archive.Files.Where(file => file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Path[prefix.Length..].Split('/', 2))
            .GroupBy(parts => parts[0], parts => parts.Length > 1)
            .Select(group => group.First() ? $"{group.Key}/（{group.Count()} 个文件）" : group.Key).ToArray();
        return children.Length == 0 ? throw new KeyNotFoundException($"没有目录 {request.Directory}。") : string.Join('\n', children);
    }

    /// <summary>按完整路径查找文件，找不到时按结尾查找。</summary>
    private static AgentSourceFile Find(IReadOnlyList<AgentSourceFile> files, string path)
    {
        path = NormalizePath(path).Trim('/');
        if (files.FirstOrDefault(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } exact)
        {
            return exact;
        }

        var matches = files.Where(file => file.Path.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches switch
        {
            [var file] => file,
            [] => throw new KeyNotFoundException($"没有文件 {path}。"),
            _ => throw new ArgumentException($"有多个同名文件，请写完整路径：{string.Join('、', matches.Select(file => file.Path))}")
        };
    }

    /// <summary>统一使用 / 分隔。</summary>
    private static string NormalizePath(string path) => path.Trim().Replace('\\', '/');

    /// <summary>截断过长的行。</summary>
    private static string Shorten(string line) => line.Length > MaxLineLength ? line[..MaxLineLength] + "…" : line;
}
