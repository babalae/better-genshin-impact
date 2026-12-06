using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using CsTrees;
using CsTrees.Blackboard;
using CsTrees.Display;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoComboTests;

/// <summary>
/// S2：建树脚本提取与回放
/// </summary>
public class ComboTreeExtractorTests
{
    private static ChatMessage Calls(params FunctionCallContent[] calls)
        => new(ChatRole.Assistant, [.. calls]);

    private static FunctionCallContent Call(string name, params (string Key, object? Value)[] arguments)
        => new($"call-{Guid.NewGuid():N}", name, arguments.ToDictionary(a => a.Key, a => a.Value));

    [Fact]
    public void Extract_FoldsLinearCallsIntoNestedTree()
    {
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "开场铺场")),
                Call("UseSkill", ("name", "雷神E"), ("avatarName", "雷电将军"), ("hold", false)),
                Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
                Call("End"),
                Call("BuildTree")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        Assert.True(result.HasTree);
        var root = Assert.Single(result.Roots);
        Assert.Equal(ComboTreeNodeTypes.Sequence, root.Type);
        Assert.Equal("开场铺场", root.Name);
        Assert.Equal(2, root.Children!.Count);
        Assert.Equal(ComboTreeNodeTypes.UseSkill, root.Children[0].Type);
        Assert.Equal("雷电将军", root.Children[0].Avatar);
        Assert.False(root.Children[0].Hold);
        Assert.Equal(ComboTreeNodeTypes.Attack, root.Children[1].Type);
        Assert.Equal(5, result.FunctionCallCount);
    }

    [Fact]
    public void Extract_DeeplyNested_KeepsStructure()
    {
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "根")),
                Call("Selector", ("name", "选择")),
                Call("Sequence", ("name", "内部序列")),
                Call("Jump", ("name", "跳"), ("avatarName", "A")),
                Call("End"),
                Call("End"),
                Call("End")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);
        var root = Assert.Single(result.Roots);

        Assert.Equal("根", root.Name);
        Assert.Equal("选择", root.Children![0].Name);
        Assert.Equal("内部序列", root.Children[0].Children![0].Name);
        Assert.Equal(ComboTreeNodeTypes.Jump, root.Children[0].Children[0].Children![0].Type);
    }

    [Fact]
    public void Extract_BuildTree_ClosesRemainingScopes()
    {
        // LLM 忘记 End，只调 BuildTree：与 BuildToolsBase 的 while(FrameCount>0) End() 一致
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "根")),
                Call("Attack", ("name", "普攻"), ("avatarName", "A")),
                Call("BuildTree")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        var root = Assert.Single(result.Roots);
        Assert.Equal(ComboTreeNodeTypes.Sequence, root.Type);
        Assert.Single(root.Children!);
    }

    [Fact]
    public void Extract_IgnoresNodesAfterBuildTree()
    {
        // BuildTree 之后工具层会拒绝一切修改，提取必须同样忽略
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "根")),
                Call("Attack", ("name", "普攻"), ("avatarName", "A")),
                Call("End"),
                Call("BuildTree"),
                Call("Attack", ("name", "多余的"), ("avatarName", "A")),
                Call("End")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        var root = Assert.Single(result.Roots);
        Assert.Single(root.Children!);
        Assert.Equal("普攻", root.Children![0].Name);
    }

    [Fact]
    public void Extract_ResetTree_DiscardsEverythingBefore()
    {
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "废弃的树")),
                Call("Attack", ("name", "废弃节点"), ("avatarName", "A")),
                Call("ResetTree"),
                Call("Sequence", ("name", "重建的树")),
                Call("Jump", ("name", "跳"), ("avatarName", "B")),
                Call("End")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        Assert.Equal(1, result.ResetCount);
        var root = Assert.Single(result.Roots);
        Assert.Equal("重建的树", root.Name);
        Assert.Equal("跳", root.Children![0].Name);
    }

    [Fact]
    public void Extract_CollectsManualSkillCds_AndZeroCancels()
    {
        var messages = new[]
        {
            Calls(
                Call("SetManualSkillCd", ("avatarName", "雷电将军"), ("seconds", 18.0)),
                Call("SetManualSkillCd", ("avatarName", "行秋"), ("seconds", 9.5)),
                Call("SetManualSkillCd", ("avatarName", "行秋"), ("seconds", 0.0)),
                Call("Sequence", ("name", "根")),
                Call("Attack", ("name", "普攻"), ("avatarName", "A")),
                Call("End")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        Assert.Equal(18.0, result.ManualSkillCds["雷电将军"]);
        Assert.False(result.ManualSkillCds.ContainsKey("行秋"));
    }

    [Fact]
    public void Extract_ManualSkillCd_StillAppliesAfterBuildTree()
    {
        // SetManualSkillCd 不检查 builtTree，因此建树完成后调用仍然生效
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "根")),
                Call("Attack", ("name", "普攻"), ("avatarName", "A")),
                Call("End"),
                Call("BuildTree"),
                Call("SetManualSkillCd", ("avatarName", "香菱"), ("seconds", 12.0))),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        Assert.Equal(12.0, result.ManualSkillCds["香菱"]);
    }

    [Fact]
    public void Extract_UnknownTool_IsReportedNotSilentlyDropped()
    {
        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "根")),
                Call("HallucinatedNode", ("name", "幻觉")),
                Call("Attack", ("name", "普攻"), ("avatarName", "A")),
                Call("End")),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);

        Assert.Equal(new[] { "HallucinatedNode" }, result.UnknownTools);
        Assert.Single(result.Roots.Single().Children!);
    }

    [Fact]
    public void Extract_AcceptsJsonElementArguments()
    {
        // FunctionInvokingChatClient 反序列化后，参数值通常是 JsonElement 而不是原始类型
        var arguments = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(
            """{"name":"香菱站场","avatarName":"香菱","hold":true,"seconds":7}""")!;

        var messages = new[]
        {
            Calls(
                Call("Sequence", ("name", "根")),
                new FunctionCallContent("call-1", "UseSkillIfReadyThenDoActionsByDuration", arguments),
                new FunctionCallContent("call-2", "Attack", new Dictionary<string, object?>
                {
                    ["name"] = "普攻",
                    ["avatarName"] = "香菱",
                }),
                new FunctionCallContent("call-3", "End", new Dictionary<string, object?>()),
                new FunctionCallContent("call-4", "End", new Dictionary<string, object?>())),
        };

        var result = ComboTreeScriptExtractor.Extract(messages);
        var node = result.Roots.Single().Children![0];

        Assert.Equal("香菱站场", node.Name);
        Assert.Equal("香菱", node.Avatar);
        Assert.True(node.Hold);
        Assert.Equal(7.0, node.Seconds);
    }

    [Fact]
    public void Extract_EmptyMessages_ReturnsNoTree()
    {
        var result = ComboTreeScriptExtractor.Extract([]);

        Assert.False(result.HasTree);
        Assert.Empty(result.Roots);
        Assert.Equal(0, result.FunctionCallCount);
    }

    [Fact]
    public void ToolNameRoundTrip_IsStable()
    {
        foreach (var type in ComboTreeNodeTypes.All)
        {
            Assert.Equal(type, ComboTreeNodeTypes.ToSnakeCase(ComboTreeNodeTypes.ToPascalCase(type)));
        }

        Assert.Equal("use_skill_if_ready_then_do_actions_by_duration",
            ComboTreeNodeTypes.ToSnakeCase("UseSkillIfReadyThenDoActionsByDuration"));
        Assert.Equal("parallel_all", ComboTreeNodeTypes.ToSnakeCase("ParallelAll"));
    }
}

/// <summary>
/// 回放：树结构必须与现场建树完全等价
/// </summary>
public class ComboTreeReplayerTests : ComboPersistTestBase
{
    private static Avatar CreateAvatar(string name)
    {
        // Avatar 的构造函数依赖 GameRuntime / CombatScenes / 截图区域，
        // 但回放与 Build 只持有引用并读取 Name，因此跳过构造函数即可离线验证
        var avatar = (Avatar)RuntimeHelpers.GetUninitializedObject(typeof(Avatar));
        avatar.Name = name;
        avatar.ManualSkillCd = -1;
        return avatar;
    }

    private static Avatar[] CreateTeam() =>
        [CreateAvatar("雷电将军"), CreateAvatar("行秋"), CreateAvatar("香菱"), CreateAvatar("班尼特")];

    [Fact]
    public void Replay_ProducesSameAsciiAsLiveBuild()
    {
        var avatars = CreateTeam();

        var live = new AutoComboBuildBuilder(avatars)
            .WithBlackboard(new Blackboard())
            .Sequence("开场铺场")
                .UseSkill("雷神E", "雷电将军", false)
                .UseBurst("行秋Q", "行秋")
                .UseSkillIfReadyThenDoActionsByDuration("香菱站场7秒", "香菱", false, 7.0)
                    .Attack("普攻", "香菱")
                .End()
            .End();

        var liveAscii = Display.AsciiTree(live.Build());

        var dto = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = "开场铺场",
            Children =
            [
                new ComboTreeNodeDto
                {
                    Type = ComboTreeNodeTypes.UseSkill, Name = "雷神E", Avatar = "雷电将军", Hold = false,
                },
                new ComboTreeNodeDto
                {
                    Type = ComboTreeNodeTypes.UseBurst, Name = "行秋Q", Avatar = "行秋",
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
                        new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Attack, Name = "普攻", Avatar = "香菱" },
                    ],
                },
            ],
        };

        var replayed = ComboTreeReplayer.ReplayMain(dto, avatars, new Blackboard());
        var replayedAscii = Display.AsciiTree(replayed.Build());

        Assert.Equal(liveAscii, replayedAscii);
    }

    [Fact]
    public void Replay_AllClassicComposites_Supported()
    {
        var avatars = CreateTeam();
        var dto = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = "根",
            Children =
            [
                new ComboTreeNodeDto
                {
                    Type = ComboTreeNodeTypes.Selector, Name = "选择",
                    Children = [new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Jump, Name = "跳", Avatar = "行秋" }],
                },
                new ComboTreeNodeDto
                {
                    Type = ComboTreeNodeTypes.ParallelAll, Name = "并行全",
                    Children = [new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Charge, Name = "重击", Avatar = "香菱" }],
                },
                new ComboTreeNodeDto
                {
                    Type = ComboTreeNodeTypes.ParallelOne, Name = "并行一",
                    Children = [new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Dash, Name = "冲刺", Avatar = "班尼特", Seconds = 1 }],
                },
            ],
        };

        var builder = ComboTreeReplayer.ReplayMain(dto, avatars, new Blackboard());
        var ascii = Display.AsciiTree(builder.Build());

        Assert.Contains("选择", ascii);
        Assert.Contains("并行全", ascii);
        Assert.Contains("并行一", ascii);
    }

    [Fact]
    public void Replay_MissingAvatar_ThrowsFormatException()
    {
        var dto = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = "根",
            Children = [new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Attack, Name = "缺角色" }],
        };

        var ex = Assert.Throws<FormatException>(
            () => ComboTreeReplayer.ReplayMain(dto, CreateTeam(), new Blackboard()));
        Assert.Contains("avatar", ex.Message);
    }

    [Fact]
    public void Replay_EmptyComposite_ThrowsFormatException()
    {
        var dto = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = "空序列",
            Children = [],
        };

        Assert.Throws<FormatException>(
            () => ComboTreeReplayer.ReplayMain(dto, CreateTeam(), new Blackboard()));
    }

    [Fact]
    public void Replay_UnknownType_ThrowsNotSupported()
    {
        var dto = new ComboTreeNodeDto { Type = "future_node", Name = "未来节点" };

        Assert.Throws<NotSupportedException>(
            () => ComboTreeReplayer.ReplayMain(dto, CreateTeam(), new Blackboard()));
    }

    [Fact]
    public void ReplayFallback_WrapsSequenceRoot()
    {
        var avatars = CreateTeam();
        var dto = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = "兜底攻击序列",
            Children =
            [
                new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Attack, Name = "普攻", Avatar = "雷电将军" },
                new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Walk, Name = "走", Avatar = "行秋", Direction = "w", Seconds = 1.5 },
            ],
        };

        var builder = ComboTreeReplayer.ReplayFallback(dto, avatars, new Blackboard());
        var ascii = Display.AsciiTree(builder.Build());

        Assert.Contains("兜底攻击序列", ascii);
        Assert.Contains("普攻", ascii);
        Assert.Contains("走", ascii);
    }

    [Fact]
    public void ReplayFallback_SingleLeaf_IsWrappedInSequence()
    {
        var dto = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Jump,
            Name = "单跳",
            Avatar = "雷电将军",
        };

        var ascii = Display.AsciiTree(ComboTreeReplayer.ReplayFallback(dto, CreateTeam(), new Blackboard()).Build());

        Assert.Contains("兜底攻击序列", ascii);
        Assert.Contains("单跳", ascii);
    }

    [Fact]
    public void ReplayDocument_MissingFallback_DegradesToSingleAttack()
    {
        var document = new ComboTreeDocument
        {
            Id = "doc",
            Name = "无兜底",
            AvatarNames = ["雷电将军"],
            Main = new ComboTreeNodeDto
            {
                Type = ComboTreeNodeTypes.Sequence,
                Name = "根",
                Children = [new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Attack, Name = "普攻", Avatar = "雷电将军" }],
            },
        };

        var (main, fallback) = ComboTreeReplayer.ReplayDocument(document, CreateTeam(), new Blackboard());

        Assert.NotNull(main.Build());
        var ascii = Display.AsciiTree(fallback.Build());
        Assert.Contains("降级普攻", ascii);
    }

    /// <summary>
    /// 全部已声明节点类型都能回放：新增节点忘了写 case 时这里会红
    /// </summary>
    [Theory]
    [MemberData(nameof(AllNodeTypes))]
    public void Replay_SupportsEveryDeclaredNodeType(string type)
    {
        var avatars = CreateTeam();
        var wrapper = new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = "根",
            Children = [CreateMinimalValidNode(type)],
        };

        var builder = ComboTreeReplayer.ReplayMain(wrapper, avatars, new Blackboard());

        Assert.NotNull(builder.Build());
    }

    public static IEnumerable<object[]> AllNodeTypes() =>
        ComboTreeNodeTypes.All.OrderBy(t => t, StringComparer.Ordinal).Select(t => new object[] { t });

    private static ComboTreeNodeDto CreateMinimalValidNode(string type)
    {
        const string avatar = "雷电将军";
        var leaf = new ComboTreeNodeDto { Type = ComboTreeNodeTypes.Attack, Name = "普攻", Avatar = avatar };

        return type switch
        {
            ComboTreeNodeTypes.Sequence or ComboTreeNodeTypes.Selector
                or ComboTreeNodeTypes.ParallelAll or ComboTreeNodeTypes.ParallelOne
                => new ComboTreeNodeDto { Type = type, Name = type, Children = [leaf] },

            ComboTreeNodeTypes.UseSkillIfReadyThenDoActionsByDuration
                => new ComboTreeNodeDto
                {
                    Type = type, Name = type, Avatar = avatar, Hold = false, Seconds = 3, Children = [leaf],
                },

            ComboTreeNodeTypes.UseSkillIfReadyThenDoActionsByCount
                => new ComboTreeNodeDto
                {
                    Type = type, Name = type, Avatar = avatar, Hold = false, Times = 2, Children = [leaf],
                },

            ComboTreeNodeTypes.UseBurstIfReadyThenDoActionsByDuration
                => new ComboTreeNodeDto
                {
                    Type = type, Name = type, Avatar = avatar, Seconds = 3, Children = [leaf],
                },

            ComboTreeNodeTypes.UseBurstIfReadyThenDoActionsByCount
                => new ComboTreeNodeDto
                {
                    Type = type, Name = type, Avatar = avatar, Times = 2, Children = [leaf],
                },

            ComboTreeNodeTypes.Walk
                => new ComboTreeNodeDto { Type = type, Name = type, Avatar = avatar, Direction = "w", Seconds = 1 },

            ComboTreeNodeTypes.Dash
                => new ComboTreeNodeDto { Type = type, Name = type, Avatar = avatar, Seconds = 1 },

            _ => new ComboTreeNodeDto { Type = type, Name = type, Avatar = avatar, Hold = false },
        };
    }

    /// <summary>
    /// 端到端：建树脚本 → 提取 → 落盘 → 读盘 → 回放，最终树结构必须与现场建树逐字一致。
    /// 这条链是 S1+S2 的核心验收点，全程不碰游戏、不碰网络、不碰模型
    /// </summary>
    [Fact]
    public void Script_ToDisk_ToReplay_MatchesLiveBuildExactly()
    {
        var avatars = CreateTeam();

        // 1. 现场建树：模拟 LLM 建出来的结构
        var live = new AutoComboBuildBuilder(avatars)
            .WithBlackboard(new Blackboard())
            .Sequence("开场铺场")
                .UseSkill("雷神E", "雷电将军", false)
                .UseSkillIfReadyThenDoActionsByCount("香菱站场", "香菱", false, 3)
                    .Attack("普攻", "香菱")
                .End()
            .End();
        var liveAscii = Display.AsciiTree(live.Build());

        // 2. 同一次建树的工具调用记录
        var messages = new[]
        {
            new ChatMessage(ChatRole.Assistant,
            [
                new FunctionCallContent("c1", "Sequence", new Dictionary<string, object?> { ["name"] = "开场铺场" }),
                new FunctionCallContent("c2", "UseSkill", new Dictionary<string, object?>
                {
                    ["name"] = "雷神E", ["avatarName"] = "雷电将军", ["hold"] = false,
                }),
                new FunctionCallContent("c3", "UseSkillIfReadyThenDoActionsByCount", new Dictionary<string, object?>
                {
                    ["name"] = "香菱站场", ["avatarName"] = "香菱", ["hold"] = false, ["times"] = 3,
                }),
                new FunctionCallContent("c4", "Attack", new Dictionary<string, object?>
                {
                    ["name"] = "普攻", ["avatarName"] = "香菱",
                }),
                new FunctionCallContent("c5", "End", new Dictionary<string, object?>()),
                new FunctionCallContent("c6", "SetManualSkillCd", new Dictionary<string, object?>
                {
                    ["avatarName"] = "雷电将军", ["seconds"] = 18.0,
                }),
                new FunctionCallContent("c7", "End", new Dictionary<string, object?>()),
                new FunctionCallContent("c8", "BuildTree", new Dictionary<string, object?>()),
            ]),
        };

        // 3. 提取 + 落盘
        var extraction = ComboTreeScriptExtractor.Extract(messages);
        Assert.Empty(extraction.UnknownTools);

        var store = CreateStore();
        var document = new ComboTreeDocument
        {
            Id = ComboTreeStore.NewId("雷神国家队"),
            Name = "雷神国家队",
            AvatarNames = [.. avatars.Select(a => a.Name)],
            Main = Assert.Single(extraction.Roots),
            ManualSkillCds = new Dictionary<string, double>(extraction.ManualSkillCds),
        };
        store.Save(document);

        // 4. 读盘 + 回放（换一个全新的黑板，模拟进程重启后的全新会话）
        var loaded = store.Load(document.Id);
        Assert.NotNull(loaded);
        Assert.Equal(18.0, loaded!.ManualSkillCds!["雷电将军"]);

        var replayed = ComboTreeReplayer.ReplayMain(loaded.Main, avatars, new Blackboard());
        var replayedAscii = Display.AsciiTree(replayed.Build());

        Assert.Equal(liveAscii, replayedAscii);
    }
}

/// <summary>
/// 词汇表对齐：Catalog 工厂方法、type 常量、回放分支三者必须完全一致
/// </summary>
public class ComboTreeVocabularyTests
{
    [Fact]
    public void MainBuilderFluentMethods_MatchDeclaredNodeTypes()
    {
        var declared = GetFluentNodeMethods(typeof(AutoComboBuildBuilder), typeof(AutoComboBuildBuilder));

        Assert.Equal(
            ComboTreeNodeTypes.All.OrderBy(t => t, StringComparer.Ordinal),
            declared.OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public void FallbackBuilderFluentMethods_MatchFallbackVocabulary()
    {
        var declared = GetFluentNodeMethods(
            typeof(AutoComboBuildFallbackBuilder), typeof(AutoComboBuildFallbackBuilder));

        string[] expected =
        [
            ComboTreeNodeTypes.Attack, ComboTreeNodeTypes.Charge, ComboTreeNodeTypes.Walk,
            ComboTreeNodeTypes.Dash, ComboTreeNodeTypes.Jump,
        ];

        Assert.Equal(
            expected.OrderBy(t => t, StringComparer.Ordinal),
            declared.OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public void CompositesAndLeaves_AreDisjointAndCoverAll()
    {
        Assert.Empty(ComboTreeNodeTypes.Leaves.Intersect(ComboTreeNodeTypes.Composites));
        Assert.Equal(
            ComboTreeNodeTypes.All.OrderBy(t => t, StringComparer.Ordinal),
            ComboTreeNodeTypes.Leaves.Concat(ComboTreeNodeTypes.Composites).OrderBy(t => t, StringComparer.Ordinal));
    }

    /// <summary>
    /// 取源生成器产出的 fluent 节点方法（返回构建器自身、声明在当前类型上），转成 type 名
    /// </summary>
    private static HashSet<string> GetFluentNodeMethods(Type builderType, Type returnType)
        => builderType
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType == returnType)
            .Select(m => ComboTreeNodeTypes.ToSnakeCase(m.Name))
            .ToHashSet(StringComparer.Ordinal);
}
