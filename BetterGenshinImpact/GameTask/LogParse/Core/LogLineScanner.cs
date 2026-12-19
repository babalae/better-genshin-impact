using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Text.Json.Serialization;
using System.Text;
using static BetterGenshinImpact.GameTask.LogParse.LogParse;
using static BetterGenshinImpact.GameTask.LogParse.LogParse.ConfigGroupEntity;

namespace BetterGenshinImpact.GameTask.LogParse.Core;

/// <summary>
/// 零正则、基于 ReadOnlySpan&lt;char&gt; 的流式日志扫描器。
/// 单遍扫描文件，支持多实例隔离、错误上下文摘录与当日文件断点续读。
/// </summary>
public static class LogLineScanner
{
    // 扫描和合并任务共用同一异常摘要上限。
    internal const int MaxErrorSnippetsPerTask = 5;
    private const int StreamBufferSize = 65536;

    // 常用前缀与字面量常量（避免重复分配）
    private const string PrefixConfigGroup = "配置组 \"";
    private const string MarkerConfigGroupLoaded = "\" 加载完成，共";
    private const string SuffixConfigGroupEnded = "\" 执行结束";
    private const string PrefixStartPathing = "→ 开始执行地图追踪任务: \"";
    private const string PrefixStartJs = "→ 开始执行JS脚本: \"";
    private const string PrefixTaskEnded = "→ 脚本执行结束: \"";
    private const string PrefixPick = "交互或拾取：\"";
    private const string PrefixTeleportRetry = "传送失败，重试 ";
    private const string PrefixScriptException = "执行脚本时发生异常: \"";

    public sealed class InstanceParseState
    {
        public string InstanceId { get; set; } = string.Empty;
        public DateTime? LastHeaderTime { get; set; }
        public bool LastHeaderWasError { get; set; }
        public List<ConfigGroupEntity> Groups { get; set; } = [];
        public int ActiveGroupIndex { get; set; } = -1;
        public int ActiveTaskIndex { get; set; } = -1;
        public int LastTeleportRetryN { get; set; }
    }

    public sealed class FileScanResult
    {
        // 已提交前缀摘要及最近的日志头，用于确认续读位置和识别跨零点。
        [JsonRequired]
        public string PrefixHash { get; set; } = string.Empty;
        public DateTime? LastTimestamp { get; set; }
        public string FileDate { get; set; } = string.Empty;
        public long FileSize { get; set; }
        // 完整历史分卷首尾样本的 SHA256，用于跳过未变化的前缀。
        public string SampleHash { get; set; } = string.Empty;
        public long LastWriteUtcTicks { get; set; }
        [JsonRequired]
        public long ParsedByteOffset { get; set; }
        [JsonRequired]
        public int ParsedLineCount { get; set; }
        public string CurrentInstance { get; set; } = string.Empty;
        public Dictionary<string, InstanceParseState> Instances { get; set; } = new(StringComparer.Ordinal);

        public List<ConfigGroupEntity> BuildFinalGroups()
        {
            var result = new List<ConfigGroupEntity>();
            foreach (var state in Instances.Values)
            {
                foreach (var g in state.Groups)
                {
                    // 展示时补齐结束时间，保留扫描状态供下次追加。
                    var last = g.ConfigTaskList.LastOrDefault();
                    if (g.EndDate == null && last != null)
                    {
                        result.Add(new ConfigGroupEntity
                        {
                            Name = g.Name, InstanceId = g.InstanceId, StartDate = g.StartDate,
                            EndDate = last.EndDate ?? last.StartDate, SourceFileDate = g.SourceFileDate, SourceFileName = g.SourceFileName,
                            StartLineNumber = g.StartLineNumber, ConfigTaskList = g.ConfigTaskList
                        });
                        continue;
                    }
                    result.Add(g);
                }
            }

            return result.OrderBy(g => g.StartDate).ThenBy(g => g.StartLineNumber).ToList();
        }
    }

    /// <summary>
    /// 流式扫描日志文件；若提供 previousState 且文件仅追加写入，则从 ParsedByteOffset 增量续读。
    /// </summary>
    public static FileScanResult ScanFile(
        string filePath,
        string fileDateStr,
        FileScanResult? previousState = null)
    {
        return ScanFile(filePath, fileDateStr, previousState, new FileScanResult(), default);
    }

    // 以打开时长度为快照，只在收到 LF 后解码和提交行。摘要验证也覆盖同长度、同时间的替换。
    internal static FileScanResult ScanFile(string filePath, string fileDateStr, FileScanResult? cached,
        FileScanResult initial, CancellationToken cancellationToken)
    {
        var fileDate = DateOnly.ParseExact(fileDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        long lastWriteTicks = File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks;
        var today = DateTime.Today;
        bool historical = fileDate < DateOnly.FromDateTime(today) &&
            new DateTime(lastWriteTicks, DateTimeKind.Utc).ToLocalTime() < today;
        string sampleHash = historical ? HashFileEnds(stream, length) : string.Empty;
        // 仅已完整提交且长度、时间、抽样均相同的历史卷可以直接复用。
        if (historical && cached?.FileDate == fileDateStr && cached.ParsedByteOffset == length &&
            cached.FileSize == length && cached.LastWriteUtcTicks == lastWriteTicks && cached.SampleHash == sampleHash)
            return cached;

        byte[] buffer = new byte[StreamBufferSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var result = initial;
        if (cached != null && cached.FileDate == fileDateStr && cached.ParsedByteOffset >= 0
            && cached.ParsedByteOffset <= length)
        {
            // 不依赖文件名、大小或修改时间判断“仅追加”。
            while (stream.Position < cached.ParsedByteOffset)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = (int)Math.Min(buffer.Length, cached.ParsedByteOffset - stream.Position);
                stream.ReadExactly(buffer.AsSpan(0, count));
                hash.AppendData(buffer, 0, count);
            }
            if (Convert.ToHexString(hash.GetCurrentHash()) == cached.PrefixHash)
                result = cached;
            else
            {
                stream.Position = 0;
                hash.GetHashAndReset();
            }
        }

        result.FileDate = fileDateStr;
        result.FileSize = length;
        result.LastWriteUtcTicks = lastWriteTicks;
        result.SampleHash = sampleHash;
        string fileName = Path.GetFileName(filePath);
        // 从尾部找到最后一个换行，超长的未写完末行也不进入内存。
        long start = stream.Position;
        long end = length;
        while (end > start)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(end - start, buffer.Length);
            stream.Position = end - count;
            stream.ReadExactly(buffer.AsSpan(0, count));
            int lastLf = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count);
            end -= count;
            if (lastLf >= 0)
            {
                end += lastLf + 1;
                break;
            }
        }
        stream.Position = start;
        using var partial = new MemoryStream();
        while (stream.Position < end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, end - stream.Position);
            stream.ReadExactly(buffer.AsSpan(0, count));
            int offset = 0;
            while (offset < count)
            {
                int lf = Array.IndexOf(buffer, (byte)'\n', offset, count - offset);
                if (lf < 0)
                {
                    partial.Write(buffer, offset, count - offset);
                    break;
                }
                var bytes = buffer.AsSpan(offset, lf - offset);
                if (partial.Length > 0)
                {
                    partial.Write(bytes);
                    bytes = partial.GetBuffer().AsSpan(0, checked((int)partial.Length));
                }
                hash.AppendData(bytes);
                hash.AppendData(buffer, lf, 1);
                result.ParsedByteOffset += bytes.Length + 1L;
                if (result.ParsedLineCount == 0 && bytes.StartsWith(Encoding.UTF8.Preamble))
                    bytes = bytes[Encoding.UTF8.Preamble.Length..];
                ProcessLine(result, Encoding.UTF8.GetString(bytes).AsSpan().TrimEnd('\r'), fileDate, fileName);
                partial.SetLength(0);
                offset = lf + 1;
            }
        }
        result.PrefixHash = Convert.ToHexString(hash.GetCurrentHash());
        return result;
    }

    // 各取首尾最多 4 KiB。短文件只读一次，并为后续完整前缀校验复位。
    private static string HashFileEnds(FileStream stream, long length)
    {
        const int sampleSize = 4096;
        int head = (int)Math.Min(length, sampleSize);
        int tail = (int)Math.Min(length - head, sampleSize);
        Span<byte> sample = stackalloc byte[head + tail];
        stream.ReadExactly(sample[..head]);
        stream.Position = length - tail;
        stream.ReadExactly(sample[head..]);
        stream.Position = 0;
        return Convert.ToHexString(SHA256.HashData(sample));
    }

    // 文件流与内存入口共用实例选择、午夜换日及正文处理。
    internal static void ProcessLine(FileScanResult result, ReadOnlySpan<char> line, DateOnly fileDate, string fileName)
    {
        result.ParsedLineCount++;
        if (line.IsEmpty) return;
        if (line[0] == '[' && TryParseLogHeader(line, fileDate, out var ts, out var instance, out bool error))
        {
            if (!instance.IsEmpty && !instance.SequenceEqual(result.CurrentInstance))
                result.CurrentInstance = instance.ToString();
            if (result.LastTimestamp is { } last && last.Date >= ts.Date)
            {
                ts = last.Date + ts.TimeOfDay;
                // 容忍并发日志的轻微乱序，晚间跳到次日凌晨才推进日期。
                if (last - ts > TimeSpan.FromHours(12) && ts.Date < DateTime.MaxValue.Date)
                    ts = ts.AddDays(1);
                else if (ts - last > TimeSpan.FromDays(1) - TimeSpan.FromMinutes(1) && DateOnly.FromDateTime(ts) > fileDate)
                    ts = ts.AddDays(-1);
            }
            if (result.LastTimestamp == null || ts > result.LastTimestamp) result.LastTimestamp = ts;
            var state = GetOrCreateState(result.Instances, result.CurrentInstance);
            state.LastHeaderTime = ts;
            state.LastHeaderWasError = error;
        }
        else
        {
            var state = GetOrCreateState(result.Instances, result.CurrentInstance);
            ProcessBodyLine(line, state, result.FileDate, fileName, result.ParsedLineCount);
        }
    }

    private static InstanceParseState GetOrCreateState(
        Dictionary<string, InstanceParseState> map,
        string instanceId)
    {
        if (!map.TryGetValue(instanceId, out var state))
        {
            state = new InstanceParseState { InstanceId = instanceId };
            map[instanceId] = state;
        }

        return state;
    }

    /// <summary>
    /// 零分配解析日志头行：[HH:mm:ss.fff] [LVL] [Primary:S1:P123:T456]
    /// </summary>
    public static bool TryParseLogHeader(
        ReadOnlySpan<char> line,
        DateOnly fileDate,
        out DateTime timestamp,
        out ReadOnlySpan<char> instanceId,
        out bool isError)
    {
        timestamp = default;
        instanceId = ReadOnlySpan<char>.Empty;
        isError = false;

        // 最小合法头: [00:00:00.0] [INF]
        if (line.Length < 18 || line[0] != '[' || line[3] != ':' || line[6] != ':' || line[9] != '.')
        {
            return false;
        }

        int hh = ParseTwoDigits(line[1], line[2]);
        int mm = ParseTwoDigits(line[4], line[5]);
        int ss = ParseTwoDigits(line[7], line[8]);
        if (hh < 0 || hh > 23 || mm < 0 || mm > 59 || ss < 0 || ss > 59)
        {
            return false;
        }

        int closeTime = line.IndexOf(']');
        if (closeTime < 11 || line[10..closeTime].ContainsAnyExceptInRange('0', '9') || closeTime + 2 >= line.Length || line[closeTime + 1] != ' ' || line[closeTime + 2] != '[')
        {
            return false;
        }

        int levelStart = closeTime + 3;
        int levelEnd = line[levelStart..].IndexOf(']');
        if (levelEnd <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> levelSpan = line.Slice(levelStart, levelEnd);
        isError = levelSpan.SequenceEqual("ERR") || levelSpan.SequenceEqual("FTL");

        // 可选的第三段实例标识: [Primary:S1:P11084:T1796175197411] 或 [WebView(小号]A):S1:P22:T2]
        int afterLevel = levelStart + levelEnd + 1;
        if (afterLevel + 2 < line.Length && line[afterLevel] == ' ' && line[afterLevel + 1] == '[')
        {
            int instStart = afterLevel + 2;
            int searchPos = instStart;
            while (searchPos < line.Length)
            {
                int relClose = line[searchPos..].IndexOf(']');
                if (relClose < 0)
                {
                    break;
                }

                int closeIdx = searchPos + relClose;
                if (closeIdx > instStart && (closeIdx + 1 == line.Length || line[closeIdx + 1] == ' '))
                {
                    ReadOnlySpan<char> candidate = line.Slice(instStart, closeIdx - instStart);
                    if (IsValidInstanceId(candidate))
                    {
                        instanceId = candidate;
                        break;
                    }
                }

                searchPos = closeIdx + 1;
            }
        }

        timestamp = fileDate.ToDateTime(new TimeOnly(hh, mm, ss));
        return true;
    }

    private static int ParseTwoDigits(char c1, char c2)
    {
        int d1 = c1 - '0';
        int d2 = c2 - '0';
        if ((uint)d1 > 9 || (uint)d2 > 9)
        {
            return -1;
        }

        return d1 * 10 + d2;
    }

    private static bool IsValidInstanceId(ReadOnlySpan<char> span)
    {
        // 从右读固定数字后缀，实例名内部可以包含冒号、括号、右方括号和非 ASCII 字符。
        foreach (char tag in "TPS")
        {
            int digits = span.Length;
            while (digits > 0 && char.IsAsciiDigit(span[digits - 1])) digits--;
            if (digits == span.Length || digits < 2 || span[digits - 1] != tag || span[digits - 2] != ':')
                return false;
            span = span[..(digits - 2)];
        }

        int nameStart = span.IndexOf('(');
        if (nameStart >= 0)
        {
            if (span[^1] != ')') return false;
            foreach (char c in span[nameStart..])
                if (char.IsControl(c)) return false;
            span = span[..nameStart];
        }
        if (span.IsEmpty || !char.IsAsciiLetter(span[0])) return false;
        foreach (char c in span)
            if (!char.IsAsciiLetterOrDigit(c)) return false;
        return true;
    }

    private static void ProcessBodyLine(
        ReadOnlySpan<char> line,
        InstanceParseState state,
        string fileDateStr,
        string fileName,
        int lineNumber)
    {
        char first = line[0];

        // 分支 A：配置组开始 / 结束
        if (first == '配' && line.StartsWith(PrefixConfigGroup, StringComparison.Ordinal))
        {
            int loadedIdx = line.IndexOf(MarkerConfigGroupLoaded, StringComparison.Ordinal);
            if (loadedIdx > PrefixConfigGroup.Length)
            {
                string groupName = line.Slice(PrefixConfigGroup.Length, loadedIdx - PrefixConfigGroup.Length).ToString();
                var group = new ConfigGroupEntity
                {
                    Name = groupName,
                    InstanceId = state.InstanceId,
                    SourceFileName = fileName,
                    StartDate = state.LastHeaderTime,
                    SourceFileDate = fileDateStr,
                    StartLineNumber = lineNumber
                };
                state.Groups.Add(group);
                state.ActiveGroupIndex = state.Groups.Count - 1;
                state.ActiveTaskIndex = -1;
                state.LastTeleportRetryN = 0;
                return;
            }

            if (state.ActiveGroupIndex >= 0 && line.Length >= PrefixConfigGroup.Length + SuffixConfigGroupEnded.Length && line.EndsWith(SuffixConfigGroupEnded, StringComparison.Ordinal))
            {
                var activeGroup = state.Groups[state.ActiveGroupIndex];
                ReadOnlySpan<char> nameSpan = line.Slice(
                    PrefixConfigGroup.Length,
                    line.Length - PrefixConfigGroup.Length - SuffixConfigGroupEnded.Length);

                // 字面量比对，彻底避免原版正则注入 Bug
                if (nameSpan.SequenceEqual(activeGroup.Name.AsSpan()))
                {
                    activeGroup.EndDate = state.LastHeaderTime;
                    state.ActiveGroupIndex = -1;
                    state.ActiveTaskIndex = -1;
                    state.LastTeleportRetryN = 0;
                }
            }

            return;
        }

        // 不在任何配置组内，直接忽略
        if (state.ActiveGroupIndex < 0)
        {
            return;
        }

        var groupEntity = state.Groups[state.ActiveGroupIndex];

        // 分支 B：任务开始 / 结束（均以 '→' 开头）
        if (first == '→')
        {
            if (TryExtractQuotedAfterPrefix(line, PrefixStartPathing, out var taskNameSpan)
                || TryExtractQuotedAfterPrefix(line, PrefixStartJs, out taskNameSpan))
            {
                var task = new ConfigTask
                {
                    Name = taskNameSpan.ToString(),
                    SourceFileName = fileName,
                    StartDate = state.LastHeaderTime,
                    SourceFileDate = fileDateStr,
                    StartLineNumber = lineNumber
                };
                groupEntity.ConfigTaskList.Add(task);
                state.ActiveTaskIndex = groupEntity.ConfigTaskList.Count - 1;
                state.LastTeleportRetryN = 0;
                return;
            }

            if (state.ActiveTaskIndex >= 0 && line.StartsWith(PrefixTaskEnded, StringComparison.Ordinal))
            {
                var activeTask = groupEntity.ConfigTaskList[state.ActiveTaskIndex];
                ReadOnlySpan<char> afterPrefix = line[PrefixTaskEnded.Length..];
                if (afterPrefix.StartsWith(activeTask.Name.AsSpan(), StringComparison.Ordinal)
                    && afterPrefix.Length > activeTask.Name.Length
                    && afterPrefix[activeTask.Name.Length] == '"')
                {
                    activeTask.EndDate = state.LastHeaderTime;
                    state.ActiveTaskIndex = -1;
                    state.LastTeleportRetryN = 0;
                }
            }

            return;
        }

        // 不在任何任务内，直接忽略
        if (state.ActiveTaskIndex < 0)
        {
            return;
        }

        var configTask = groupEntity.ConfigTaskList[state.ActiveTaskIndex];

        // 分支 C：交互或拾取
        if (first == '交' && TryExtractQuotedAfterPrefix(line, PrefixPick, out var pickSpan))
        {
            configTask.AddPick(pickSpan.ToString());
            return;
        }

        // 分支 D：故障/异常快速检测
        if (first == '战' && line.SequenceEqual("战斗超时结束"))
        {
            configTask.Fault.BattleTimeoutCount++;
            AddErrorSnippet(configTask, fileName, lineNumber, line);
            return;
        }

        if (first == '疑' && line.SequenceEqual("疑似卡死，尝试脱离..."))
        {
            configTask.Fault.StuckCount++;
            AddErrorSnippet(configTask, fileName, lineNumber, line);
            return;
        }

        if (first == '传' && line.StartsWith(PrefixTeleportRetry, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> rest = line[PrefixTeleportRetry.Length..];
            int spaceIdx = rest.IndexOf(' ');
            if (spaceIdx > 0 && int.TryParse(rest[..spaceIdx], out int retryN) && retryN > 0)
            {
                // 同轮递增取差值，新一轮重计数则累加，修复原版直接覆盖 Bug
                if (retryN > state.LastTeleportRetryN)
                {
                    configTask.Fault.TeleportFailCount += (retryN - state.LastTeleportRetryN);
                }
                else
                {
                    configTask.Fault.TeleportFailCount += retryN;
                }

                state.LastTeleportRetryN = retryN;
                AddErrorSnippet(configTask, fileName, lineNumber, line);
            }

            return;
        }

        if (first == '执' && line.StartsWith(PrefixScriptException, StringComparison.Ordinal))
        {
            configTask.Fault.ErrCount++;
            AddErrorSnippet(configTask, fileName, lineNumber, line);
            return;
        }

        if (line.EndsWith("前往七天神像复活", StringComparison.Ordinal))
        {
            configTask.Fault.ReviveCount++;
            AddErrorSnippet(configTask, fileName, lineNumber, line);
            return;
        }

        if (line.EndsWith("重试一次路线或放弃此路线！", StringComparison.Ordinal))
        {
            configTask.Fault.RetryCount++;
            AddErrorSnippet(configTask, fileName, lineNumber, line);
            return;
        }

        if (line.Contains("此追踪脚本未正常走完！", StringComparison.Ordinal))
        {
            configTask.Fault.PathingSuccessEnd = false;
            AddErrorSnippet(configTask, fileName, lineNumber, line);
            return;
        }

        // 记录带有 [ERR] 头的正文摘要（便于前端一键排错，不改变既有 ErrCount 口径）
        if (state.LastHeaderWasError && configTask.ErrorSnippets.Count < MaxErrorSnippetsPerTask)
        {
            AddErrorSnippet(configTask, fileName, lineNumber, line);
        }
    }

    private static bool TryExtractQuotedAfterPrefix(
        ReadOnlySpan<char> line,
        string prefix,
        out ReadOnlySpan<char> extracted)
    {
        extracted = ReadOnlySpan<char>.Empty;
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> rest = line[prefix.Length..];
        int endQuote = rest.IndexOf('"');
        if (endQuote <= 0)
        {
            return false;
        }

        extracted = rest[..endQuote];
        return true;
    }

    private static void AddErrorSnippet(ConfigTask task, string fileName, int lineNumber, ReadOnlySpan<char> line)
    {
        if (task.FirstErrorLineNumber == 0)
        {
            task.FirstErrorLineNumber = lineNumber;
            task.FirstErrorFileName = fileName;
        }

        if (task.ErrorSnippets.Count >= MaxErrorSnippetsPerTask)
        {
            return;
        }

        string text = line.Length > 180 ? string.Concat(line[..180], "...") : line.ToString();
        task.ErrorSnippets.Add($"L{lineNumber}: {text}");
    }
}
