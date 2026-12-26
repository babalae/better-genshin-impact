using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.CoreTests;

/// <summary>
/// 在独立目录中验证配置组重命名对一条龙任务的影响。
/// </summary>
public class OneDragonFlowConfigStoreTests : IDisposable
{
    /// <summary>每个测试独享的一条龙配置目录。</summary>
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    /// <summary>同一组在多个配置中重复使用，改名后仍能按原顺序和开关恢复。</summary>
    [Fact]
    public void RenameScriptGroupReferences_UpdatesAllMatchingRowsAndPreservesIds()
    {
        var paths = new[] { Path.Combine(_folder, "日常.json"), Path.Combine(_folder, "周常.json") };
        foreach (var path in paths)
        {
            File.WriteAllText(path, """
                {
                  "TaskDefinitions": {"a":"采集","b":"采集","c":"采集2"},
                  "TaskOrder": ["b","c","a"],
                  "TaskEnabledList": {"a":true,"b":false,"c":true},
                  "NextTaskId": "a",
                  "Extra": "采集"
                }
                """);
        }

        OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (_, e) => throw e);

        foreach (var path in paths)
        {
            var json = File.ReadAllText(path);
            var tasks = OneDragonTaskItem.CreateListFromConfig(JsonConvert.DeserializeObject<OneDragonFlowConfig>(json)!);
            Assert.Equal(new[] { ("b", "矿石", false), ("c", "采集2", true), ("a", "矿石", true) },
                tasks.Select(t => (t.Id, t.Name, t.IsEnabled)));
            Assert.True(tasks[2].IsNextTask);
            Assert.Equal("采集", (string?)JObject.Parse(json)["Extra"]);
        }
    }

    /// <summary>旧版按名称关联开关、顺序和起始任务，损坏的配置不应影响其他文件。</summary>
    [Fact]
    public void RenameScriptGroupReferences_UpdatesLegacyTasksAndLeavesInvalidFilesAlone()
    {
        var invalid = Path.Combine(_folder, "bad.json");
        File.WriteAllText(invalid, "{");
        var path = Path.Combine(_folder, "legacy.json");
        File.WriteAllText(path, """
            {"TaskEnabledList":{"领取邮件":true,"采集":false},"TaskOrder":["采集","领取邮件"],"NextTaskId":"采集"}
            """);
        var errors = new List<string>();

        OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (file, _) => errors.Add(file));

        Assert.Equal(invalid, Assert.Single(errors));
        Assert.Equal("{", File.ReadAllText(invalid));
        var config = JsonConvert.DeserializeObject<OneDragonFlowConfig>(File.ReadAllText(path))!;
        var tasks = OneDragonTaskItem.CreateListFromConfig(config);
        Assert.Equal(new[] { "矿石", "领取邮件" }, tasks.Select(t => t.Name));
        Assert.False(tasks[0].IsEnabled);
        Assert.True(tasks[0].IsNextTask);
    }

    /// <summary>内置任务及未命中的配置不应重写。</summary>
    [Theory]
    [InlineData("领取邮件")]
    [InlineData("采集")]
    public void RenameScriptGroupReferences_SkipsUnrelatedFiles(string oldName)
    {
        var path = Path.Combine(_folder, "daily.json");
        const string json = """{"TaskDefinitions":{"采集":"领取邮件"}}""";
        File.WriteAllText(path, json);

        OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, oldName, "矿石", (_, e) => throw e);

        Assert.Equal(json, File.ReadAllText(path));
    }

    /// <summary>清理临时配置。</summary>
    public void Dispose() => Directory.Delete(_folder, true);
}
