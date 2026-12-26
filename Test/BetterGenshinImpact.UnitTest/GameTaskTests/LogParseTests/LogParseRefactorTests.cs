using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using BetterGenshinImpact.GameTask.LogParse;
using BetterGenshinImpact.GameTask.LogParse.Core;
using BetterGenshinImpact.GameTask.LogParse.Bridge;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.LogParseTests;

public sealed class LogParseRefactorTests(ITestOutputHelper output)
{
    [Fact]
    public void Scanner_ShouldHandleSpecialRegexCharsInGroupName_AndAccumulateTeleportRetries()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"bgi_unit_{Guid.NewGuid():N}.log");
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("[09:00:00.100] [INF] [Primary:S1:P100:T1] Test");
            sb.AppendLine("配置组 \"锄地(测试)+[v2]\" 加载完成，共2个脚本，开始执行");
            sb.AppendLine("[09:00:01.000] [INF] [Primary:S1:P100:T1] Test");
            sb.AppendLine("→ 开始执行地图追踪任务: \"路线A.json\"");
            sb.AppendLine("[09:00:05.000] [WRN] [Primary:S1:P100:T1] Test");
            sb.AppendLine("传送失败，重试 1 次");
            sb.AppendLine("[09:00:08.000] [WRN] [Primary:S1:P100:T1] Test");
            sb.AppendLine("传送失败，重试 2 次");
            sb.AppendLine("[09:00:12.000] [WRN] [Primary:S1:P100:T1] Test");
            sb.AppendLine("传送失败，重试 1 次"); // 新一轮传送失败
            sb.AppendLine("[09:00:15.000] [INF] [Primary:S1:P100:T1] Test");
            sb.AppendLine("交互或拾取：\"精锻用魔矿\"");
            sb.AppendLine("[09:00:16.000] [INF] [Primary:S1:P100:T1] Test");
            sb.AppendLine("交互或拾取：\"精锻用魔矿\"");
            sb.AppendLine("[09:00:20.000] [INF] [Primary:S1:P100:T1] Test");
            sb.AppendLine("→ 脚本执行结束: \"路线A.json\", 耗时: 0分19.000秒");
            sb.AppendLine("[09:00:21.000] [INF] [Primary:S1:P100:T1] Test");
            sb.AppendLine("配置组 \"锄地(测试)+[v2]\" 执行结束");
            File.WriteAllText(tmpFile, sb.ToString(), Encoding.UTF8);

            var scan = LogLineScanner.ScanFile(tmpFile, "2026-12-02");
            var groups = scan.BuildFinalGroups();

            Assert.Single(groups);
            Assert.Equal("锄地(测试)+[v2]", groups[0].Name);
            Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0), groups[0].StartDate);
            Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 21), groups[0].EndDate);

            Assert.Single(groups[0].ConfigTaskList);
            var task = groups[0].ConfigTaskList[0];
            Assert.Equal("路线A.json", task.Name);
            Assert.Equal(3, task.Fault.TeleportFailCount); // 2 + 1 = 3（不再被覆盖成 1）
            Assert.Equal(2, task.Picks["精锻用魔矿"]);
            Assert.NotEmpty(task.ErrorSnippets);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Fact]
    public async Task IndexStore_IncrementalResume_ShouldMatchFullScan()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"bgi_inc_{Guid.NewGuid():N}");
        string cacheDir = Path.Combine(tmpDir, "cache");
        Directory.CreateDirectory(tmpDir);
        string logFile = Path.Combine(tmpDir, "better-genshin-impact20261202.log");

        try
        {
            string part1 = """
                           [10:00:00.000] [INF] [Primary:S1:P200:T1] Test
                           配置组 "日常一条龙" 加载完成，共2个脚本，开始执行
                           [10:00:01.000] [INF] [Primary:S1:P200:T1] Test
                           → 开始执行JS脚本: "任务1"
                           [10:00:05.000] [INF] [Primary:S1:P200:T1] Test
                           交互或拾取："甜甜花"
                           [10:00:10.000] [INF] [Primary:S1:P200:T1] Test
                           → 脚本执行结束: "任务1", 耗时: 0分9.000秒
                           """;
            File.WriteAllText(logFile, part1 + Environment.NewLine, Encoding.UTF8);

            var files = new List<(string, string)> { (logFile, "2026-12-02") };
            var firstGroups = await LogIndexStore.LoadOrParseFilesAsync(files, cacheDir);
            Assert.Single(firstGroups);
            Assert.Single(firstGroups[0].ConfigTaskList);

            // 追加新任务与配置组结束行（模拟当日日志持续写入）
            string part2 = """
                           [10:00:12.000] [INF] [Primary:S1:P200:T1] Test
                           → 开始执行JS脚本: "任务2"
                           [10:00:15.000] [INF] [Primary:S1:P200:T1] Test
                           疑似卡死，尝试脱离...
                           [10:00:20.000] [INF] [Primary:S1:P200:T1] Test
                           → 脚本执行结束: "任务2", 耗时: 0分8.000秒
                           [10:00:21.000] [INF] [Primary:S1:P200:T1] Test
                           配置组 "日常一条龙" 执行结束
                           """;
            File.AppendAllText(logFile, part2 + Environment.NewLine, Encoding.UTF8);

            var incrementalGroups = await LogIndexStore.LoadOrParseFilesAsync(files, cacheDir);
            var fullGroups = LogLineScanner.ScanFile(logFile, "2026-12-02").BuildFinalGroups();

            Assert.Single(incrementalGroups);
            Assert.Equal(fullGroups[0].ConfigTaskList.Count, incrementalGroups[0].ConfigTaskList.Count);
            Assert.Equal(2, incrementalGroups[0].ConfigTaskList.Count);
            Assert.Equal(1, incrementalGroups[0].ConfigTaskList[1].Fault.StuckCount);
            Assert.Equal(fullGroups[0].EndDate, incrementalGroups[0].EndDate);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void MoraRangeMatcher_ShouldMatchExactValuesFor50kItems()
    {
        var baseTime = new DateTime(2026, 12, 2, 10, 0, 0);
        var entries = new ActionEntry[50_000];
        for (int i = 0; i < entries.Length; i++)
        {
            int actionId = (i % 20 == 0) ? 28 : 37;
            int num = actionId == 28 ? 1000 : (i % 5 == 0 ? 600 : 40);
            entries[i] = new ActionEntry(baseTime.AddSeconds(i).Ticks, actionId, num);
        }

        var matcher = new MoraRangeMatcher(entries);

        // 验证 1000 次区间查询耗时（模拟 1000 个任务行）
        var sw = Stopwatch.StartNew();
        long totalMora = 0;
        for (int t = 0; t < 1000; t++)
        {
            var start = baseTime.AddSeconds(t * 40);
            var end = start.AddSeconds(35);
            var summary = matcher.QueryRange(start, end, delaySeconds: 5);
            totalMora += summary.TotalMonsterMora;
        }
        sw.Stop();

        output.WriteLine($"50,000 条札记 × 1,000 次任务区间匹配总耗时: {sw.Elapsed.TotalMilliseconds:F2} ms (总摩拉={totalMora})");
        Assert.Equal(4_720_000L, totalMora);
    }

    [Fact]
    public async Task RealLocalLogs_Benchmark_ColdVsWarmCache()
    {
        const string localLogFolder = @"F:\BetterGI\log";
        if (!Directory.Exists(localLogFolder))
        {
            output.WriteLine("本机不存在 F:\\BetterGI\\log，跳过真实日志基准测试。");
            return;
        }

        var files = LogParse.GetLogFiles(localLogFolder);
        if (files.Count == 0)
        {
            return;
        }

        string snapshot = Directory.CreateTempSubdirectory("bgi_bench_").FullName;
        string benchCacheDir = Path.Combine(snapshot, "cache");
        try
        {
            // 两次扫描只读同一快照，运行中的 BetterGI 可以继续写入或滚动清理源日志。
            foreach (var (source, _) in files)
            {
                try
                {
                    File.Copy(source, Path.Combine(snapshot, Path.GetFileName(source)));
                }
                catch (FileNotFoundException)
                {
                    // 源日志卷在枚举后被保留策略清理，跳过该卷继续使用其余快照样本。
                }
            }
            files = LogParse.GetLogFiles(snapshot);
            if (files.Count == 0)
            {
                output.WriteLine("枚举后源日志卷均已消失，跳过真实日志基准测试。");
                return;
            }

            // 1. 冷启动（无缓存，按分卷顺序流式扫描）
            var swCold = Stopwatch.StartNew();
            var coldGroups = await LogIndexStore.LoadOrParseFilesAsync(files, benchCacheDir);
            swCold.Stop();

            // 2. 热启动（命中本地分片增量缓存）
            var swWarm = Stopwatch.StartNew();
            var warmGroups = await LogIndexStore.LoadOrParseFilesAsync(files, benchCacheDir);
            swWarm.Stop();

            long totalBytes = files.Sum(f => new FileInfo(f.FileName).Length);
            output.WriteLine($"真实日志: {files.Count} 个文件, 共 {totalBytes / 1024.0 / 1024.0:F2} MB, 解析出 {coldGroups.Count} 个配置组");
            output.WriteLine($"冷启动 (按序扫描 + 写缓存): {swCold.Elapsed.TotalMilliseconds:F2} ms");
            output.WriteLine($"热启动 (校验前缀并复用索引):       {swWarm.Elapsed.TotalMilliseconds:F2} ms");

            Assert.Equal(coldGroups.Count, warmGroups.Count);
            // 比较全部统计与定位字段；断言失败时避免输出真实日志正文。
            Assert.True(JsonSerializer.Serialize(coldGroups) == JsonSerializer.Serialize(warmGroups));
        }
        finally
        {
            Directory.Delete(snapshot, true);
        }
    }
    /// <summary>持续写入中文半行、同长度替换、同名跨目录及轮转后的结果必须与新日志一致。</summary>
    [Fact]
    public async Task IndexShouldResumeOnlyCompleteLinesAndContinueRotatedTasks()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string first = Path.Combine(folder, "better-genshin-impact20261202.log");
            string second = Path.Combine(folder, "better-genshin-impact20261203.log");
            string cache = Path.Combine(folder, "cache");
            const string date = "2026-12-02";
            const string start = "[23:59:58.000] [INF] [Primary:S1:P1:T1]\n配置组 \"组A\" 加载完成，共1个脚本\n→ 开始执行JS脚本: \"路线\"\n";
            var prefix = Encoding.UTF8.GetBytes(start);
            var pick = Encoding.UTF8.GetBytes("交互或拾取：\"甜甜花\"\r\n");
            File.WriteAllBytes(first, [..prefix, ..pick[..2]]);
            var partial = LogLineScanner.ScanFile(first, date);
            Assert.Equal(prefix.Length, partial.ParsedByteOffset);
            await LogIndexStore.LoadOrParseFilesAsync([(first, date)], cache);
            using (var stream = File.Open(first, FileMode.Append))
                stream.Write(pick.AsSpan(2));
            File.WriteAllText(second, "[00:00:02.000] [INF] [Primary:S1:P1:T1]\n疑似卡死，尝试脱离...\n→ 脚本执行结束: \"路线\"\n配置组 \"组A\" 执行结束\n");
            var groups = await LogIndexStore.LoadOrParseFilesAsync([(second, "2026-12-03"), (first, date)], cache);
            var task = Assert.Single(Assert.Single(groups).ConfigTaskList);
            Assert.Equal(1, task.Picks["甜甜花"]);
            Assert.Equal(1, task.Fault.StuckCount);
            Assert.Equal(Path.GetFileName(second), task.FirstErrorFileName);
            Assert.Equal(Path.GetFileName(first), task.SourceFileName);
            Assert.Equal("疑似卡死，尝试脱离...", Assert.Single(LogIndexStore.ReadLogContext(folder,
                date, task.FirstErrorLineNumber, 0, task.FirstErrorFileName)).Text);
            Assert.Empty(LogIndexStore.ReadLogContext(folder, date, 1, 0, "../outside.log"));
            Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 2), task.EndDate);
            var stamp = File.GetLastWriteTimeUtc(first);
            File.WriteAllText(first, File.ReadAllText(first).Replace("组A", "组B"));
            File.SetLastWriteTimeUtc(first, stamp);
            Assert.Equal("组B", Assert.Single(await LogIndexStore.LoadOrParseFilesAsync([(first, date)], cache)).Name);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>乱序和重复边界、延时后的四点分界及损坏记录。</summary>
    [Fact]
    public void MoraShouldUseInclusiveBoundsAndAdjustedDay()
    {
        var t = new DateTime(2026, 12, 2, 4, 0, 0);
        ActionItem Item(string time) => new() { Time = time, Num = 40, ActionId = 37 };
        var items = new List<ActionItem> { Item("2026-12-02 04:00:05"), Item("bad"),
            Item("2026-12-02 04:00:04"), Item("2026-12-02 04:00:05"), null! };
        var matcher = new MoraRangeMatcher(items);
        Assert.Equal(80, matcher.QueryRange(t, t, 5).AllMora);
        Assert.Equal(0, matcher.QueryRange(t, t.AddSeconds(-1), 5).AllMora);
        Assert.Equal(new[] { ("2026-12-02", 80), ("2026-12-01", 40) },
            matcher.SummarizeByCustomDay(5).Select(x => (x.Name, x.AllMora)));
        var stats = new MoraStatistics { ActionItems = items };
        Assert.Equal(160, stats.AllMora);
        items[0].Num = 60;
        Assert.Equal(180, stats.AllMora);
    }
    /// <summary>交错实例跨零点、无实例旧格式头及残缺的配置组结束行。</summary>
    [Theory]
    [InlineData("Worker:S2:P2:T2")]
    [InlineData("WebView(小号A):S1:P1234:T1796175197411")]
    [InlineData("WebView(小号 (测试) :S3:P4:T5 + ☆):S1:P1234:T1796175197411")]
    public void InterleavedInstancesShouldKeepSeparateTasksAcrossMidnight(string secondInstance)
    {
        const string day = "2026-12-02";
        var groups = LogParse.Parse([
            ("[23:59:50.000] [INF] [Primary:S1:P1:T1]", day), ("配置组 \"组\" 加载完成，共1个脚本", day),
            ("→ 开始执行JS脚本: \"甲\"", day), ("配置组 \" 执行结束", day),
            ($"[23:59:52.000] [INF] [{secondInstance}]", day), ("配置组 \"组\" 加载完成，共1个脚本", day),
            ("→ 开始执行JS脚本: \"乙\"", day), ("[00:00:01.000] [ERR]", day), ("疑似卡死，尝试脱离...", day),
            ("→ 脚本执行结束: \"乙\"", day), ("[00:00:03.000] [INF] [Primary:S1:P1:T1]", day),
            ("交互或拾取：\"甲物\"", day), ("→ 脚本执行结束: \"甲\"", day)]);
        Assert.Equal(2, new ConfigGroupMerger().MergeConfigGroups(groups).Count);
        var a = Assert.Single(groups[0].ConfigTaskList);
        var b = Assert.Single(groups[1].ConfigTaskList);
        Assert.Equal("Primary:S1:P1:T1", groups[0].InstanceId);
        Assert.Equal(secondInstance, groups[1].InstanceId);
        Assert.Equal("甲", a.Name);
        Assert.Equal("乙", b.Name);
        Assert.Equal(1, a.Picks["甲物"]);
        Assert.Empty(a.ErrorSnippets);
        Assert.Empty(b.Picks);
        Assert.Equal(1, b.Fault.StuckCount);
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 3), a.EndDate);
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 1), b.EndDate);
    }

    /// <summary>破损实例字段仍走旧日志的回退路径。</summary>
    [Theory]
    [InlineData("WebView(坏\t名):S1:P2:T3")]
    [InlineData("WebView(小号):S1:P:T3")]
    [InlineData("WebView(小号):S1:P2:T3x")]
    [InlineData("WebView(小号:S1:P2:T3")]
    public void HeaderShouldIgnoreMalformedInstance(string field)
    {
        Assert.True(LogLineScanner.TryParseLogHeader($"[12:00:00.000] [ERR] [{field}]", new DateOnly(2026, 12, 2),
            out _, out var instance, out bool isError));
        Assert.True(instance.IsEmpty);
        Assert.True(isError);
    }

    /// <summary>边界任务合并保留两个分卷的定位、故障和拾取，且不会修改原对象。</summary>
    [Fact]
    public void MergeShouldPreserveFaultsAndBothSourceLocations()
    {
        const string date = "2026-12-02";
        var groups = LogParse.Parse([
            ("[12:00:00.000] [INF]", date), ("配置组 \"组\" 加载完成，共1个脚本", date),
            ("→ 开始执行JS脚本: \"任务\"", date), ("交互或拾取：\"花\"", date),
            ("[12:01:00.000] [INF]", date), ("配置组 \"组\" 加载完成，共1个脚本", date),
            ("→ 开始执行JS脚本: \"任务\"", date), ("疑似卡死，尝试脱离...", date), ("交互或拾取：\"花\"", date)]);
        groups[0].ConfigTaskList[0].Fault.ReviveCount = 2;
        groups[1].ConfigTaskList[0].FirstErrorFileName = "better-genshin-impact20261202_001.log";
        groups.Reverse();
        var merged = Assert.Single(new ConfigGroupMerger().MergeConfigGroups(groups));
        var task = Assert.Single(merged.ConfigTaskList);
        Assert.Equal(date, merged.SourceFileDate);
        Assert.Equal(2, merged.StartLineNumber);
        Assert.Equal("better-genshin-impact20261202_001.log", task.FirstErrorFileName);
        Assert.Equal(3, task.StartLineNumber);
        Assert.Equal(8, task.FirstErrorLineNumber);
        Assert.True(task.IsMerger);
        Assert.Equal(2, task.Fault.ReviveCount);
        Assert.Equal(1, task.Fault.StuckCount);
        Assert.Equal(2, task.Picks["花"]);
        Assert.Equal(0, groups[0].ConfigTaskList[0].Fault.ReviveCount);
        Assert.Single(task.ErrorSnippets);

        // 多次合并仍保留最早五条，原任务的样本与首错行号保持独立。
        groups[1].ConfigTaskList[0].ErrorSnippets = ["1", "2", "3", "4"];
        groups[1].ConfigTaskList[0].FirstErrorLineNumber = 4;
        groups[0].ConfigTaskList[0].ErrorSnippets = ["5", "6", "7"];
        var capped = Assert.Single(Assert.Single(new ConfigGroupMerger().MergeConfigGroups(groups)).ConfigTaskList);
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, capped.ErrorSnippets);
        Assert.Equal(4, capped.FirstErrorLineNumber);
        Assert.Equal(4, groups[1].ConfigTaskList[0].ErrorSnippets.Count);
    }

    /// <summary>延时可把查询推入相邻月份，跨度内的每个中间月份也要加载。</summary>
    [Fact]
    public void DelayShouldSelectAllAffectedMonths()
    {
        var group = new LogParse.ConfigGroupEntity { StartDate = new(2025, 12, 31, 23, 59, 59),
            EndDate = new(2026, 3, 31, 23, 59, 59) };
        Assert.Equal(new[] { (2026, 1), (2026, 2), (2026, 3), (2026, 4) },
            TravelsDiaryDetailManager.GetInvolvedMonths([group], 2));
    }

    /// <summary>月末前开始的请求和旧缓存均需再同步，服务器次月零点起才算完整。</summary>
    [Fact]
    public void MonthCompletenessShouldUseRequestStartAtServerMidnight()
    {
        var offset = TimeSpan.FromHours(8);
        var midnight = new DateTimeOffset(2027, 1, 1, 0, 0, 0, offset).ToUniversalTime();
        Assert.False(TravelsDiaryDetailManager.IsMonthComplete(null, 2026, 12, offset));
        Assert.False(TravelsDiaryDetailManager.IsMonthComplete(midnight.AddTicks(-1), 2026, 12, offset));
        Assert.True(TravelsDiaryDetailManager.IsMonthComplete(midnight, 2026, 12, offset));
        Assert.True(TravelsDiaryDetailManager.IsMonthComplete(midnight.AddHours(1), 2026, 12, offset));
    }

    /// <summary>同秒记录跨页时全部保留，读取到更早的记录才结束。</summary>
    [Fact]
    public async Task PaginationShouldReplaceTheWholeBoundarySecond()
    {
        var marker = new ActionItem { Time = "2026-12-02 12:00:00" };
        using var ys = new YsClient(new HttpClient(new DiaryHandler(page => page switch
        {
            1 => Page(1, "2026-12-02 12:00:02", marker.Time),
            2 => Page(2, marker.Time, marker.Time),
            3 => Page(3, "2026-12-02 11:59:59"),
            _ => throw new InvalidOperationException()
        })));
        var response = await ys.GetTravelsDiaryDetailAsync(new(), "test=fixture", 12, 2, 2, lastActionItem: marker);
        Assert.Equal(4, response.Data.List.Count);
        Assert.Equal(3, response.Data.List.Count(i => i.Time == marker.Time));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ys.GetTravelsDiaryDetailAsync(new(), "test=fixture", 12, 2, 0));
    }

    /// <summary>失效登录、重复页、缺失列表及脏时间戳必须以失败结束。</summary>
    [Theory]
    [InlineData("login")]
    [InlineData("repeat")]
    [InlineData("missing")]
    [InlineData("dirty")]
    public async Task InvalidPagesShouldNotCommitAPartialSuccess(string failure)
    {
        using var ys = new YsClient(new HttpClient(new DiaryHandler(page => page == 1
            ? Page(1, "2026-12-02 12:00:00") : failure switch
            {
                "login" => """{"retcode":-100,"message":"未登录"}""",
                "repeat" => Page(1, "2026-12-02 12:00:00"),
                "dirty" => Page(2, "dirty"),
                _ => """{"retcode":0,"data":{}}"""
            })));
        Task Fetch() => ys.GetTravelsDiaryDetailAsync(new(), "test=fixture", 12, 2, 1);
        if (failure == "login") await Assert.ThrowsAsync<NoLoginException>(Fetch);
        else await Assert.ThrowsAsync<InvalidOperationException>(Fetch);
    }

    /// <summary>公开 HTML 入口应返回可加载的看板，不允许数据结束脚本标签。</summary>
    [Fact]
    public void LegacyReportShouldEmbedAnEncodedDashboard()
    {
        const string name = "</script><b>日志名称</b>";
        var html = LogParse.GenerHtmlByConfigGroupEntity(
            [new() { Name = name, ConfigTaskList = [new() { Name = "任务" }] }], null, new());
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("id=\"reportData\"", html);
        Assert.DoesNotContain(name, html);
        Assert.Contains("script-src 'nonce-", html);
    }

    /// <summary>最近一天按 4 点换日，对同名组的筛选不改变原始相邻关系。</summary>
    [Fact]
    public void DashboardShouldFilterByGameDayAndMergeOnlyOriginalNeighbours()
    {
        var now = new DateTime(2026, 12, 3, 3, 59, 59);
        var first = LogParse.FirstGameDay("1", now);
        Assert.Equal(new DateTime(2026, 12, 2), first);
        Assert.Equal(new DateTime(2026, 12, 3), LogParse.FirstGameDay("1", now.AddSeconds(1)));
        LogParse.ConfigGroupEntity Group(string name, int hour, int minute) => new()
        {
            Name = name, StartDate = new DateTime(2026, 12, 2, hour, minute, 0), ConfigTaskList = [new()]
        };
        var payload = LogParse.BuildDashboardPayload([Group("A", 3, 59), Group("A", 4, 0), Group("B", 4, 1), Group("A", 4, 2)],
            null, new() { RangeValue = "CurrentConfig", MergerStatsSwitch = true }, "A", 1, 0, first);
        Assert.Equal(2, payload.Groups.Count);
        Assert.Equal("2026-12-02 04:02:00", payload.Groups[0].StartTime);
    }

    /// <summary>来自不同登录域的旧账号字段不能进入当前账号的请求。</summary>
    [Fact]
    public void CookieSelectionShouldStayWithinTheSelectedAccount()
    {
        var selected = MiyousheLoginDialog.SelectAccountCookies([
            new() { ["account_id_v2"] = "test-A", ["shared"] = "current" },
            new() { ["account_id"] = "test-B", ["other"] = "old" },
            new() { ["account_id"] = "test-A", ["same"] = "additional", ["shared"] = "old" }]);
        Assert.Equal("current", selected["shared"]);
        Assert.Equal("additional", selected["same"]);
        Assert.False(selected.ContainsKey("other"));
    }

    /// <summary>索引区分同名目录、处理损坏 JSON 和完整重写，取消请求必须传播。</summary>
    [Fact]
    public async Task CacheShouldRejectStaleOrDamagedIndexes()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string cache = Path.Combine(root, "cache");
            const string file = "better-genshin-impact20261202.log";
            const string date = "2026-12-02";
            string a = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "a")).FullName, file);
            string b = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "b")).FullName, file);
            string Log(string name) => $"[12:00:00.000] [INF]\n配置组 \"{name}\" 加载完成，共1个脚本\n";
            File.WriteAllText(a, Log("甲"));
            File.WriteAllText(b, Log("乙"));
            Assert.Equal("甲", Assert.Single(await LogIndexStore.LoadOrParseFilesAsync([(a, date)], cache)).Name);
            File.SetLastWriteTimeUtc(b, File.GetLastWriteTimeUtc(a));
            Assert.Equal("乙", Assert.Single(await LogIndexStore.LoadOrParseFilesAsync([(b, date)], cache)).Name);
            foreach (var shard in Directory.GetFiles(cache)) File.WriteAllText(shard, "{");
            File.WriteAllText(a, Log("丙") + "新行\n");
            Assert.Equal("丙", Assert.Single(await LogIndexStore.LoadOrParseFilesAsync([(a, date)], cache)).Name);
            File.WriteAllText(a, Log("丁") + "已重写且更长的数据\n");
            Assert.Equal("丁", Assert.Single(await LogIndexStore.LoadOrParseFilesAsync([(a, date)], cache)).Name);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                LogIndexStore.LoadOrParseFilesAsync([(a, date)], cache, new CancellationToken(true)));
            Assert.True(LogParse.FileOrder.Compare("test_999.log", "test_1000.log") < 0);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>旧账号凭据只迁移为不可直接用于登录的查找键，重复加载不丢失角色。</summary>
    [Fact]
    public void HistoricalCookieKeysShouldMigrateWithoutLosingRoles()
    {
        const string oldKey = "test=old-fixture";
        var role = new GameInfo { GameUid = "12345" };
        var config = new LogParseConfig { CookieDictionary = new() { [oldKey] = role } };
        config.NormalizeAccountKeys();
        config.NormalizeAccountKeys();
        Assert.Single(config.CookieDictionary);
        Assert.Same(role, config.CookieDictionary[LogParseConfig.AccountKey(oldKey)]);
        Assert.DoesNotContain(oldKey, JsonSerializer.Serialize(config));
    }

    /// <summary>逐字节追加跨缓冲区的 UTF-8 行，直到最后的 LF 才计入拾取与偏移。</summary>
    [Fact]
    public void ScannerShouldCommitUtf8LineExactlyOnceAcrossBufferBoundary()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(folder, "better-genshin-impact20261202.log");
            const string date = "2026-12-02";
            const string start = "[12:00:00.000] [INF]\n配置组 \"组\" 加载完成，共1个脚本\n→ 开始执行JS脚本: \"任务\"\n";
            byte[] prefix = Encoding.UTF8.GetBytes(start);
            byte[] line = Encoding.UTF8.GetBytes("交互或拾取：\"花\"\r\n");
            // 冷读时正文的第一个汉字正好横跨 64 KiB 边界。
            int padding = 65535 - Encoding.UTF8.Preamble.Length - prefix.Length;
            File.WriteAllText(path, new string(' ', padding - 1) + "\n" + start, Encoding.UTF8);
            using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            var state = LogLineScanner.ScanFile(path, date);
            long committed = state.ParsedByteOffset;
            Assert.Equal(65535, committed);
            foreach (byte part in line)
            {
                writer.WriteByte(part);
                writer.Flush();
                state = LogLineScanner.ScanFile(path, date, state);
                if (part != '\n')
                {
                    Assert.Equal(committed, state.ParsedByteOffset);
                    Assert.Empty(Assert.Single(Assert.Single(state.BuildFinalGroups()).ConfigTaskList).Picks);
                }
            }
            var full = LogLineScanner.ScanFile(path, date);
            Assert.Equal(committed + line.Length, state.ParsedByteOffset);
            Assert.Equal(JsonSerializer.Serialize(full.BuildFinalGroups()), JsonSerializer.Serialize(state.BuildFinalGroups()));
            Assert.Equal(1, Assert.Single(Assert.Single(state.BuildFinalGroups()).ConfigTaskList).Picks["花"]);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>跳过不可读分卷时保留缺口前已确认结果，并清空未知活跃状态等待后续新组标记。</summary>
    [Fact]
    public async Task FailedVolumeShouldDiscardPartialChangesAndContinue()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            const string date = "2026-12-02";
            string first = Path.Combine(root, "a.log");
            string locked = Path.Combine(root, "b.log");
            string missing = Path.Combine(root, "c.log");
            string last = Path.Combine(root, "d.log");
            File.WriteAllText(first, "[12:00:00.000] [INF]\n配置组 \"组甲\" 加载完成，共1个脚本\n→ 开始执行JS脚本: \"任务甲\"\n交互或拾取：\"首卷\"\n");
            File.WriteAllText(locked, "交互或拾取：\"失败卷\"\n" + new string(' ', 250_000) + "\n");
            File.WriteAllText(last, "交互或拾取：\"缺口拾取\"\n[12:05:00.000] [INF]\n配置组 \"组乙\" 加载完成，共1个脚本\n→ 开始执行JS脚本: \"任务乙\"\n交互或拾取：\"新卷\"\n配置组 \"组乙\" 执行结束\n");
            using var locker = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            locker.Lock(100_000, 1);
            var groups = await LogIndexStore.LoadOrParseFilesAsync(
                [(first, date), (locked, date), (missing, date), (last, date)], Path.Combine(root, "cache"));
            Assert.Equal(2, groups.Count);
            var taskA = Assert.Single(groups[0].ConfigTaskList);
            Assert.Equal("组甲", groups[0].Name);
            Assert.Equal("首卷", Assert.Single(taskA.Picks).Key);
            var taskB = Assert.Single(groups[1].ConfigTaskList);
            Assert.Equal("组乙", groups[1].Name);
            Assert.Equal("新卷", Assert.Single(taskB.Picks).Key);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>完整前缀缺少行数时，追加行的首错定位须从原始文件重建。</summary>
    [Theory]
    [InlineData("ParsedLineCount", true)]
    [InlineData("ParsedLineCount", false)]
    [InlineData("ParsedByteOffset", true)]
    [InlineData("PrefixHash", true)]
    public async Task IncompleteShardShouldRescanBeforeAppend(string field, bool remove)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "a.log");
            string cache = Path.Combine(root, "cache");
            var files = new[] { (path, "2026-12-02") };
            File.WriteAllText(path, "[12:00:00.000] [INF]\n配置组 \"组\" 加载完成，共1个脚本\n→ 开始执行JS脚本: \"任务\"\n");
            await LogIndexStore.LoadOrParseFilesAsync(files, cache);
            string shard = Assert.Single(Directory.GetFiles(cache));
            var json = JsonNode.Parse(File.ReadAllText(shard))!;
            var scan = json["Scan"]!.AsObject();
            if (remove) Assert.True(scan.Remove(field));
            else scan[field] = 0;
            File.WriteAllText(shard, json.ToJsonString());
            File.AppendAllText(path, "疑似卡死，尝试脱离...\n");
            var groups = await LogIndexStore.LoadOrParseFilesAsync(files, cache);
            Assert.Equal(4, Assert.Single(Assert.Single(groups).ConfigTaskList).FirstErrorLineNumber);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>历史卷热读只访问抽样区，修改时间变化时仍须检测中间的等长覆盖。</summary>
    [Fact]
    public void HistoricalScanShouldSkipMiddleReadsUntilTimestampChanges()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "history.log");
            const string date = "2020-01-01";
            string padding = new string(' ', 90_000) + "\n";
            string body = padding + "[12:00:00.000] [INF]\n配置组 \"甲\" 加载完成，共1个脚本\n" + padding;
            File.WriteAllText(path, body);
            var stamp = new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, stamp);
            var cold = LogLineScanner.ScanFile(path, date);
            using (var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                locker.Lock(80_000, 1);
                Assert.Same(cold, LogLineScanner.ScanFile(path, date, cold));
            }
            File.WriteAllText(path, body.Replace("甲", "乙"));
            File.SetLastWriteTimeUtc(path, stamp.AddMinutes(1));
            var replacement = LogLineScanner.ScanFile(path, date, cold);
            Assert.Equal("乙", Assert.Single(replacement.BuildFinalGroups()).Name);

            // 即使还原修改时间，首尾抽样发生变化也要回退到完整前缀校验。
            string changed = "x" + body[1..].Replace("甲", "丙");
            File.WriteAllText(path, changed);
            File.SetLastWriteTimeUtc(path, stamp.AddMinutes(1));
            var sampled = LogLineScanner.ScanFile(path, date, replacement);
            Assert.Equal("丙", Assert.Single(sampled.BuildFinalGroups()).Name);

            // 当日卷始终校验完整前缀，文件中间等长覆盖且时间戳相同也可识别。
            string today = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var active = LogLineScanner.ScanFile(path, today);
            File.WriteAllText(path, changed.Replace("丙", "丁"));
            File.SetLastWriteTimeUtc(path, stamp.AddMinutes(1));
            Assert.Equal("丁", Assert.Single(LogLineScanner.ScanFile(path, today, active).BuildFinalGroups()).Name);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>看板使用原始运行区间，重叠端点只计一次，同名合并后的间隙也不计入 KPI。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DashboardShouldCountSelectedRunsAndUnionTheirIntervals(bool merge)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string original = TravelsDiaryDetailManager.basePath;
        try
        {
            TravelsDiaryDetailManager.basePath = root;
            var role = new GameInfo { GameUid = "12345" };
            string dir = Directory.CreateDirectory(Path.Combine(root, role.GameUid, "travelsdiarydetail")).FullName;
            var start = new DateTime(2026, 12, 2, 12, 0, 0);
            ActionItem Item(int second, int amount) => new() { Time = start.AddSeconds(second).ToString("yyyy-MM-dd HH:mm:ss"),
                ActionId = 37, Num = amount };
            var diary = new ApiResponse<ActionItem> { Data = new() { List = [Item(6, 600), Item(11, 40), Item(21, 80), Item(41, 20), Item(48, 200)] } };
            File.WriteAllText(Path.Combine(dir, "2026_12.json"), JsonSerializer.Serialize(diary));
            LogParse.ConfigGroupEntity Group(string name, string instance, int from, int to) => new() {
                Name = name, InstanceId = instance, StartDate = start.AddSeconds(from), EndDate = start.AddSeconds(to),
                ConfigTaskList = [new()] };
            var groups = new List<LogParse.ConfigGroupEntity> { Group("组", "主", 0, 10), Group("组", "网页", 5, 10),
                Group("组", "网页", 10, 15), Group("组", "网页", 30, 40), Group("其他", "主", 45, 50) };
            var payload = LogParse.BuildDashboardPayload(groups, role, new() { RangeValue = "CurrentConfig",
                MergerStatsSwitch = merge, HoeingStatsSwitch = true, HoeingDelay = "1" }, "组", 1, 0);
            Assert.Equal(4, payload.Kpi.GroupCount);
            Assert.Equal(merge ? 2 : 4, payload.Groups.Count);
            Assert.Equal(660, payload.Kpi.TotalMonsterMora);
            Assert.Equal(1, payload.Kpi.TotalEliteGameCount);
            Assert.Equal(2, payload.Kpi.TotalSmallCount);
            Assert.Equal(640, payload.Groups.Single(g => g.StartTime.EndsWith("12:00:00")).MonsterMora);
            Assert.Equal(merge ? 740 : 640, payload.Groups.Single(g => g.StartTime.EndsWith("12:00:05")).MonsterMora);
        }
        finally
        {
            TravelsDiaryDetailManager.basePath = original;
            Directory.Delete(root, true);
        }
    }

    /// <summary>缺少时间的记录仍计入金额和次数，最近时间只取有效值。</summary>
    [Fact]
    public void UndatedItemsShouldCountTowardsAmountsAndCounts()
    {
        var stats = new MoraStatistics { ActionItems = [new() { ActionId = 37, Num = 1200 },
            new() { ActionId = 37, Num = 40, Time = "bad" }, new() { ActionId = 39, Num = 80 }, null!] };
        Assert.Equal(1320, stats.AllMora);
        Assert.Equal(1240, stats.TotalMoraKillingMonstersMora);
        Assert.Equal(2, stats.EliteGameStatistics);
        Assert.Equal(1, stats.SmallMonsterStatistics);
        Assert.Null(stats.LastEliteTime);
        Assert.Null(stats.LastSmallTime);
        stats.ActionItems[1].Time = "2026-12-02 12:00:00";
        Assert.Equal(stats.ActionItems[1].Time, stats.LastSmallTime);
    }

    /// <summary>具名实例名称包含右方括号时，日志头不得被提前截断或串入主实例。</summary>
    [Fact]
    public void NamedInstanceWithClosingBracketShouldNotLeakIntoPrimary()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "better-genshin-impact20261202.log");
            File.WriteAllText(path, string.Join('\n',
                "[12:00:00.000] [INF] [Primary:S1:P11:T1] BetterGenshinImpact.Source",
                "配置组 \"主组\" 加载完成，共1个脚本",
                "→ 开始执行JS脚本: \"主任务\"",
                "[12:00:05.000] [INF] [WebView(小号]A):S1:P22:T2] BetterGenshinImpact.Source",
                "配置组 \"副组\" 加载完成，共1个脚本",
                "→ 开始执行JS脚本: \"副任务\"",
                "交互或拾取：\"副拾取\"",
                "[12:00:08.000] [ERR] [WebView(小号]A):S1:P22:T2] BetterGenshinImpact.Source",
                "执行脚本时发生异常: \"副实例异常\"",
                "[12:00:10.000] [INF] [Primary:S1:P11:T1] BetterGenshinImpact.Source",
                "交互或拾取：\"主拾取\"",
                "配置组 \"主组\" 执行结束",
                "[12:00:12.000] [INF] [WebView(小号]A):S1:P22:T2] BetterGenshinImpact.Source",
                "配置组 \"副组\" 执行结束",
                ""));
            var groups = LogLineScanner.ScanFile(path, "2026-12-02").BuildFinalGroups();
            Assert.Equal(2, groups.Count);
            var primary = Assert.Single(groups, g => g.InstanceId == "Primary:S1:P11:T1");
            var web = Assert.Single(groups, g => g.InstanceId == "WebView(小号]A):S1:P22:T2");
            Assert.Equal("主拾取", Assert.Single(Assert.Single(primary.ConfigTaskList).Picks).Key);
            Assert.Equal(0, Assert.Single(primary.ConfigTaskList).Fault.ErrCount);
            Assert.Equal("副拾取", Assert.Single(Assert.Single(web.ConfigTaskList).Picks).Key);
            Assert.Equal(1, Assert.Single(web.ConfigTaskList).Fault.ErrCount);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>启用合并同名组时，KPI 任务数、异常数与总耗时仍按合并前的原始运行计算。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergedGroupsShouldKeepOriginalTaskFaultAndDurationKpi(bool merge)
    {
        var t0 = new DateTime(2026, 12, 2, 12, 0, 0);
        var run1 = new LogParse.ConfigGroupEntity
        {
            Name = "锄地",
            InstanceId = "Primary:S1:P1:T1",
            StartDate = t0,
            EndDate = t0.AddMinutes(1),
            ConfigTaskList = [new() { Name = "路线A.json", StartDate = t0, EndDate = t0.AddMinutes(1) }]
        };
        var faultTask = new LogParse.ConfigGroupEntity.ConfigTask { Name = "路线A.json", StartDate = t0.AddMinutes(10), EndDate = t0.AddMinutes(11) };
        faultTask.Fault.ErrCount = 1;
        var run2 = new LogParse.ConfigGroupEntity
        {
            Name = "锄地",
            InstanceId = "Primary:S1:P1:T1",
            StartDate = t0.AddMinutes(10),
            EndDate = t0.AddMinutes(11),
            ConfigTaskList = [faultTask]
        };

        var payload = LogParse.BuildDashboardPayload([run1, run2], null,
            new() { RangeValue = "All", MergerStatsSwitch = merge, HoeingStatsSwitch = false }, "锄地", 1, 0);

        Assert.Equal(2, payload.Kpi.GroupCount);
        Assert.Equal(2, payload.Kpi.TaskCount);
        Assert.Equal(1, payload.Kpi.FaultTaskCount);
        Assert.Equal(120, payload.Kpi.TotalDurationSeconds);
        Assert.Equal(merge ? 1 : 2, payload.Groups.Count);
    }

    // 本地固定响应，不发送网络请求。
    private sealed class DiaryHandler(Func<int, string> getPage) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int page = int.Parse(request.RequestUri!.Query.Split('&')[0].Split('=')[1]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(getPage(page)) });
        }
    }

    // 与接口一致的页码和 JSON 字段名。
    private static string Page(int page, params string[] times) => JsonSerializer.Serialize(
        new { retcode = 0, data = new { page, list = times.Select(time => new { time, num = 40, action_id = 37 }) } });
}
