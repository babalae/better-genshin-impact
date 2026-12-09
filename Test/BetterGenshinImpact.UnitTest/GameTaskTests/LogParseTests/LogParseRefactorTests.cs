using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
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

        string benchCacheDir = Path.Combine(Path.GetTempPath(), $"bgi_bench_{Guid.NewGuid():N}");
        try
        {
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
            if (Directory.Exists(benchCacheDir)) Directory.Delete(benchCacheDir, true);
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
        Assert.Equal(120, stats.AllMora);
        items[0].Num = 60;
        Assert.Equal(140, stats.AllMora);
    }
    /// <summary>交错实例跨零点、无实例旧格式头及残缺的配置组结束行。</summary>
    [Fact]
    public void InterleavedInstancesShouldKeepSeparateTasksAcrossMidnight()
    {
        const string day = "2026-12-02";
        var groups = LogParse.Parse([
            ("[23:59:50.000] [INF] [Primary:S1:P1:T1]", day), ("配置组 \"组\" 加载完成，共1个脚本", day),
            ("→ 开始执行JS脚本: \"甲\"", day), ("配置组 \" 执行结束", day),
            ("[23:59:52.000] [INF] [Worker:S2:P2:T2]", day), ("配置组 \"组\" 加载完成，共1个脚本", day),
            ("→ 开始执行JS脚本: \"乙\"", day), ("[00:00:01.000] [ERR]", day), ("疑似卡死，尝试脱离...", day),
            ("→ 脚本执行结束: \"乙\"", day), ("[00:00:03.000] [INF] [Primary:S1:P1:T1]", day),
            ("交互或拾取：\"甲物\"", day), ("→ 脚本执行结束: \"甲\"", day)]);
        Assert.Equal(2, new ConfigGroupMerger().MergeConfigGroups(groups).Count);
        var a = Assert.Single(groups[0].ConfigTaskList);
        var b = Assert.Single(groups[1].ConfigTaskList);
        Assert.Equal(1, a.Picks["甲物"]);
        Assert.Empty(a.ErrorSnippets);
        Assert.Empty(b.Picks);
        Assert.Equal(1, b.Fault.StuckCount);
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 3), a.EndDate);
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 1), b.EndDate);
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
