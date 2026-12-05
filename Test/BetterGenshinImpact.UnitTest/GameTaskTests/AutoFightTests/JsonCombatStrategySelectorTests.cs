using BetterGenshinImpact.GameTask.AutoFight.Script;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

/// <summary>验证 JSON 自动匹配及文件扫描。</summary>
[Collection("CombatStrategyFiles")]
public sealed class JsonCombatStrategySelectorTests : IDisposable
{
    /// <summary>测试独占的策略文件。</summary>
    private readonly StrategyTestFiles _files = new();

    /// <summary>按匹配人数和角色数量排序，递归扫描并忽略其他格式及损坏的 JSON。</summary>
    [Fact]
    public void Select_UsesExistingRankingAndSkipsInvalidFiles()
    {
        var first = _files.Fight("范围\\a.json", Strategy("通用", "A", "B", "C", "D", "E"));
        _files.Fight("范围\\子目录\\b.json", Strategy("专用", "A", "B", "C", "D"));
        _files.Fight("范围\\坏.json", "{");
        _files.Fight("范围\\文本.txt", "A e");
        var logger = new RecordingLogger();

        var selected = JsonCombatStrategySelector.Select(Path.GetDirectoryName(first)!, ["A", "B", "C", "D"], CancellationToken.None, logger);

        Assert.Equal("专用", selected.Info.Name);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("坏.json"));
    }

    /// <summary>部分匹配仍按人数和角色数量选择，并明确记录回退警告。</summary>
    [Fact]
    public void Select_PartialMatch_ReportsWarningAndRetainsPreActions()
    {
        var strategy = new JsonCombatStrategy
        {
            Info = new JsonInfo { Name = "专用", PreActions = ["X e"] },
            Actions = new[] { "A", "B", "X" }.Select(name => new JsonAction { Character = name, Action = "e" }).ToList(),
        };
        var file = _files.Fight("范围\\专用.json", Newtonsoft.Json.JsonConvert.SerializeObject(strategy));
        _files.Fight("范围\\通用.json", Strategy("通用", "A", "B", "X", "Y", "Z"));
        var logger = new RecordingLogger();

        var selected = JsonCombatStrategySelector.Select(Path.GetDirectoryName(file)!, ["A", "B", "C", "D"], CancellationToken.None, logger);

        Assert.Equal("专用", selected.Info.Name);
        Assert.Equal(new[] { "X e" }, selected.Info.PreActions);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("未完整匹配") && entry.Message.Contains("专用.json"));
    }

    /// <summary>切换队伍或修改文件后重新选择，不复用上一次匹配结果。</summary>
    [Fact]
    public void Select_ReevaluatesTeamAndFileChanges()
    {
        var first = _files.Fight("范围\\一队.json", Strategy("一队", "A", "B"));
        var second = _files.Fight("范围\\二队.json", Strategy("二队", "C", "D"));
        var directory = Path.GetDirectoryName(first)!;

        Assert.Equal("一队", JsonCombatStrategySelector.Select(directory, ["A", "B"], CancellationToken.None, NullLogger.Instance).Info.Name);
        Assert.Equal("二队", JsonCombatStrategySelector.Select(directory, ["C", "D"], CancellationToken.None, NullLogger.Instance).Info.Name);
        File.WriteAllText(second, Strategy("新二队", "A", "B", "C"));
        Assert.Equal("新二队", JsonCombatStrategySelector.Select(directory, ["A", "B", "C"], CancellationToken.None, NullLogger.Instance).Info.Name);
    }

    /// <summary>同一角色的重复动作不改变角色数量，完整匹配输出成功日志。</summary>
    [Fact]
    public void Select_RepeatedCharacters_CountOnceAndReportFullMatch()
    {
        var first = _files.Fight("范围\\重复动作.json", Strategy("专用", "A", "A", "a", "B"));
        _files.Fight("范围\\更多角色.json", Strategy("通用", "A", "B", "C"));
        var logger = new RecordingLogger();

        var selected = JsonCombatStrategySelector.Select(Path.GetDirectoryName(first)!, ["A", "B"], CancellationToken.None, logger);

        Assert.Equal("专用", selected.Info.Name);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains("匹配到 JSON 战斗策略") && entry.Message.Contains("重复动作.json"));
        Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    /// <summary>全部文件无效时不应选择策略，且应报告解析失败。</summary>
    [Fact]
    public void Select_AllInvalid_ReportsErrorsAndThrowsNoMatch()
    {
        var file = _files.Fight("范围\\坏.json", "{");
        var logger = new RecordingLogger();

        var error = Assert.Throws<Exception>(() =>
            JsonCombatStrategySelector.Select(Path.GetDirectoryName(file)!, ["A"], CancellationToken.None, logger));

        Assert.Equal("未匹配到任何战斗脚本", error.Message);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("坏.json"));
    }

    /// <summary>同分保留文件扫描顺序；没有角色匹配时不会执行通用动作策略。</summary>
    [Fact]
    public void Select_EqualScoresAndNoMatch()
    {
        var first = _files.Fight("范围\\z.json", Strategy("根目录", "A"));
        _files.Fight("范围\\a\\a.json", Strategy("子目录", "A"));
        _files.Fight("范围\\通用.json", Strategy("通用动作", ""));
        var directory = Path.GetDirectoryName(first)!;
        var expectedFile = Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories)
            .First(path => Path.GetFileName(path) != "通用.json");
        var expectedName = JsonCombatStrategyParser.ParseFile(expectedFile, NullLogger.Instance).Info.Name;

        Assert.Equal(expectedName, JsonCombatStrategySelector.Select(directory, ["A"], CancellationToken.None, NullLogger.Instance).Info.Name);
        var error = Assert.Throws<Exception>(() => JsonCombatStrategySelector.Select(directory, ["B"], CancellationToken.None, NullLogger.Instance));
        Assert.Equal("未匹配到任何战斗脚本", error.Message);
    }

    /// <summary>战前动作中的角色不改变基于动作角色的匹配规则。</summary>
    [Fact]
    public void Select_PreActionsDoNotDetermineMatchingCharacters()
    {
        var strategy = new JsonCombatStrategy
        {
            Info = new JsonInfo { PreActions = ["A e"] },
            Actions = [new JsonAction { Character = "", Action = "e" }],
        };
        var file = _files.Fight("范围\\通用.json", Newtonsoft.Json.JsonConvert.SerializeObject(strategy));

        var error = Assert.Throws<Exception>(() =>
            JsonCombatStrategySelector.Select(Path.GetDirectoryName(file)!, ["A"], CancellationToken.None, NullLogger.Instance));
        Assert.Equal("未匹配到任何战斗脚本", error.Message);
    }

    /// <summary>已取消的选择不得继续执行。</summary>
    [Fact]
    public void Select_Cancelled_Throws()
    {
        var first = _files.Fight("范围\\a.json", Strategy("第一", "A"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            JsonCombatStrategySelector.Select(Path.GetDirectoryName(first)!, ["A"], cts.Token, NullLogger.Instance));
    }

    /// <summary>生成仅包含角色名的有效策略。</summary>
    private static string Strategy(string name, params string[] characters)
        => Newtonsoft.Json.JsonConvert.SerializeObject(new JsonCombatStrategy
        {
            Info = new JsonInfo { Name = name },
            Actions = characters.Select(character => new JsonAction { Character = character, Action = "e" }).ToList(),
        });

    /// <summary>记录选择器输出，供断言回退和解析警告。</summary>
    private sealed class RecordingLogger : ILogger
    {
        /// <summary>已记录的日志级别和消息。</summary>
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        /// <summary>不需要额外日志作用域。</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        /// <summary>启用全部级别。</summary>
        public bool IsEnabled(LogLevel logLevel) => true;
        /// <summary>保存格式化后的消息。</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>只清理测试自己的文件。</summary>
    public void Dispose() => _files.Dispose();
}
