using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.ViewModel.Pages;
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

    /// <summary>内置名称必须在移动前拒绝，普通名称仍能正常移动。</summary>
    [Fact]
    public void TryRenameScriptGroupFile_RejectsBuiltInNamesBeforeMoving()
    {
        var path = Path.Combine(_folder, "采集.json");
        File.WriteAllText(path, "{}");

        foreach (var name in OneDragonTaskItem.BuiltInTaskNames)
        {
            Assert.False(ScriptControlViewModel.TryRenameScriptGroupFile(_folder, "采集", name));
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(Path.Combine(_folder, $"{name}.json")));
        }

        Assert.True(ScriptControlViewModel.TryRenameScriptGroupFile(_folder, "采集", "矿石"));
        Assert.False(File.Exists(path));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(_folder, "矿石.json")));
    }

    /// <summary>计数回写时，当前任务列表和其他配置均应保留新名称，冲突文件不应同步。</summary>
    [Fact]
    public void RenameScriptGroupReferences_SyncsLoadedTasksBeforeCounterSave()
    {
        var selected = new OneDragonFlowConfig
        {
            Name = "日常",
            TaskDefinitions = new() { ["a"] = "采集", ["b"] = "采集", ["c"] = "采集2" },
            TaskEnabledList = new() { ["a"] = true, ["b"] = false, ["c"] = true },
            TaskOrder = ["b", "c", "a"],
            NextTaskId = "a"
        };
        var legacy = new OneDragonFlowConfig
        {
            Name = "周常",
            TaskEnabledList = new() { ["采集"] = false, ["领取邮件"] = true },
            TaskOrder = ["采集", "领取邮件"],
            NextTaskId = "采集"
        };
        var conflict = new OneDragonFlowConfig
        {
            Name = "冲突",
            TaskEnabledList = new() { ["采集"] = false, ["矿石"] = true }
        };
        var configs = new[] { selected, legacy, conflict };
        var tasks = OneDragonTaskItem.CreateListFromConfig(selected);
        foreach (var config in configs)
        {
            File.WriteAllText(Path.Combine(_folder, $"{config.Name}.json"), JsonConvert.SerializeObject(config));
        }

        // 订阅与页面相同的同步通知，并在测试结束时解除。
        void Sync(string name, string oldName, string newName) =>
            OneDragonFlowViewModel.SyncScriptGroupReferences(configs, selected, tasks, name, oldName, newName);

        var errors = new List<string>();
        OneDragonFlowConfigStore.ScriptGroupReferencesRenamed += Sync;
        try
        {
            OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (path, _) => errors.Add(path));
        }
        finally
        {
            OneDragonFlowConfigStore.ScriptGroupReferencesRenamed -= Sync;
        }

        Assert.Equal(Path.Combine(_folder, "冲突.json"), Assert.Single(errors));
        Assert.False(conflict.TaskEnabledList["采集"]);
        Assert.Equal(new[] { "矿石", "矿石", "采集2" }, selected.TaskDefinitions.Values);

        // 模拟计数回调的两条保存路径：从任务列表重建当前配置，直接序列化其他配置。
        selected.AutoBossCompletedRunCount++;
        selected.TaskDefinitions = tasks.ToDictionary(t => t.Id, t => t.Name);
        legacy.AutoBossCompletedRunCount++;
        Assert.Equal(new[] { ("b", "矿石", false), ("c", "采集2", true), ("a", "矿石", true) },
            OneDragonTaskItem.CreateListFromConfig(selected).Select(t => (t.Id, t.Name, t.IsEnabled)));
        var saved = JsonConvert.DeserializeObject<OneDragonFlowConfig>(JsonConvert.SerializeObject(legacy))!;
        Assert.Equal(new[] { "矿石", "领取邮件" }, saved.TaskOrder);
        Assert.Equal("矿石", saved.NextTaskId);
        Assert.False(saved.TaskEnabledList["矿石"]);
        Assert.DoesNotContain("采集", saved.TaskEnabledList.Keys);
    }

    /// <summary>清理临时配置。</summary>
    public void Dispose() => Directory.Delete(_folder, true);
}
