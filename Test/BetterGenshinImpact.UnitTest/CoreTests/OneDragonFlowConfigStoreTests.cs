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
        Assert.Equal(new[] { "矿石", "领取邮件" }, config.TaskOrder);
        Assert.True(config.TaskEnabledList["领取邮件"]);
        Assert.Equal(new[] { "矿石", "领取兑换码与邮件" }, tasks.Select(t => t.Name));
        Assert.False(tasks[0].IsEnabled);
        Assert.True(tasks[0].IsNextTask);
    }

    /// <summary>与内置任务新旧名称重名的配置组可以更名，内置任务和无关配置保持原文。</summary>
    [Theory]
    [InlineData("领取邮件")]
    [InlineData("领取兑换码与邮件")]
    [InlineData("采集")]
    public void RenameScriptGroupReferences_SkipsUnrelatedFiles(string oldName)
    {
        var groups = Directory.CreateDirectory(Path.Combine(_folder, "groups")).FullName;
        var original = Path.Combine(groups, $"{oldName}.json");
        var path = Path.Combine(_folder, "daily.json");
        var legacy = Path.Combine(_folder, "legacy.json");
        const string json = """{"TaskDefinitions":{"采集":"领取邮件","b":"领取兑换码与邮件"}}""";
        const string legacyJson = """{"TaskEnabledList":{"领取邮件":true},"NextTaskId":"领取邮件"}""";
        File.WriteAllText(original, "{}");
        File.WriteAllText(path, json);
        File.WriteAllText(legacy, legacyJson);

        Assert.True(OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, oldName, "矿石",
            (_, e) => throw e, () => ScriptControlViewModel.TryRenameScriptGroupFile(groups, oldName, "矿石")));

        Assert.False(File.Exists(original));
        Assert.True(File.Exists(Path.Combine(groups, "矿石.json")));
        Assert.Equal(json, File.ReadAllText(path));
        Assert.Equal(legacyJson, File.ReadAllText(legacy));
    }

    /// <summary>内置名称必须在移动前拒绝，普通名称仍能正常移动。</summary>
    [Fact]
    public void TryRenameScriptGroupFile_RejectsBuiltInNamesBeforeMoving()
    {
        var path = Path.Combine(_folder, "采集.json");
        File.WriteAllText(path, "{}");

        foreach (var name in OneDragonTaskItem.BuiltInTaskNames.Append("领取邮件"))
        {
            Assert.False(ScriptControlViewModel.TryRenameScriptGroupFile(_folder, "采集", name));
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(Path.Combine(_folder, $"{name}.json")));
        }

        Assert.True(ScriptControlViewModel.TryRenameScriptGroupFile(_folder, "采集", "矿石"));
        Assert.False(File.Exists(path));
        Assert.Equal("矿石", (string?)JObject.Parse(File.ReadAllText(Path.Combine(_folder, "矿石.json")))["name"]);
    }

    /// <summary>配置组文件名、内部名称及一条龙引用同时更新，其他字段保持原值。</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("Name")]
    public void RenameScriptGroupReferences_PublishesMatchingGroupName(string key)
    {
        var groups = Directory.CreateDirectory(Path.Combine(_folder, "groups")).FullName;
        var original = Path.Combine(groups, "采集.json");
        var flow = Path.Combine(_folder, "日常.json");
        File.WriteAllText(original, $$"""{"{{key}}":"采集","projects":[{"name":"采集"}],"extra":42}""");
        File.WriteAllText(flow, """{"TaskDefinitions":{"a":"采集"}}""");

        Assert.True(OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石",
            (_, e) => throw e, () => ScriptControlViewModel.TryRenameScriptGroupFile(groups, "采集", "矿石")));

        Assert.False(File.Exists(original));
        var group = JObject.Parse(File.ReadAllText(Path.Combine(groups, "矿石.json")));
        Assert.Equal("矿石", (string?)group[key]);
        Assert.Equal("采集", (string?)group["projects"]![0]!["name"]);
        Assert.Equal(42, (int)group["extra"]!);
        Assert.Equal("矿石", (string?)JObject.Parse(File.ReadAllText(flow))["TaskDefinitions"]!["a"]);
    }

    /// <summary>损坏或有歧义的配置组不做猜测，保留原文件。</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"Name":"旧名","name":"另一组"}""")]
    public void TryRenameScriptGroupFile_RejectsInvalidGroup(string json)
    {
        var original = Path.Combine(_folder, "采集.json");
        File.WriteAllText(original, json);
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            ScriptControlViewModel.TryRenameScriptGroupFile(_folder, "采集", "矿石"));
        Assert.Equal(json, File.ReadAllText(original));
        Assert.False(File.Exists(Path.Combine(_folder, "矿石.json")));
    }

    /// <summary>目标组已存在时不能替换它，也不删除原组。</summary>
    [Fact]
    public void TryRenameScriptGroupFile_LeavesExistingTargetAlone()
    {
        var original = Path.Combine(_folder, "采集.json");
        var target = Path.Combine(_folder, "矿石.json");
        File.WriteAllText(original, """{"name":"采集"}""");
        File.WriteAllText(target, """{"name":"矿石","index":7}""");
        Assert.ThrowsAny<IOException>(() => ScriptControlViewModel.TryRenameScriptGroupFile(_folder, "采集", "矿石"));
        Assert.Equal("""{"name":"采集"}""", File.ReadAllText(original));
        Assert.Equal("""{"name":"矿石","index":7}""", File.ReadAllText(target));
    }

    /// <summary>只读配置组不能发布新名称，旧文件和一条龙引用均保留，恢复写入后可重试。</summary>
    [Fact]
    public void RenameScriptGroupReferences_DoesNotMigrateWhenGroupCannotBeSaved()
    {
        var groups = Directory.CreateDirectory(Path.Combine(_folder, "groups")).FullName;
        var original = Path.Combine(groups, "采集.json");
        var target = Path.Combine(groups, "矿石.json");
        var flow = Path.Combine(_folder, "日常.json");
        const string groupJson = """{"name":"采集"}""";
        const string flowJson = """{"TaskDefinitions":{"a":"采集"}}""";
        File.WriteAllText(original, groupJson);
        File.WriteAllText(flow, flowJson);
        bool Rename() => OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石",
            (_, e) => throw e, () => ScriptControlViewModel.TryRenameScriptGroupFile(groups, "采集", "矿石"));

        File.SetAttributes(original, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Rename());
            Assert.Equal(groupJson, File.ReadAllText(original));
            Assert.False(File.Exists(target));
            Assert.Equal(flowJson, File.ReadAllText(flow));
        }
        finally
        {
            foreach (var path in Directory.GetFiles(groups))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        Assert.True(Rename());
        Assert.Equal("矿石", (string?)JObject.Parse(File.ReadAllText(target))["name"]);
        Assert.Equal("矿石", (string?)JObject.Parse(File.ReadAllText(flow))["TaskDefinitions"]!["a"]);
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

    /// <summary>其他实例已将旧格式升级并改名时，旧缓存中撞名的两个开关均应保留。</summary>
    [Fact]
    public void SyncScriptGroupReferences_LeavesConflictingLegacyCacheIntact()
    {
        var cached = new OneDragonFlowConfig
        {
            Name = "旧版",
            TaskEnabledList = new() { ["采集"] = false, ["矿石"] = true },
            TaskOrder = ["采集", "矿石"],
            NextTaskId = "采集"
        };
        var tasks = OneDragonTaskItem.CreateListFromConfig(cached);

        OneDragonFlowViewModel.SyncScriptGroupReferences([cached], cached, tasks, cached.Name, "采集", "矿石");

        Assert.Equal(new[] { "采集", "矿石" }, tasks.Select(t => t.Name));
        Assert.False(cached.TaskEnabledList["采集"]);
        Assert.True(cached.TaskEnabledList["矿石"]);
        Assert.Equal("采集", cached.NextTaskId);
    }

    /// <summary>临时被占用的配置在同一批内重试，重读后保留占用者的最新修改。</summary>
    [Fact]
    public void RenameScriptGroupReferences_RetriesBusyFileWithLatestValues()
    {
        var busy = Path.Combine(_folder, "a.json");
        var broken = Path.Combine(_folder, "b.json");
        File.WriteAllText(busy, """{"TaskDefinitions":{"a":"采集"}}""");
        File.WriteAllText(broken, "{");
        using var handle = File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        var errors = new List<string>();
        OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (path, _) =>
        {
            errors.Add(path);
            if (path == broken)
            {
                // 处理其他文件时解除占用，不依赖计时器或线程调度。
                handle.Dispose();
                File.WriteAllText(busy, """{"TaskDefinitions":{"a":"采集"},"AutoBossCompletedRunCount":7}""");
            }
        });
        Assert.Equal(broken, Assert.Single(errors));
        var saved = JObject.Parse(File.ReadAllText(busy));
        Assert.Equal("矿石", (string?)saved["TaskDefinitions"]!["a"]);
        Assert.Equal(7, (int)saved["AutoBossCompletedRunCount"]!);
    }

    /// <summary>持续被占用时只报告该文件一次，其他配置仍能完成更新。</summary>
    [Fact]
    public void RenameScriptGroupReferences_ReportsOnlyUnresolvedFiles()
    {
        var busy = Path.Combine(_folder, "日常.json");
        var other = Path.Combine(_folder, "周常.json");
        const string json = """{"TaskDefinitions":{"a":"采集"}}""";
        File.WriteAllText(busy, json);
        File.WriteAllText(other, json);
        var errors = new List<string>();
        using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石",
                (path, _) => errors.Add(path));
        }
        Assert.Equal(busy, Assert.Single(errors));
        Assert.Equal(json, File.ReadAllText(busy));
        Assert.Equal("矿石", (string?)JObject.Parse(File.ReadAllText(other))["TaskDefinitions"]!["a"]);
    }

    /// <summary>一份缓存同步失败不能中断其余文件的更新。</summary>
    [Fact]
    public void RenameScriptGroupReferences_ContinuesAfterNotificationFailure()
    {
        foreach (var name in new[] { "日常", "周常" })
        {
            File.WriteAllText(Path.Combine(_folder, name + ".json"), """{"TaskDefinitions":{"a":"采集"}}""");
        }

        var errors = new List<Exception>();
        void Fail(string name, string oldName, string newName) => throw new ArgumentException(name);
        OneDragonFlowConfigStore.ScriptGroupReferencesRenamed += Fail;
        try
        {
            OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (_, ex) => errors.Add(ex));
        }
        finally
        {
            OneDragonFlowConfigStore.ScriptGroupReferencesRenamed -= Fail;
        }

        Assert.Equal(2, errors.Count);
        foreach (var path in Directory.GetFiles(_folder, "*.json"))
        {
            Assert.Equal("矿石", (string?)JObject.Parse(File.ReadAllText(path))["TaskDefinitions"]!["a"]);
        }
    }

    /// <summary>模拟 A 加载、B 改名、A 修改开关和顺序后再保存，不丢本地编辑或恢复旧名。</summary>
    [Fact]
    public void PrepareTasksForSave_MergesNamesByIdAcrossInstances()
    {
        var path = Path.Combine(_folder, "日常.json");
        const string json = """
            {"Name":"日常","TaskDefinitions":{"a":"采集","b":"采集","c":"其他"},
             "TaskEnabledList":{"a":true,"b":false,"c":true},"TaskOrder":["a","b","c"]}
            """;
        File.WriteAllText(path, json);
        var cached = JsonConvert.DeserializeObject<OneDragonFlowConfig>(json)!;
        var other = JsonConvert.DeserializeObject<OneDragonFlowConfig>(json)!;
        var tasks = OneDragonTaskItem.CreateListFromConfig(cached);
        OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (_, e) => throw e);
        var latest = JsonConvert.DeserializeObject<OneDragonFlowConfig>(File.ReadAllText(path))!;
        tasks.RemoveAt(2);
        tasks.Reverse();
        tasks[0].IsEnabled = true;
        tasks.Add(new OneDragonTaskItem("新任务", "d"));
        cached.PartyName = "未保存的编辑";
        cached.AutoBossCompletedRunCount = 7;

        Assert.True(OneDragonFlowViewModel.PrepareTasksForSave(cached, tasks, latest));
        Assert.True(OneDragonFlowViewModel.PrepareTasksForSave(other, null, latest));

        Assert.Equal(new[] { "矿石", "矿石", "新任务" }, tasks.Select(t => t.Name));
        Assert.Equal(new[] { "矿石", "矿石", "其他" }, other.TaskDefinitions.Values);
        Assert.Equal(new[] { "b", "a", "d" }, cached.TaskOrder);
        Assert.Equal("矿石", cached.TaskDefinitions["b"]);
        Assert.True(cached.TaskEnabledList["b"]);
        Assert.DoesNotContain("c", cached.TaskDefinitions.Keys);
        Assert.Equal("未保存的编辑", cached.PartyName);
        Assert.Equal(7, cached.AutoBossCompletedRunCount);
    }

    /// <summary>其他实例修改涉及旧内置名的任务时，按 ID 合并规范名并保留本地开关。</summary>
    [Fact]
    public void PrepareTasksForSave_MergesLegacyBuiltInNamesById()
    {
        var cached = new OneDragonFlowConfig
        {
            TaskDefinitions = new() { ["a"] = "领取邮件", ["b"] = "普通" },
            TaskEnabledList = new() { ["a"] = true, ["b"] = false }
        };
        var tasks = OneDragonTaskItem.CreateListFromConfig(cached);
        tasks[0].IsEnabled = false;
        tasks[1].IsEnabled = true;
        var latest = new OneDragonFlowConfig { TaskDefinitions = new() { ["a"] = "新组", ["b"] = "领取邮件" } };

        Assert.True(OneDragonFlowViewModel.PrepareTasksForSave(cached, tasks, latest));
        Assert.Equal(new[] { "新组", "领取兑换码与邮件" }, tasks.Select(t => t.Name));
        Assert.Equal(new[] { ("a", "新组", false), ("b", "领取兑换码与邮件", true) },
            cached.TaskOrder.Select(id => (id, cached.TaskDefinitions[id], cached.TaskEnabledList[id])));
    }

    /// <summary>旧版无法按 ID 匹配其他实例的改动，保存前应保留现场。</summary>
    [Fact]
    public void PrepareTasksForSave_DoesNotOverwriteChangedLegacyReferences()
    {
        var cached = new OneDragonFlowConfig { TaskEnabledList = new() { ["采集"] = true } };
        var latest = new OneDragonFlowConfig { TaskEnabledList = new() { ["矿石"] = true } };
        var tasks = OneDragonTaskItem.CreateListFromConfig(cached);
        Assert.False(OneDragonFlowViewModel.PrepareTasksForSave(cached, tasks, latest));
        Assert.Empty(cached.TaskDefinitions);
        Assert.True(cached.TaskEnabledList["采集"]);
    }

    /// <summary>改名一条龙时用旧文件的最新内容合并，只在提交后通知页面。</summary>
    [Fact]
    public void TrySaveConfig_RenamesUsingOriginalFileAndKeepsLocalSwitch()
    {
        var oldPath = Path.Combine(_folder, "日常.json");
        var newPath = Path.Combine(_folder, "周常.json");
        var cached = new OneDragonFlowConfig
        {
            Name = "日常", TaskDefinitions = new() { ["a"] = "采集" }, TaskEnabledList = new() { ["a"] = true }
        };
        File.WriteAllText(oldPath, JsonConvert.SerializeObject(cached));
        var rows = OneDragonTaskItem.CreateListFromConfig(cached);
        rows[0].IsEnabled = false;
        OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石", (_, e) => throw e);
        cached.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(cached.Name))
            {
                Assert.True(File.Exists(newPath));
                Assert.False(File.Exists(oldPath));
            }
        };

        Assert.True(OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, rows, "周常"));
        var saved = JsonConvert.DeserializeObject<OneDragonFlowConfig>(File.ReadAllText(newPath))!;
        Assert.Equal("周常", cached.Name);
        Assert.Equal("周常", saved.Name);
        Assert.Equal("矿石", saved.TaskDefinitions["a"]);
        Assert.Equal("矿石", rows[0].Name);
        Assert.False(saved.TaskEnabledList["a"]);
    }

    /// <summary>目标被其他实例占用时，保留旧文件、已有目标和页面名称。</summary>
    [Fact]
    public void TrySaveConfig_RejectsOccupiedDestination()
    {
        var cached = new OneDragonFlowConfig { Name = "日常" };
        var original = Path.Combine(_folder, "日常.json");
        var target = Path.Combine(_folder, "周常.json");
        File.WriteAllText(original, "{}");
        File.WriteAllText(target, """{"Name":"周常"}""");
        Assert.ThrowsAny<IOException>(() => OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
        Assert.Equal("日常", cached.Name);
        Assert.Equal("{}", File.ReadAllText(original));
        Assert.Equal("""{"Name":"周常"}""", File.ReadAllText(target));
    }

    /// <summary>Windows 允许读但拒绝删除时不留下新文件，解除占用后可直接重试。</summary>
    [Fact]
    public void TrySaveConfig_LeavesNoTargetWhenOriginalIsInUse()
    {
        var cached = new OneDragonFlowConfig { Name = "日常" };
        var original = Path.Combine(_folder, "日常.json");
        var target = Path.Combine(_folder, "周常.json");
        const string json = """{"Name":"日常"}""";
        File.WriteAllText(original, json);

        using (File.Open(original, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() =>
                OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
            Assert.Equal("日常", cached.Name);
            Assert.Equal(json, File.ReadAllText(original));
            Assert.False(File.Exists(target));
        }

        Assert.True(OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
        Assert.Equal("周常", cached.Name);
        Assert.False(File.Exists(original));
        Assert.True(File.Exists(target));
    }

    /// <summary>两个名称均被占用时先报告旧文件共享冲突，不碰目标；解除占用后可以重试。</summary>
    [Fact]
    public void TrySaveConfig_ReservesOriginalBeforePublishingAndRetriesAfterBothHandlesClose()
    {
        var cached = new OneDragonFlowConfig { Name = "日常" };
        var original = Path.Combine(_folder, "日常.json");
        var target = Path.Combine(_folder, "周常.json");
        const string json = """{"Name":"日常"}""";
        File.WriteAllText(original, json);

        // 用独立进程也可持有的独占句柄模拟暂用目标。释放句柄时由持有者自己撤回。
        using (var other = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                   4096, FileOptions.DeleteOnClose))
        {
            other.WriteByte(42);
            using (File.Open(original, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = Assert.ThrowsAny<IOException>(() =>
                    OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
                Assert.Equal(32, error.HResult & 0xffff); // ERROR_SHARING_VIOLATION
                Assert.Equal("日常", cached.Name);
            }

            // 只解除源文件的占用仍不允许覆盖已有目标。
            Assert.ThrowsAny<IOException>(() =>
                OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
            other.Position = 0;
            Assert.Equal(42, other.ReadByte());
            Assert.Equal(json, File.ReadAllText(original));
        }

        Assert.True(OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
        Assert.False(File.Exists(original));
        Assert.Equal("周常", cached.Name);
        Assert.Equal("周常", JsonConvert.DeserializeObject<OneDragonFlowConfig>(File.ReadAllText(target))!.Name);
    }

    /// <summary>只读旧文件在发布目标前被拒绝，保留原始内容。</summary>
    [Fact]
    public void TrySaveConfig_DoesNotPublishWhenOriginalIsReadOnly()
    {
        var cached = new OneDragonFlowConfig { Name = "日常" };
        var original = Path.Combine(_folder, "日常.json");
        File.WriteAllText(original, "{}");
        var file = new FileInfo(original) { IsReadOnly = true };
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, null, "周常"));
            Assert.False(File.Exists(Path.Combine(_folder, "周常.json")));
            Assert.Equal("{}", File.ReadAllText(original));
            Assert.Equal("日常", cached.Name);
        }
        finally
        {
            file.IsReadOnly = false;
        }
    }

    /// <summary>旧版配置冲突时不能消费启动标记，也不能把已禁用的任务以旧开关启动。</summary>
    [Fact]
    public void TrySaveConfig_LeavesStartMarkerOnConflict()
    {
        var path = Path.Combine(_folder, "日常.json");
        var cached = new OneDragonFlowConfig
        {
            Name = "日常", TaskEnabledList = new() { ["采集"] = true }, NextTaskId = "采集"
        };
        var rows = OneDragonTaskItem.CreateListFromConfig(cached);
        rows[0].IsEnabled = false;
        const string changed = """{"Name":"日常","TaskEnabledList":{"矿石":true},"NextTaskId":"矿石"}""";
        File.WriteAllText(path, changed);
        Assert.False(OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, rows, consumeNextTask: true));
        Assert.Equal("采集", cached.NextTaskId);
        Assert.True(rows[0].IsNextTask);
        Assert.Equal(changed, File.ReadAllText(path));
    }

    /// <summary>旧配置保存或改名时，即使新旧任务名显示相同，也应将实际标记行的 ID 存为起点。</summary>
    [Theory]
    [InlineData("领取邮件", "采集", "周常")]
    [InlineData("采集", "领取邮件", null)]
    [InlineData("领取兑换码与邮件", "领取邮件", null)]
    [InlineData("领取兑换码与邮件", "领取邮件", "周常")]
    [InlineData("领取邮件", "领取兑换码与邮件", "周常")]
    public void TrySaveConfig_PreservesLegacyStartOnSaveOrRename(string first, string next, string? newName)
    {
        var cached = new OneDragonFlowConfig
        {
            Name = "日常", NextTaskId = next, TaskEnabledList = new() { [first] = true, [next] = true }
        };
        File.WriteAllText(Path.Combine(_folder, "日常.json"), JsonConvert.SerializeObject(cached));
        var rows = OneDragonTaskItem.CreateListFromConfig(cached);
        Assert.True(rows[1].IsNextTask);

        Assert.True(OneDragonFlowViewModel.TrySaveConfig(_folder, _folder, cached, rows, newName));
        var json = File.ReadAllText(Path.Combine(_folder, $"{newName ?? "日常"}.json"));
        var saved = JsonConvert.DeserializeObject<OneDragonFlowConfig>(json)!;
        Assert.Equal(rows[1].Id, saved.NextTaskId);
        Assert.Equal(rows[1].Id, Assert.Single(OneDragonTaskItem.CreateListFromConfig(saved), t => t.IsNextTask).Id);
    }

    /// <summary>确认前配置组已被改名时，拒绝整批新增；重新选择后一次提交并消费标记。</summary>
    [Fact]
    public void TrySaveConfig_RevalidatesNewGroupBeforeCommitting()
    {
        var groups = Directory.CreateDirectory(Path.Combine(_folder, "groups")).FullName;
        var path = Path.Combine(_folder, "日常.json");
        var cached = new OneDragonFlowConfig { Name = "日常", NextTaskId = "a" };
        var rows = new[] { new OneDragonTaskItem("领取邮件", "a"), new OneDragonTaskItem("采集", "b") };
        File.WriteAllText(Path.Combine(groups, "矿石.json"), "{}");
        Assert.False(OneDragonFlowViewModel.TrySaveConfig(_folder, groups, cached, rows));
        Assert.False(File.Exists(path));
        Assert.Empty(cached.TaskDefinitions);
        rows[1].Name = "矿石";
        Assert.True(OneDragonFlowViewModel.TrySaveConfig(_folder, groups, cached, rows, consumeNextTask: true));
        var saved = JsonConvert.DeserializeObject<OneDragonFlowConfig>(File.ReadAllText(path))!;
        Assert.Equal("矿石", saved.TaskDefinitions["b"]);
        Assert.Equal("领取兑换码与邮件", saved.TaskDefinitions["a"]);
        Assert.Empty(saved.NextTaskId);
        Assert.Empty(cached.NextTaskId);
    }

    /// <summary>写入和移动必须持有同一个独占文件句柄，通知订阅者前必须释放。</summary>
    [Fact]
    public void TryUpdate_SharesExclusiveLockWithGroupRenameAndReleasesBeforeNotification()
    {
        var lockPath = Path.Combine(_folder, ".write.lock");
        void AssertLocked() => Assert.ThrowsAny<IOException>(() => File.OpenWrite(lockPath).Dispose());
        Assert.True(OneDragonFlowConfigStore.TryUpdate(_folder, "日常", _ =>
        {
            AssertLocked();
            return new OneDragonFlowConfig { Name = "日常", TaskDefinitions = new() { ["a"] = "采集" } };
        }));
        var notified = false;
        void Saved(string name, string oldName, string newName)
        {
            using var handle = File.OpenWrite(lockPath);
            notified = true;
        }
        OneDragonFlowConfigStore.ScriptGroupReferencesRenamed += Saved;
        try
        {
            Assert.True(OneDragonFlowConfigStore.RenameScriptGroupReferences(_folder, "采集", "矿石",
                (_, e) => throw e, () => { AssertLocked(); return true; }));
            Assert.True(notified);
        }
        finally
        {
            OneDragonFlowConfigStore.ScriptGroupReferencesRenamed -= Saved;
        }
    }

    /// <summary>清理临时配置。</summary>
    public void Dispose() => Directory.Delete(_folder, true);
}
