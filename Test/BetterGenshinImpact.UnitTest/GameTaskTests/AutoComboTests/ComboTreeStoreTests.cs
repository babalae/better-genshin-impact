using BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoComboTests;

/// <summary>
/// 连招树持久化的公共夹具：临时目录、示例文档、未初始化 Avatar
/// </summary>
public abstract class ComboPersistTestBase : IDisposable
{
    private readonly List<string> _tempDirs = [];

    protected ComboTreeStore CreateStore()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bgi-combo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return new ComboTreeStore(dir);
    }

    protected static ComboTreeDocument CreateSampleDocument(string id = "sample", string name = "雷神国家队·速切")
        => new()
        {
            Id = id,
            Name = name,
            AvatarNames = ["雷电将军", "行秋", "香菱", "班尼特"],
            BuiltAt = new DateTimeOffset(2026, 11, 29, 16, 1, 2, TimeSpan.FromHours(8)),
            Model = "test-model",
            Note = "开场雷神E接行秋EQ",
            ManualSkillCds = new Dictionary<string, double> { ["雷电将军"] = 18.0 },
            Main = new ComboTreeNodeDto
            {
                Type = ComboTreeNodeTypes.Sequence,
                Name = "开场铺场",
                Children =
                [
                    new ComboTreeNodeDto
                    {
                        Type = ComboTreeNodeTypes.UseSkill,
                        Name = "雷神E",
                        Avatar = "雷电将军",
                        Hold = false,
                    },
                    new ComboTreeNodeDto
                    {
                        Type = ComboTreeNodeTypes.UseBurst,
                        Name = "行秋Q",
                        Avatar = "行秋",
                    },
                    new ComboTreeNodeDto
                    {
                        Type = ComboTreeNodeTypes.UseSkillIfReadyThenDoActionsByDuration,
                        Name = "香菱站场7秒",
                        Avatar = "香菱",
                        Hold = false,
                        Seconds = 7.0,
                        Children =
                        [
                            new ComboTreeNodeDto
                            {
                                Type = ComboTreeNodeTypes.Attack,
                                Name = "普攻",
                                Avatar = "香菱",
                            },
                        ],
                    },
                ],
            },
            Fallback = new ComboTreeNodeDto
            {
                Type = ComboTreeNodeTypes.Sequence,
                Name = "兜底攻击序列",
                Children =
                [
                    new ComboTreeNodeDto
                    {
                        Type = ComboTreeNodeTypes.Attack,
                        Name = "降级普攻",
                        Avatar = "雷电将军",
                    },
                ],
            },
        };

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // 临时目录清理失败不影响测试结论
            }
        }

        _tempDirs.Clear();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// S1：文档 DTO 与文件存储
/// </summary>
public class ComboTreeStoreTests : ComboPersistTestBase
{
    [Fact]
    public void SaveThenLoad_RoundTripsEveryField()
    {
        var store = CreateStore();
        var document = CreateSampleDocument();

        store.Save(document);
        var loaded = store.Load(document.Id);

        Assert.NotNull(loaded);
        Assert.Equal(document.Name, loaded!.Name);
        Assert.Equal(document.AvatarNames, loaded.AvatarNames);
        Assert.Equal(document.BuiltAt, loaded.BuiltAt);
        Assert.Equal(document.Model, loaded.Model);
        Assert.Equal(document.Note, loaded.Note);
        Assert.Equal(18.0, loaded.ManualSkillCds!["雷电将军"]);

        // 结构：3 个直接子节点，第三个自身带 1 个子节点
        Assert.Equal(3, loaded.Main.Children!.Count);
        Assert.Equal(5, loaded.MainNodeCount);
        Assert.Equal(ComboTreeNodeTypes.Sequence, loaded.Main.Type);
        Assert.Equal(ComboTreeNodeTypes.UseSkillIfReadyThenDoActionsByDuration, loaded.Main.Children[2].Type);

        // 参数语义：false 与 null 必须能区分
        Assert.False(loaded.Main.Children[0].Hold);
        Assert.Null(loaded.Main.Children[1].Hold);
        Assert.Null(loaded.Main.Children[1].Seconds);
        Assert.Equal(7.0, loaded.Main.Children[2].Seconds);
        Assert.Single(loaded.Main.Children[2].Children!);
        Assert.NotNull(loaded.Fallback);
    }

    [Fact]
    public void Save_LeavesNoTemporaryFile()
    {
        var store = CreateStore();
        store.Save(CreateSampleDocument());

        Assert.Empty(Directory.GetFiles(store.RootDir, "*.tmp"));
    }

    [Fact]
    public void Save_TwiceOverwritesInPlace()
    {
        var store = CreateStore();
        var document = CreateSampleDocument();
        store.Save(document);

        document.Name = "改过的名字";
        store.Save(document);

        Assert.Equal("改过的名字", store.Load(document.Id)!.Name);
        Assert.Single(Directory.GetFiles(store.RootDir, "*.json"));
    }

    [Fact]
    public void Load_MissingId_ReturnsNull()
    {
        var store = CreateStore();
        Assert.Null(store.Load("nope"));
        Assert.False(store.TryLoad("nope", out _, out var error));
        Assert.Contains("不存在", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../evil")]
    [InlineData(@"..\evil")]
    public void Load_RejectsPathTraversal(string id)
    {
        var store = CreateStore();
        Assert.Throws<ArgumentException>(() => store.Load(id));
    }

    [Fact]
    public void Load_CorruptJson_QuarantinesFileAndReturnsNull()
    {
        var store = CreateStore();
        var path = Path.Combine(store.RootDir, "broken.json");
        File.WriteAllText(path, "{ this is not json ");

        Assert.Null(store.Load("broken"));

        // 文件被改名隔离，不静默删除，也不留在扫描范围内
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(store.RootDir, "*.corrupt-*"));
        Assert.Empty(store.List());
    }

    [Fact]
    public void Load_HigherSchemaVersion_RejectedWithoutQuarantine()
    {
        var store = CreateStore();
        var path = Path.Combine(store.RootDir, "future.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 99,
              "avatarNames": ["A"],
              "main": { "type": "sequence", "children": [ { "type": "attack", "avatar": "A" } ] }
            }
            """, new UTF8Encoding(false));

        Assert.False(store.TryLoad("future", out _, out var error));
        Assert.Contains("更高版本", error);

        // 版本高于当前不是"坏文件"，保留原样，等用户升级程序
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Load_UnknownNodeType_Rejected()
    {
        var store = CreateStore();
        File.WriteAllText(Path.Combine(store.RootDir, "unknown.json"), """
            {
              "avatarNames": ["A"],
              "main": { "type": "future_node_type", "avatar": "A" }
            }
            """, new UTF8Encoding(false));

        Assert.False(store.TryLoad("unknown", out _, out var error));
        Assert.Contains("未知节点类型", error);
    }

    [Fact]
    public void Load_HandwrittenFile_FillsIdAndNameFromFileName()
    {
        var store = CreateStore();
        File.WriteAllText(Path.Combine(store.RootDir, "handwritten.json"), """
            {
              // 手写文件允许注释与尾逗号
              "avatarNames": ["A"],
              "main": { "type": "sequence", "children": [ { "type": "attack", "avatar": "A" } ] },
            }
            """, new UTF8Encoding(false));

        var loaded = store.Load("handwritten");

        Assert.NotNull(loaded);
        Assert.Equal("handwritten", loaded!.Id);
        Assert.Equal("handwritten", loaded.Name);
        Assert.Equal(1, loaded.SchemaVersion);
    }

    [Fact]
    public void List_SortsByBuiltAtDescending_AndSurvivesCorruptFile()
    {
        var store = CreateStore();
        var older = CreateSampleDocument("older", "旧树");
        older.BuiltAt = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var newer = CreateSampleDocument("newer", "新树");
        newer.BuiltAt = new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

        store.Save(older);
        store.Save(newer);
        File.WriteAllText(Path.Combine(store.RootDir, "broken.json"), "not json at all");

        var list = store.List();

        Assert.Equal(new[] { "新树", "旧树" }, list.Select(s => s.Name));
    }

    [Fact]
    public void GroupByTeam_GroupsSameRosterRegardlessOfOrder()
    {
        var store = CreateStore();

        var a = CreateSampleDocument("a", "A队");
        a.AvatarNames.Clear();
        a.AvatarNames.AddRange(["雷电将军", "行秋"]);
        a.BuiltAt = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        var b = CreateSampleDocument("b", "B队");
        b.AvatarNames.Clear();
        b.AvatarNames.AddRange(["雷电将军", "香菱"]);
        b.BuiltAt = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

        var c = CreateSampleDocument("c", "A队·顺序颠倒");
        c.AvatarNames.Clear();
        c.AvatarNames.AddRange(["行秋", "雷电将军"]);
        c.BuiltAt = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

        store.Save(a);
        store.Save(b);
        store.Save(c);

        var groups = store.GroupByTeam();

        Assert.Equal(2, groups.Count);
        var sameRoster = groups.Single(g => g.Trees.Count == 2);
        Assert.Equal("雷电将军·行秋", sameRoster.TeamDisplayName); // 取组内最新一棵的原始顺序
        Assert.Equal(new[] { "A队", "A队·顺序颠倒" }, sameRoster.Trees.Select(t => t.Name));
        Assert.Single(groups.Single(g => g.Trees.Count == 1).Trees);
    }

    [Fact]
    public void Delete_MovesFileToTrashInsteadOfErasing()
    {
        var store = CreateStore();
        var document = CreateSampleDocument();
        store.Save(document);

        Assert.True(store.Delete(document.Id));
        Assert.False(File.Exists(Path.Combine(store.RootDir, document.Id + ".json")));
        Assert.Single(Directory.GetFiles(store.TrashDir, "*.json"));
        Assert.False(store.Delete(document.Id));
    }

    [Fact]
    public void SaveAs_CreatesIndependentCopyWithNewId()
    {
        var store = CreateStore();
        var source = CreateSampleDocument("origin", "原始");
        store.Save(source);

        var copy = store.SaveAs(source, "副本");

        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal("副本", copy.Name);
        Assert.Equal(source.MainNodeCount, copy.MainNodeCount);
        Assert.Equal(2, store.List().Count);

        // 改副本名字不影响原始
        store.Rename(copy.Id, "副本改名");
        Assert.Equal("原始", store.Load(source.Id)!.Name);
        Assert.Equal("副本改名", store.Load(copy.Id)!.Name);
    }

    [Fact]
    public void NewId_KeepsChineseAndStripsPunctuation()
    {
        var id = ComboTreeStore.NewId("雷神国家队·速切 v2");

        Assert.Matches(@"^\d{8}-\d{6}-", id);
        Assert.Contains("雷神国家队", id);
        Assert.DoesNotContain("·", id);
        Assert.DoesNotContain(" ", id);
    }

    [Fact]
    public void NewUniqueId_AvoidsCollisionWithinSameSecond()
    {
        var store = CreateStore();
        var first = store.NewUniqueId("同名");
        store.Save(CreateSampleDocument(first, "同名"));
        var second = store.NewUniqueId("同名");

        Assert.NotEqual(first, second);
    }
}
