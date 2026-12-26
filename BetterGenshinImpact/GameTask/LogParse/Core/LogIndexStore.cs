using System;
using System.Globalization;
using System.Security.Cryptography;
using BetterGenshinImpact.Infrastructure.Storage;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using Serilog;
using static BetterGenshinImpact.GameTask.LogParse.LogParse;

namespace BetterGenshinImpact.GameTask.LogParse.Core;

/// <summary>
/// 按日志日期和分卷顺序更新分片索引，只把未结束的组传给后续分卷。
/// </summary>
public static class LogIndexStore
{
    private const int CacheSchemaVersion = 5;

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = false
    };

    private sealed class CachedLogIndex
    {
        public int Version { get; set; }
        // 上游日志发生变化时，重算依赖其未闭合任务的下游分卷。
        public string ParentRevision { get; set; } = string.Empty;
        public LogLineScanner.FileScanResult Scan { get; set; } = new();
    }

    public static string DefaultCacheDirectory => Global.Absolute(@"log\logparse\cache\v2");

    /// <summary>在后台顺序读取分卷，保持跨文件的实例状态。</summary>
    public static Task<List<ConfigGroupEntity>> LoadOrParseFilesAsync(
        IReadOnlyList<(string FileName, string Date)> logFiles,
        string? cacheDirectory = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var groups = new List<ConfigGroupEntity>();
            var carry = new LogLineScanner.FileScanResult();
            string revision = string.Empty;
            foreach (var (path, date) in logFiles.OrderBy(f => f.Date, StringComparer.Ordinal)
                         .ThenBy(f => Path.GetFileNameWithoutExtension(f.FileName), LogParse.FileOrder)
                         .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string key = Digest(Path.GetFullPath(path).ToUpperInvariant() + "|" + date);
                string cachePath = Path.Combine(cacheDirectory ?? DefaultCacheDirectory, key + ".idx.json");
                var cached = ReadCache(cachePath, revision);
                long previousOffset = cached?.ParsedByteOffset ?? -1;
                long? previousStamp = cached?.LastWriteUtcTicks;
                string? previousSample = cached?.SampleHash;
                long? previousSize = cached?.FileSize;
                LogLineScanner.FileScanResult scan;
                try
                {
                    // 扫描器直接修改活跃任务；只有成功读完分卷才能提交这些变更。
                    var snapshot = JsonSerializer.Deserialize<LogLineScanner.FileScanResult>(
                        JsonSerializer.SerializeToUtf8Bytes(carry, CacheJsonOptions), CacheJsonOptions)!;
                    scan = LogLineScanner.ScanFile(path, date, cached, snapshot, cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warning(ex, "跳过无法读取的日志分卷 {LogPath}", path);
                    // 保留缺口前已确认的结果，清空未知活跃状态，让缺口后的分卷等待新组/新任务标记。
                    groups.AddRange(carry.BuildFinalGroups());
                    carry = new LogLineScanner.FileScanResult();
                    revision = Digest(revision + key + "|skipped");
                    continue;
                }
                if (!ReferenceEquals(scan, cached) || previousOffset != scan.ParsedByteOffset ||
                    previousStamp != scan.LastWriteUtcTicks || previousSize != scan.FileSize || previousSample != scan.SampleHash)
                {
                    try
                    {
                        var index = new CachedLogIndex { Version = CacheSchemaVersion, Scan = scan, ParentRevision = revision };
                        AtomicFile.WriteAllText(cachePath, JsonSerializer.Serialize(index, CacheJsonOptions));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 无法写索引仍可展示当前扫描结果。
                    }
                }
                revision = Digest(revision + key + scan.PrefixHash);

                // 结算已经结束或被新组替代的组，只让活跃任务跨分卷续写。
                foreach (var state in scan.Instances.Values)
                {
                    var active = state.ActiveGroupIndex < 0 ? null : state.Groups[state.ActiveGroupIndex];
                    foreach (var group in state.Groups)
                    {
                        if (ReferenceEquals(group, active)) continue;
                        var last = group.ConfigTaskList.LastOrDefault();
                        group.EndDate ??= last?.EndDate ?? last?.StartDate;
                        groups.Add(group);
                    }
                    state.Groups = active == null ? [] : [active];
                    state.ActiveGroupIndex = active == null ? -1 : 0;
                }
                carry = new LogLineScanner.FileScanResult
                {
                    Instances = scan.Instances, CurrentInstance = scan.CurrentInstance, LastTimestamp = scan.LastTimestamp
                };
            }
            groups.AddRange(carry.BuildFinalGroups());
            return groups.OrderBy(g => g.StartDate).ThenBy(g => g.SourceFileDate, StringComparer.Ordinal)
                .ThenBy(g => Path.GetFileNameWithoutExtension(g.SourceFileName), LogParse.FileOrder)
                .ThenBy(g => g.StartLineNumber).ToList();
        }, cancellationToken);
    }

    // 固定长度的路径及依赖链标识。
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>
    /// 同步封装（供遗留调用或测试使用）。
    /// </summary>
    public static List<ConfigGroupEntity> LoadOrParseFiles(
        IReadOnlyList<(string FileName, string Date)> logFiles,
        string? cacheDirectory = null)
    {
        return LoadOrParseFilesAsync(logFiles, cacheDirectory).GetAwaiter().GetResult();
    }

    // 损坏、结构不符和旧版本索引都可以从原始文件重建。
    private static LogLineScanner.FileScanResult? ReadCache(string path, string revision)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var index = JsonSerializer.Deserialize<CachedLogIndex>(stream, CacheJsonOptions);
            if (index?.Version != CacheSchemaVersion || index.ParentRevision != revision ||
                index.Scan?.Instances == null || index.Scan.CurrentInstance == null) return null;
            var scan = index.Scan;
            if (scan.ParsedByteOffset < 0 || scan.ParsedByteOffset > scan.FileSize ||
                scan.ParsedLineCount < 0 || scan.ParsedLineCount > scan.ParsedByteOffset ||
                (scan.ParsedByteOffset == 0) != (scan.ParsedLineCount == 0) ||
                scan.PrefixHash is not { Length: 64 } || !scan.PrefixHash.All(char.IsAsciiHexDigit)) return null;
            foreach (var state in index.Scan.Instances.Values)
            {
                if (state?.Groups == null || state.ActiveGroupIndex < -1 || state.ActiveGroupIndex >= state.Groups.Count ||
                    state.Groups.Any(g => g?.ConfigTaskList == null || g.ConfigTaskList.Any(t =>
                        t?.Fault == null || t.Picks == null || t.ErrorSnippets == null)) ||
                    state.ActiveTaskIndex < -1 || (state.ActiveTaskIndex >= 0 && (state.ActiveGroupIndex < 0 ||
                    state.ActiveTaskIndex >= state.Groups[state.ActiveGroupIndex].ConfigTaskList.Count))) return null;
            }
            return index.Scan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 按需读取指定日期日志文件某行前后的原始文本上下文（用于前端异常抽屉诊断）。
    /// </summary>
    public static List<(int LineNumber, string Text)> ReadLogContext(
        string logFolder,
        string fileDate,
        int targetLineNumber,
        int radius = 15,
        string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        var result = new List<(int, string)>();
        if (!DateOnly.TryParseExact(fileDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || targetLineNumber <= 0 || radius < 0)
        {
            return result;
        }

        string compactDate = fileDate.Replace("-", "");
        fileName ??= $"better-genshin-impact{compactDate}.log";
        if (!LogParse.IsLogFileName(fileName)) return result;
        string filePath = Path.Combine(logFolder, fileName);
        if (!File.Exists(filePath))
        {
            return result;
        }

        int startLine = Math.Max(1, targetLineNumber - radius);
        long endLine = (long)targetLineNumber + radius;

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 32768, FileOptions.SequentialScan);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            int current = 0;
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current++;
                if (current >= startLine && current <= endLine)
                {
                    result.Add((current, line));
                }

                if (current >= endLine)
                {
                    break;
                }
            }
            if (current < targetLineNumber) result.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 忽略读取异常
        }

        return result;
    }
}
