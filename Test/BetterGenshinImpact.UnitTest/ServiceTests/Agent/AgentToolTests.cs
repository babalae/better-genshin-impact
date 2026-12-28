using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Source;
using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>检查助手的操作分类、源码和日志工具、个人信息的替换。</summary>
public class AgentToolTests
{
    /// <summary>会产生影响的对外操作的类别。新增操作时在这里登记，确认它的类别合适。</summary>
    private static readonly Dictionary<AgentOperationCategory, string[]> ExpectedCategories = new()
    {
        [AgentOperationCategory.View] = ["plans.createTask", "screen.saveTemplate"],
        [AgentOperationCategory.Halt] = ["activity.pause", "activity.stop"],
        [AgentOperationCategory.Control] =
        [
            "activity.resume", "keyMacros.run", "music.next", "music.pause", "music.play", "music.previous", "music.resume", "music.stop",
            "notifications.test", "plans.updateTrigger", "quickRun.start", "repositories.sync", "runs.cancel", "runs.start", "runtime.start",
            "runtime.stop", "scriptGroups.run", "scripts.run", "soloRuns.start", "soloRuns.stop", "triggers.update"
        ],
        [AgentOperationCategory.Change] =
        [
            "combatTeams.update", "keyMacros.create", "keyMacros.update", "plans.create", "plans.update", "plugins.update", "profiles.save", "settings.update"
        ],
        [AgentOperationCategory.Destructive] =
        [
            "accounts.clearRouteCompletions", "keyMacros.delete", "plans.delete", "profiles.delete", "runtime.closeGame", "storage.cleanup", "system.shutdown"
        ],
        [AgentOperationCategory.Input] = ["input.perform", "runtime.activateWindow"]
    };

    /// <summary>每个会产生影响的操作都已登记类别，并与实际判断一致。</summary>
    [Fact]
    public void Categories_ShouldCoverEveryOperation()
    {
        var actual = typeof(IExternalOperations).Assembly.GetTypes()
            .Where(type => type.IsClass && type.IsAssignableTo(typeof(IExternalOperations)))
            .SelectMany(type => type.GetMethods()).Select(method => method.GetCustomAttribute<ExternalOperationAttribute>()).OfType<ExternalOperationAttribute>()
            .Where(info => info.Level != ExternalAccessLevel.Read && AgentApprovalPolicy.IsOffered(info.Id))
            .GroupBy(info => AgentApprovalPolicy.GetCategory(info.Id, info.Level)).ToDictionary(group => group.Key, group => group.Select(info => info.Id).Order().ToArray());
        foreach (var (category, ids) in ExpectedCategories)
        {
            Assert.Equal(ids.Order(), actual[category]);
        }

        Assert.Equal(ExpectedCategories.Count, actual.Count);
    }

    /// <summary>删除和退出不受设置影响。</summary>
    [Fact]
    public void Destructive_ShouldAlwaysRequireApproval()
    {
        var config = new AgentConfig { ViewApproval = AgentApprovalMode.Direct, ControlApproval = AgentApprovalMode.Direct, ChangeApproval = AgentApprovalMode.Direct };
        Assert.True(AgentApprovalPolicy.RequiresApproval(AgentOperationCategory.Destructive, config, new HashSet<AgentOperationCategory> { AgentOperationCategory.Destructive }));
        Assert.False(AgentApprovalPolicy.RequiresApproval(AgentOperationCategory.Change, config, new HashSet<AgentOperationCategory>()));
    }

    /// <summary>截图和识别文字虽然是只读操作，默认也要问，因为画面内容会发给模型；操作键鼠单独问，允许启动任务不等于允许操作键鼠。</summary>
    [Theory]
    [InlineData("runtime.screenshot", ExternalAccessLevel.Read, AgentOperationCategory.Screen)]
    [InlineData("screen.readText", ExternalAccessLevel.Read, AgentOperationCategory.Screen)]
    [InlineData("input.perform", ExternalAccessLevel.Control, AgentOperationCategory.Input)]
    public void ScreenAndInput_ShouldAskByDefault(string operationId, ExternalAccessLevel level, AgentOperationCategory expected)
    {
        var category = AgentApprovalPolicy.GetCategory(operationId, level);
        Assert.Equal(expected, category);
        Assert.True(AgentApprovalPolicy.RequiresApproval(category, new AgentConfig(), new HashSet<AgentOperationCategory>()));
    }

    /// <summary>键鼠动作逐个列出；参数不正确时按原样显示。</summary>
    [Fact]
    public void Input_ShouldDescribeSteps()
    {
        var arguments = JsonNode.Parse("""{"steps":[{"type":"click","x":960,"y":540},{"type":"keyPress","key":"esc"}]}""")!.AsObject();
        Assert.Equal("点击左键 (960, 540)\n按 Esc 一下", AgentApprovalDescriber.FormatArguments("input.perform", arguments));
        Assert.Equal("steps: 1", AgentApprovalDescriber.FormatArguments("input.perform", new JsonObject { ["steps"] = 1 }));
    }

    /// <summary>可以搜索和读取当前源码，只写文件名也能找到。</summary>
    [Fact]
    public void Code_ShouldSearchAndRead()
    {
        var code = new AgentCodeOperations();
        var found = code.Search(new SearchCodeRequest("class AgentCodeOperations"), CancellationToken.None);
        Assert.Matches(@"BetterGenshinImpact/Service/Agent/Tools/AgentCodeOperations\.cs:\d+: public sealed class AgentCodeOperations", found);

        var content = code.Read(new ReadCodeRequest("AgentCodeOperations.cs", 1, 3));
        Assert.Contains("第 1～3 行", content);
        Assert.Contains("\n1: using", content);
        Assert.Contains("GameTask/（", code.List(new ListCodeRequest("BetterGenshinImpact")));
        Assert.Throws<KeyNotFoundException>(() => code.Read(new ReadCodeRequest("../secret.txt")));
        Assert.Throws<ArgumentException>(() => code.Search(new SearchCodeRequest(" "), CancellationToken.None));
    }

    /// <summary>内嵌压缩包中的路径统一为 / 分隔。</summary>
    [Fact]
    public void Archive_ShouldReadZip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(@"BetterGenshinImpact\A.cs").Open());
            writer.Write("第一行\n第二行");
        }

        using var archive = AgentSourceArchive.OpenZip(stream);
        var file = Assert.Single(archive.Files);
        Assert.Equal("BetterGenshinImpact/A.cs", file.Path);
        Assert.Equal(["第一行", "第二行"], file.ReadLines());
    }

    /// <summary>按时间、级别和关键字读取日志，异常与所属日志放在一起。</summary>
    [Fact]
    public void Logs_ShouldFilter()
    {
        var directory = Directory.CreateTempSubdirectory("bgi-agent-log").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "better-genshin-impact20260131.log"), """
                [22:46:20.001] [DBG] [Primary:S1:P1:T1] BetterGenshinImpact.GameTask.AutoDomainTask
                调试内容

                [22:46:21.002] [INF] [Primary:S1:P1:T1] BetterGenshinImpact.GameTask.AutoDomainTask
                自动秘境：5. 领取奖励

                [22:46:52.003] [ERR] [WebView(小号A):S1:P2:T1] BetterGenshinImpact.GameTask.AutoDomainTask
                未检测到秘境结束
                System.Exception: 出错
                   at A.B()

                """);
            var logs = new AgentLogOperations(directory);
            var all = logs.Read(new ReadLogsRequest("2026-01-31"), CancellationToken.None);
            Assert.Contains("共 2 条", all);
            Assert.Contains("[22:46:21.002] [INF] AutoDomainTask: 自动秘境：5. 领取奖励", all);
            Assert.Contains("[WebView(小号A)] AutoDomainTask: 未检测到秘境结束", all);
            Assert.Contains("at A.B()", all);
            Assert.Contains("共 1 条", logs.Read(new ReadLogsRequest("2026-01-31", From: "22:46:30"), CancellationToken.None));
            Assert.Contains("领取奖励", logs.Read(new ReadLogsRequest("2026-01-31", Keyword: "领取", MinimumLevel: AgentLogLevel.Debug), CancellationToken.None));
            Assert.Contains("20260131", Assert.Throws<KeyNotFoundException>(() => logs.Read(new ReadLogsRequest("2026-01-30"), CancellationToken.None)).Message);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>个人信息换成代号后能换回，默认账户名和单词的一部分不受影响。</summary>
    [Fact]
    public void Privacy_ShouldMaskAndRestore()
    {
        var filter = new AgentPrivacyFilter(null!, null!, null!);
        filter.SetRules([("我的账户", "123456789"), ("小号甲", null), ("main", null)], ["my-secret-key"], @"C:\Users\zhangsan", "zhangsan");
        const string text = """123456789 0123456789 我的账户 小号甲 main domain my-secret-key {"path":"C:\\Users\\zhangsan\\BetterGI"} zhangsan sk-abcdefghijklmnopqrst""";
        var masked = filter.Mask(text);
        Assert.Equal("""[UID1] 0123456789 我的账户 [账户2] [账户3] domain [密钥] {"path":"%USERPROFILE%\\BetterGI"} [Windows用户名] [密钥]""", masked);
        Assert.Equal("123456789 小号甲 main", filter.Restore("[UID1] [账户2] [账户3]"));
    }

    /// <summary>计划的差别按任务名称列出，忽略修订号。</summary>
    [Fact]
    public void Changes_ShouldDescribePlanDifference()
    {
        var before = JsonNode.Parse("""{"name":"每日","revision":1,"children":[{"id":"1","name":"秘境","is_enabled":true},{"id":"2","name":"伐木"}],"triggers":[]}""");
        var after = JsonNode.Parse("""{"name":"每日","revision":2,"children":[{"id":"1","name":"秘境","is_enabled":false},{"id":"3","name":"钓鱼"}],"triggers":[{"id":"t","kind":"cron","cron":"0 6 * * *"}]}""");
        var rows = JsonChangeFinder.Find(before, after);
        Assert.Equal(4, rows.Count);
        Assert.Contains(rows, row => row is { OldValue: "开", NewValue: "关" } && row.Location!.EndsWith("秘境"));
        Assert.Contains(rows, row => row is { Name: "钓鱼", NewValue: "新增" });
        Assert.Contains(rows, row => row is { Name: "伐木", NewValue: "移除" });
        Assert.Contains(rows, row => row.Name.Contains('6') && row.NewValue == "新增");
    }
}
