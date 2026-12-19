using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.LogParse.Core;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Infrastructure.Temp;
using Wpf.Ui.Violeta.Controls;
using static BetterGenshinImpact.GameTask.LogParse.LogParse.ConfigGroupEntity;

namespace BetterGenshinImpact.GameTask.LogParse
{
    public class LogParse
    {
        private static readonly string _configPath = Global.Absolute(@"log\logparse\config.json");
        private static readonly string _assets_dir = Global.Absolute(@"GameTask\LogParse\Assets");

        private static readonly Regex LogFileNameRegex = new(
            @"^better-genshin-impact([0-9]{8})(?:_[0-9]{3,})*\.log\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // 轮转编号可超过三位，例如 999 后面是 1000。
        internal static readonly StringComparer FileOrder = StringComparer.Create(
            CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

        // 上下文只允许访问日志目录中的标准日志文件。
        internal static bool IsLogFileName(string name) => LogFileNameRegex.IsMatch(name);

        public static string AssetsDirectory => _assets_dir;

        // 保留静态事件，兼容已有订阅方
        public static event Action<string> HtmlGenerationStatusChanged = delegate { };

        private static void NotifyHtmlGenerationStatus(string status)
        {
            HtmlGenerationStatusChanged.Invoke(status);
        }

        /// <summary>
        /// 按日期及分卷顺序在后台扫描，复用已校验的增量索引。
        /// </summary>
        public static Task<List<ConfigGroupEntity>> ParseFileAsync(
            IReadOnlyList<(string FileName, string Date)> logFiles,
            string? cacheDirectory = null,
            CancellationToken cancellationToken = default)
        {
            return LogIndexStore.LoadOrParseFilesAsync(logFiles, cacheDirectory, cancellationToken);
        }

        /// <summary>
        /// 同步入口（兼容既有调用，底层走增量缓存 + Span 扫描器）。
        /// </summary>
        public static List<ConfigGroupEntity> ParseFile(List<(string, string)> logFiles)
        {
            return LogIndexStore.LoadOrParseFiles(logFiles);
        }

        /// <summary>
        /// 兼容从内存行列表解析（用于单元测试或特殊数据源）。
        /// </summary>
        public static List<ConfigGroupEntity> Parse(List<(string, string)> logLines)
        {
            if (logLines.Count == 0)
            {
                return [];
            }

            var scan = new LogLineScanner.FileScanResult();
            foreach (var (line, date) in logLines)
            {
                if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                    continue;
                if (scan.FileDate != date) scan.ParsedLineCount = 0;
                scan.FileDate = date;
                LogLineScanner.ProcessLine(scan, line.AsSpan(), day, $"better-genshin-impact{day:yyyyMMdd}.log");
            }
            return scan.BuildFinalGroups();
        }

        public class ConfigGroupEntity
        {
            // 仅同一运行实例的相邻配置组可以合并。
            public string InstanceId { get; set; } = string.Empty;
            // 即使组的第一个任务在下一卷，也保留真实起点。
            public string SourceFileName { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public DateTime? StartDate { get; set; }
            public DateTime? EndDate { get; set; }
            public string SourceFileDate { get; set; } = string.Empty;
            public int StartLineNumber { get; set; }
            public List<ConfigTask> ConfigTaskList { get; set; } = new();

            public class ConfigTask
            {
                public bool IsMerger { get; set; } = false;
                public string Name { get; set; } = string.Empty;
                public DateTime? StartDate { get; set; }
                public DateTime? EndDate { get; set; }
                public string SourceFileDate { get; set; } = string.Empty;
                public int StartLineNumber { get; set; }
                // 任务起点与首条异常可以在不同的轮转分卷。
                public string SourceFileName { get; set; } = string.Empty;
                public string FirstErrorFileName { get; set; } = string.Empty;
                public int FirstErrorLineNumber { get; set; }
                public Dictionary<string, int> Picks { get; set; } = new();
                public FaultScenario Fault { get; set; } = new();
                public List<string> ErrorSnippets { get; set; } = new();

                public void AddPick(string val)
                {
                    Picks[val] = Picks.TryGetValue(val, out int count) ? count + 1 : 1;
                }

                public class FaultScenario
                {
                    public bool PathingSuccessEnd { get; set; } = true;
                    public int ReviveCount { get; set; } = 0;
                    public int TeleportFailCount { get; set; } = 0;
                    public int StuckCount { get; set; } = 0;
                    public int RetryCount { get; set; } = 0;
                    public int BattleTimeoutCount { get; set; } = 0;
                    public int ErrCount { get; set; } = 0;

                    public bool HasAnyFault =>
                        !PathingSuccessEnd
                        || ReviveCount > 0
                        || TeleportFailCount > 0
                        || StuckCount > 0
                        || RetryCount > 0
                        || BattleTimeoutCount > 0
                        || ErrCount > 0;
                }
            }
        }

        /// <summary>
        /// 看板前端数据传输对象（紧凑 JSON，替代巨型静态 HTML）。
        /// </summary>
        public sealed class DashboardPayload
        {
            public double ParseElapsedMs { get; set; }
            public int ScannedFileCount { get; set; }
            public bool HasMiyousheData { get; set; }
            public string AccountLabel { get; set; } = string.Empty;
            public string SelectedGroupName { get; set; } = string.Empty;
            public List<string> AllGroupNames { get; set; } = [];
            public List<DailyMoraDto> DailyMora { get; set; } = [];
            public List<ConfigGroupDto> Groups { get; set; } = [];
            public List<PickStatDto> TopPicks { get; set; } = [];
            public KpiSummaryDto Kpi { get; set; } = new();
            public LogParseConfig.ScriptGroupLogParseConfig Prefs { get; set; } = new();
        }

        public sealed class KpiSummaryDto
        {
            public int GroupCount { get; set; }
            public int TaskCount { get; set; }
            public int FaultTaskCount { get; set; }
            public double TotalDurationSeconds { get; set; }
            public int TotalPickCount { get; set; }
            public int TotalMonsterMora { get; set; }
            public int TotalEliteGameCount { get; set; }
            public int TotalSmallCount { get; set; }
        }

        public sealed class PickStatDto
        {
            public string Name { get; set; } = string.Empty;
            public int Count { get; set; }
        }

        public sealed class DailyMoraDto
        {
            public string Date { get; set; } = string.Empty;
            public int SmallCount { get; set; }
            public string SmallDetails { get; set; } = string.Empty;
            public string LastSmallTime { get; set; } = string.Empty;
            public int EliteGameCount { get; set; }
            public string EliteDetails { get; set; } = string.Empty;
            public string LastEliteTime { get; set; } = string.Empty;
            public int TotalMonsterMora { get; set; }
            public string EmergencyBonus { get; set; } = string.Empty;
            public string ChestReward { get; set; } = string.Empty;
        }

        public sealed class ConfigGroupDto
        {
            public string Name { get; set; } = string.Empty;
            public string StartTime { get; set; } = string.Empty;
            public string EndTime { get; set; } = string.Empty;
            public double DurationSeconds { get; set; }
            public int FaultTaskCount { get; set; }
            public int SmallCount { get; set; }
            public int EliteGameCount { get; set; }
            public string EliteDetails { get; set; } = string.Empty;
            public int MonsterMora { get; set; }
            public double MoraPerSec { get; set; }
            public List<PickStatDto> Picks { get; set; } = [];
            public List<ConfigTaskDto> Tasks { get; set; } = [];
        }

        public sealed class ConfigTaskDto
        {
            public string Name { get; set; } = string.Empty;
            public bool IsMerger { get; set; }
            public string StartTime { get; set; } = string.Empty;
            public string EndTime { get; set; } = string.Empty;
            public double DurationSeconds { get; set; }
            public string SourceFileDate { get; set; } = string.Empty;
            public int StartLineNumber { get; set; }
            // 抽屉按实际分卷读取上下文。
            public string SourceFileName { get; set; } = string.Empty;
            public string FirstErrorFileName { get; set; } = string.Empty;
            public int FirstErrorLineNumber { get; set; }
            public bool PathingSuccessEnd { get; set; } = true;
            public int ReviveCount { get; set; }
            public int RetryCount { get; set; }
            public int StuckCount { get; set; }
            public int BattleTimeoutCount { get; set; }
            public int TeleportFailCount { get; set; }
            public int ErrCount { get; set; }
            public bool HasFault { get; set; }
            public List<string> ErrorSnippets { get; set; } = [];
            public int SmallCount { get; set; }
            public string SmallDetails { get; set; } = string.Empty;
            public int EliteGameCount { get; set; }
            public string EliteDetails { get; set; } = string.Empty;
            public int MonsterMora { get; set; }
            public double MoraPerSec { get; set; }
            public List<PickStatDto> Picks { get; set; } = [];
        }

        // “近 N 天”涵盖当前游戏日及前 N-1 个游戏日，凌晨四点换日。
        internal static DateTime? FirstGameDay(string range, DateTime now) =>
            int.TryParse(range, out int days) && days is > 0 and <= 3660
                ? now.AddHours(-4).Date.AddDays(1 - days) : null;

        /// <summary>
        /// 构建数据驱动看板所需的紧凑 DTO（全链路 O(T log N)，无字符串 HTML 拼接）。
        /// </summary>
        public static DashboardPayload BuildDashboardPayload(
            List<ConfigGroupEntity> rawGroups,
            GameInfo? gameInfo,
            LogParseConfig.ScriptGroupLogParseConfig prefs,
            string selectedGroupName,
            int scannedFileCount,
            double parseElapsedMs, DateTime? firstGameDay = null)
        {
            var sw = Stopwatch.StartNew();

            var validGroups = rawGroups
                .Where(g => g.ConfigTaskList is { Count: > 0 } && (!firstGameDay.HasValue || g.StartDate >= firstGameDay.Value.AddHours(4)))
                .ToList();

            var allGroupNames = validGroups
                .Select(g => g.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            // 先按完整执行顺序判断相邻关系，再筛选配置组。
            validGroups = validGroups.OrderBy(g => g.StartDate).Reverse().ToList();
            bool IsSelected(ConfigGroupEntity group) => prefs.RangeValue != "CurrentConfig" ||
                string.IsNullOrEmpty(selectedGroupName) || group.Name == selectedGroupName;

            // KPI 只使用真实执行的区间，合并展示行可能包含两次运行之间的空档。
            var selectedRuns = validGroups.Where(IsSelected).ToList();
            var workingGroups = selectedRuns;
            if (prefs.MergerStatsSwitch)
            {
                workingGroups = new ConfigGroupMerger().MergeConfigGroups(validGroups).Where(IsSelected).ToList();
                workingGroups.Reverse();
            }
            int delaySeconds = int.TryParse(prefs.HoeingDelay, out int parsedDelay) ? parsedDelay : 0;
            MoraRangeMatcher? matcher = null;
            if (prefs.HoeingStatsSwitch && gameInfo != null && workingGroups.Count > 0)
            {
                var actionItems = TravelsDiaryDetailManager.loadAllActionItems(gameInfo, TravelsDiaryDetailManager.GetInvolvedMonths(workingGroups, delaySeconds));
                if (actionItems.Count > 0)
                {
                    matcher = new MoraRangeMatcher(actionItems);
                }
            }

            var payload = new DashboardPayload
            {
                ScannedFileCount = scannedFileCount,
                HasMiyousheData = matcher != null,
                AccountLabel = gameInfo != null ? $"{gameInfo.Nickname} ({gameInfo.GameUid})" : string.Empty,
                SelectedGroupName = selectedGroupName,
                AllGroupNames = allGroupNames,
                Prefs = prefs
            };

            if (matcher != null)
            {
                string? cutoff = firstGameDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var day in matcher.SummarizeByCustomDay(delaySeconds))
                {
                    if (cutoff != null && string.CompareOrdinal(day.Name, cutoff) < 0) continue;
                    payload.DailyMora.Add(new DailyMoraDto
                    {
                        Date = day.Name,
                        SmallCount = day.SmallMonsterCount,
                        SmallDetails = day.SmallMonsterDetails,
                        LastSmallTime = day.LastSmallTime,
                        EliteGameCount = day.EliteGameCount,
                        EliteDetails = day.EliteDetails,
                        LastEliteTime = day.LastEliteTime,
                        TotalMonsterMora = day.TotalMonsterMora,
                        EmergencyBonus = day.EmergencyBonusText,
                        ChestReward = day.ChestRewardText
                    });
                }
            }

            var globalPicks = new Dictionary<string, int>(StringComparer.Ordinal);
            var kpi = payload.Kpi;

            kpi.GroupCount = selectedRuns.Count;
            foreach (var run in selectedRuns)
            {
                kpi.TaskCount += run.ConfigTaskList.Count;
                kpi.TotalDurationSeconds += Math.Max(0, (run.EndDate - run.StartDate)?.TotalSeconds ?? 0);
                foreach (var task in run.ConfigTaskList)
                {
                    if (task.Fault.HasAnyFault)
                    {
                        kpi.FaultTaskCount++;
                    }
                }
            }
            if (matcher != null)
            {
                foreach (var (start, end) in GetRunIntervals(selectedRuns))
                {
                    var summary = matcher.QueryRange(start, end, delaySeconds);
                    kpi.TotalMonsterMora += summary.TotalMonsterMora;
                    kpi.TotalEliteGameCount += summary.EliteGameCount;
                    kpi.TotalSmallCount += summary.SmallMonsterCount;
                }
            }
            foreach (var group in workingGroups)
            {
                double groupSec = Math.Max(0, (group.EndDate - group.StartDate)?.TotalSeconds ?? 0);
                var groupMs = matcher?.QueryRange(group.StartDate, group.EndDate, delaySeconds) ?? MoraSummary.Empty;

                var groupDto = new ConfigGroupDto
                {
                    Name = group.Name,
                    StartTime = group.StartDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                    EndTime = group.EndDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                    DurationSeconds = Math.Round(groupSec, 2),
                    SmallCount = groupMs.SmallMonsterCount,
                    EliteGameCount = groupMs.EliteGameCount,
                    EliteDetails = groupMs.EliteDetails,
                    MonsterMora = groupMs.TotalMonsterMora,
                    MoraPerSec = groupSec > 0 ? Math.Round(groupMs.TotalMonsterMora / groupSec, 2) : 0
                };

                var groupPicks = new Dictionary<string, int>(StringComparer.Ordinal);

                foreach (var task in group.ConfigTaskList)
                {
                    double taskSec = Math.Max(0, (task.EndDate - task.StartDate)?.TotalSeconds ?? 0);
                    var taskMs = matcher?.QueryRange(task.StartDate, task.EndDate, delaySeconds) ?? MoraSummary.Empty;
                    bool hasFault = task.Fault.HasAnyFault;
                    if (hasFault)
                    {
                        groupDto.FaultTaskCount++;
                    }

                    foreach (var kv in task.Picks)
                    {
                        groupPicks[kv.Key] = groupPicks.TryGetValue(kv.Key, out int gc) ? gc + kv.Value : kv.Value;
                        globalPicks[kv.Key] = globalPicks.TryGetValue(kv.Key, out int tc) ? tc + kv.Value : kv.Value;
                        kpi.TotalPickCount += kv.Value;
                    }

                    groupDto.Tasks.Add(new ConfigTaskDto
                    {
                        Name = Path.GetFileNameWithoutExtension(task.Name),
                        IsMerger = task.IsMerger,
                        StartTime = task.StartDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                        EndTime = task.EndDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                        DurationSeconds = Math.Round(taskSec, 2),
                        SourceFileDate = task.SourceFileDate,
                        StartLineNumber = task.StartLineNumber,
                        SourceFileName = task.SourceFileName,
                        FirstErrorFileName = task.FirstErrorFileName,
                        FirstErrorLineNumber = task.FirstErrorLineNumber,
                        PathingSuccessEnd = task.Fault.PathingSuccessEnd,
                        ReviveCount = task.Fault.ReviveCount,
                        RetryCount = task.Fault.RetryCount,
                        StuckCount = task.Fault.StuckCount,
                        BattleTimeoutCount = task.Fault.BattleTimeoutCount,
                        TeleportFailCount = task.Fault.TeleportFailCount,
                        ErrCount = task.Fault.ErrCount,
                        HasFault = hasFault,
                        ErrorSnippets = task.ErrorSnippets,
                        SmallCount = taskMs.SmallMonsterCount,
                        SmallDetails = taskMs.SmallMonsterDetails,
                        EliteGameCount = taskMs.EliteGameCount,
                        EliteDetails = taskMs.EliteDetails,
                        MonsterMora = taskMs.TotalMonsterMora,
                        MoraPerSec = taskSec > 0 ? Math.Round(taskMs.TotalMonsterMora / taskSec, 2) : 0,
                        Picks = task.Picks
                            .OrderByDescending(p => p.Value)
                            .Select(p => new PickStatDto { Name = p.Key, Count = p.Value })
                            .ToList()
                    });
                }

                groupDto.Picks = groupPicks
                    .OrderByDescending(p => p.Value)
                    .Select(p => new PickStatDto { Name = p.Key, Count = p.Value })
                    .ToList();

                payload.Groups.Add(groupDto);
            }

            kpi.TotalDurationSeconds = Math.Round(kpi.TotalDurationSeconds, 2);
            payload.TopPicks = globalPicks
                .OrderByDescending(p => p.Value)
                .Take(30)
                .Select(p => new PickStatDto { Name = p.Key, Count = p.Value })
                .ToList();

            sw.Stop();
            payload.ParseElapsedMs = Math.Round(parseElapsedMs + sw.Elapsed.TotalMilliseconds, 2);
            return payload;
        }

        // selectedRuns 按开始时间倒序排列。正序合并闭区间，共用端点的两组也只查一次。
        private static IEnumerable<(DateTime Start, DateTime End)> GetRunIntervals(List<ConfigGroupEntity> selectedRuns)
        {
            (DateTime Start, DateTime End)? pending = null;
            for (int i = selectedRuns.Count - 1; i >= 0; i--)
            {
                var group = selectedRuns[i];
                if (group.StartDate is not { } start || group.EndDate is not { } end || end < start) continue;
                if (pending is { } current && start <= current.End)
                {
                    if (end > current.End) pending = (current.Start, end);
                    continue;
                }
                if (pending.HasValue) yield return pending.Value;
                pending = (start, end);
            }
            if (pending.HasValue) yield return pending.Value;
        }

        public static List<(string FileName, string Date)> GetLogFiles(string folderPath)
        {
            var result = new List<(string FileName, string Date)>();
            if (!Directory.Exists(folderPath))
            {
                return result;
            }

            foreach (var file in Directory.EnumerateFiles(folderPath, "better-genshin-impact*.log"))
            {
                string fileName = Path.GetFileName(file);
                var match = LogFileNameRegex.Match(fileName);
                if (match.Success && DateTime.TryParseExact(
                        match.Groups[1].Value,
                        "yyyyMMdd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out DateTime parsedDate))
                {
                    result.Add((file, parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                }
            }

            return result.OrderBy(f => f.Date, StringComparer.Ordinal).ThenBy(f => Path.GetFileNameWithoutExtension(f.FileName), FileOrder).ToList();
        }

        public static string ConvertSecondsToTime(double totalSeconds)
        {
            if (totalSeconds < 0)
            {
                totalSeconds = 0;
            }

            int hours = (int)(totalSeconds / 3600);
            int minutes = (int)((totalSeconds % 3600) / 60);
            double seconds = totalSeconds % 60;

            var sb = new StringBuilder(16);
            if (hours > 0) sb.Append(hours).Append("小时");
            if (minutes > 0 || hours > 0) sb.Append(minutes).Append("分钟");
            if (seconds > 0 || (hours == 0 && minutes == 0))
            {
                sb.Append(seconds % 1 == 0 ? $"{(int)seconds}秒" : $"{seconds:F2}秒");
            }

            return sb.ToString();
        }

        /// <summary>
        /// 兼容旧版调用：保留方法签名，内部使用 MoraRangeMatcher 加速。
        /// </summary>
        public static string GenerHtmlByConfigGroupEntity(
            List<ConfigGroupEntity> configGroups,
            GameInfo? gameInfo,
            LogParseConfig.ScriptGroupLogParseConfig scriptGroupLogParseConfig)
        {
            NotifyHtmlGenerationStatus("正在生成日志分析...");
            var payload = BuildDashboardPayload(
                configGroups,
                gameInfo,
                scriptGroupLogParseConfig,
                string.Empty,
                0,
                0);
            // 复用同一套看板资源。默认 JSON 编码器会转义 <，日志内容无法结束数据脚本标签。
            string nonce = Guid.NewGuid().ToString("N");
            string json = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);
            string html = File.ReadAllText(Path.Combine(AssetsDirectory, "dashboard.html"))
                .Replace("script-src 'self'", $"script-src 'nonce-{nonce}'")
                .Replace("<link rel=\"stylesheet\" href=\"dashboard.css\" />",
                    $"<style>{File.ReadAllText(Path.Combine(AssetsDirectory, "dashboard.css"))}</style>")
                .Replace("<script type=\"module\" src=\"dashboard.js\"></script>",
                    $"<script id=\"reportData\" type=\"application/json\" nonce=\"{nonce}\">{json}</script>" +
                    $"<script type=\"module\" nonce=\"{nonce}\">{File.ReadAllText(Path.Combine(AssetsDirectory, "dashboard.js"))}</script>");
            NotifyHtmlGenerationStatus("日志分析生成完成！");
            if (Encoding.UTF8.GetByteCount(html) < 1024 * 1024) return html;
            string path = App.GetService<ITempFileService>()!.CreateFilePath(TempCategories.LogAnalysis, ".html");
            File.WriteAllText(path, html);
            return new Uri(path).AbsoluteUri;
        }

        // 多窗口、多进程按配置文件路径串行提交局部更新，避免旧快照覆盖账号和偏好。
        private static readonly string ConfigMutexName = @"Local\BetterGI.LogParse." +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_configPath.ToUpperInvariant())));

        internal static void UpdateConfig(Action<LogParseConfig> change)
        {
            using var mutex = new Mutex(false, ConfigMutexName);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(1))) throw new IOException("另一实例正在保存日志分析配置，请重试");
            }
            catch (AbandonedMutexException) { /* 前一写入进程退出，当前线程已取得互斥量。 */ }
            try
            {
                var config = ReadConfig();
                change(config);
                WriteConfigFile(config);
            }
            finally { mutex.ReleaseMutex(); }
        }

        public static void WriteConfigFile(LogParseConfig config)
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            config.NormalizeAccountKeys();
            var content = JsonSerializer.Serialize(config, options);
            AtomicFile.WriteAllText(_configPath, content);
        }

        public static LogParseConfig LoadConfig()
        {
            try
            {
                return ReadConfig();
            }
            catch
            {
                Toast.Warning("读取日志分析配置文件失败！");
                return new LogParseConfig();
            }
        }
        // 读取失败时不允许用默认配置覆盖旧文件。
        private static LogParseConfig ReadConfig()
        {
            try
            {
                using var stream = new FileStream(_configPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var config = JsonSerializer.Deserialize<LogParseConfig>(stream) ?? new();
                config.CookieDictionary ??= new();
                config.ScriptGroupLogDictionary ??= new();
                config.NormalizeAccountKeys();
                return config;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new LogParseConfig();
            }
        }
    }
}
