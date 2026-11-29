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
/// S3：建树脚本 → 可落盘文档
/// </summary>
public class ComboTreeDocumentFactoryTests : ComboPersistTestBase
{
    private static readonly string[] Team = ["雷电将军", "行秋", "香菱", "班尼特"];

    private static ChatMessage Calls(params FunctionCallContent[] calls)
        => new(ChatRole.Assistant, [.. calls]);

    private static FunctionCallContent Call(string name, params (string Key, object? Value)[] arguments)
        => new($"call-{Guid.NewGuid():N}", name, arguments.ToDictionary(a => a.Key, a => a.Value));

    private static Avatar CreateAvatar(string name)
    {
        var avatar = (Avatar)RuntimeHelpers.GetUninitializedObject(typeof(Avatar));
        avatar.Name = name;
        avatar.ManualSkillCd = -1;
        return avatar;
    }

    private static Avatar[] CreateTeam() => [.. Team.Select(CreateAvatar)];

    private static ComboTreeExtractionResult Extract(params FunctionCallContent[] calls)
        => ComboTreeScriptExtractor.Extract([Calls(calls)]);

    [Fact]
    public void TryCreate_AssemblesDocumentFromMainAndFallback()
    {
        var main = Extract(
            Call("Sequence", ("name", "开场铺场")),
            Call("UseSkill", ("name", "雷神E"), ("avatarName", "雷电将军"), ("hold", false)),
            Call("SetManualSkillCd", ("avatarName", "雷电将军"), ("seconds", 18.0)),
            Call("End"),
            Call("BuildTree"));

        var fallback = Extract(
            Call("Attack", ("name", "兜底普攻"), ("avatarName", "班尼特")),
            Call("BuildTree"));

        var document = ComboTreeDocumentFactory.TryCreate(Team, main, fallback, fallbackDegraded: false, "test-model");

        Assert.NotNull(document);
        Assert.Equal(Team, document!.AvatarNames);
        Assert.Equal("test-model", document.Model);
        Assert.Equal(ComboTreeNodeTypes.Sequence, document.Main.Type);
        Assert.Equal(2, document.Main.CountNodes());

        // 兜底树的根是程序预建的 Sequence，工具调用只加了叶子 → 必须包回一层
        Assert.NotNull(document.Fallback);
        Assert.Equal(ComboTreeNodeTypes.Sequence, document.Fallback!.Type);
        Assert.Equal(ComboTreeDocumentFactory.FallbackRootName, document.Fallback.Name);
        Assert.Equal(ComboTreeNodeTypes.Attack, Assert.Single(document.Fallback.Children!).Type);

        Assert.NotNull(document.ManualSkillCds);
        Assert.Equal(18.0, document.ManualSkillCds!["雷电将军"]);
    }

    [Fact]
    public void TryCreate_FallbackManualCd_OverridesMain()
    {
        var main = Extract(
            Call("SetManualSkillCd", ("avatarName", "雷电将军"), ("seconds", 18.0)),
            Call("Sequence", ("name", "根")),
            Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
            Call("End"));

        var fallback = Extract(
            Call("SetManualSkillCd", ("avatarName", "雷电将军"), ("seconds", 22.5)),
            Call("Attack", ("name", "兜底普攻"), ("avatarName", "班尼特")));

        var document = ComboTreeDocumentFactory.TryCreate(Team, main, fallback, false, null);

        Assert.NotNull(document);
        Assert.Equal(22.5, document!.ManualSkillCds!["雷电将军"]);
    }

    [Fact]
    public void TryCreate_UnknownTools_ReturnsNull()
    {
        // 有节点没被识别：存下来的树会与运行时不一致，宁可本次不落盘
        var main = Extract(
            Call("Sequence", ("name", "根")),
            Call("HallucinatedNode", ("name", "幻觉节点")),
            Call("End"));

        var document = ComboTreeDocumentFactory.TryCreate(Team, main, null, false, null);

        Assert.Null(document);
        Assert.Contains("HallucinatedNode", main.UnknownTools);
    }

    [Fact]
    public void TryCreate_NoRoot_ReturnsNull()
    {
        var empty = ComboTreeScriptExtractor.Extract([]);

        var document = ComboTreeDocumentFactory.TryCreate(Team, empty, null, false, null);

        Assert.Null(document);
    }

    [Fact]
    public void TryCreate_EmptyTeam_ReturnsNull()
    {
        var main = Extract(
            Call("Sequence", ("name", "根")),
            Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
            Call("End"));

        Assert.Null(ComboTreeDocumentFactory.TryCreate([], main, null, false, null));
    }

    [Fact]
    public void TryCreate_MultipleFallbackNodes_WrappedInSingleSequence()
    {
        // 兜底构建器预建了根 Sequence，LLM 只往里加叶子：提取结果是一串平级叶子
        var fallback = Extract(
            Call("Attack", ("name", "普攻1"), ("avatarName", "班尼特")),
            Call("Charge", ("name", "重击"), ("avatarName", "班尼特")),
            Call("Jump", ("name", "跳跃"), ("avatarName", "班尼特")),
            Call("BuildTree"));

        var main = Extract(
            Call("Sequence", ("name", "根")),
            Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
            Call("End"));

        var document = ComboTreeDocumentFactory.TryCreate(Team, main, fallback, false, null);

        Assert.NotNull(document);
        var root = Assert.IsType<ComboTreeNodeDto>(document!.Fallback);
        Assert.Equal(ComboTreeNodeTypes.Sequence, root.Type);
        Assert.Equal(3, root.Children!.Count);
        Assert.Equal(["attack", "charge", "jump"], root.Children.Select(c => c.Type));
    }

    [Fact]
    public void TryCreate_DegradedFallback_MatchesRuntimeDegrade()
    {
        var main = Extract(
            Call("Sequence", ("name", "根")),
            Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
            Call("End"));

        var document = ComboTreeDocumentFactory.TryCreate(Team, main, null, fallbackDegraded: true, null);

        Assert.NotNull(document);
        var root = document!.Fallback!;
        Assert.Equal(ComboTreeNodeTypes.Sequence, root.Type);
        var child = Assert.Single(root.Children!);
        Assert.Equal(ComboTreeNodeTypes.Attack, child.Type);
        Assert.Equal(ComboTreeDocumentFactory.DegradedAttackName, child.Name);
        Assert.Equal(Team[0], child.Avatar);
    }

    [Fact]
    public void TryCreate_MultipleMainRoots_KeepsEffectiveRoot()
    {
        // CsTrees 的 _root 由最后一次「闭合后栈空」的复合节点设置，前面那棵不会被执行
        var main = Extract(
            Call("Sequence", ("name", "废弃的树")),
            Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
            Call("End"),
            Call("Sequence", ("name", "实际执行的树")),
            Call("UseSkill", ("name", "雷神E"), ("avatarName", "雷电将军")),
            Call("End"),
            Call("BuildTree"));

        Assert.Equal(2, main.Roots.Count);
        Assert.Equal("实际执行的树", main.EffectiveRoot!.Name);

        var document = ComboTreeDocumentFactory.TryCreate(Team, main, null, false, null);

        Assert.NotNull(document);
        Assert.Equal("实际执行的树", document!.Main.Name);
    }

    [Fact]
    public void Extract_EffectiveRoot_IgnoresTrailingTopLevelLeaf()
    {
        // 根已闭合后再冒出一个顶层叶子：它不会成为 _root，落盘时也不能顶掉真正的根
        var main = Extract(
            Call("Sequence", ("name", "根")),
            Call("Attack", ("name", "普攻"), ("avatarName", "行秋")),
            Call("End"),
            Call("Attack", ("name", "游离的叶子"), ("avatarName", "香菱")));

        Assert.Equal(2, main.Roots.Count);
        Assert.NotNull(main.EffectiveRoot);
        Assert.Equal("根", main.EffectiveRoot!.Name);
    }

    [Fact]
    public void BuildScript_ToDocument_ToDisk_ToReplay_MatchesLiveBuild()
    {
        var avatars = CreateTeam();

        var live = new AutoComboBuildBuilder(avatars)
            .WithBlackboard(new Blackboard())
            .Sequence("开场铺场")
                .UseSkill("雷神E", "雷电将军", false)
                .UseSkillIfReadyThenDoActionsByDuration("香菱站场7秒", "香菱", false, 7.0)
                    .Attack("普攻", "香菱")
                .End()
            .End();

        var liveAscii = Display.AsciiTree(live.Build());

        var extraction = Extract(
            Call("Sequence", ("name", "开场铺场")),
            Call("UseSkill", ("name", "雷神E"), ("avatarName", "雷电将军"), ("hold", false)),
            Call("UseSkillIfReadyThenDoActionsByDuration", ("name", "香菱站场7秒"), ("avatarName", "香菱"), ("hold", false), ("seconds", 7.0)),
            Call("Attack", ("name", "普攻"), ("avatarName", "香菱")),
            Call("End"),
            Call("End"),
            Call("BuildTree"));

        var document = ComboTreeDocumentFactory.TryCreate(Team, extraction, null, false, "test-model");
        Assert.NotNull(document);

        document!.Id = "script-to-disk";
        document.Name = "脚本落盘回放";
        var store = CreateStore();
        store.Save(document);

        var loaded = store.Load("script-to-disk");
        Assert.NotNull(loaded);

        var (main, _) = ComboTreeReplayer.ReplayDocument(loaded!, avatars, new Blackboard());

        Assert.Equal(liveAscii, Display.AsciiTree(main.Build()));
    }
}
