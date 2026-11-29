using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using CsTrees;
using CsTrees.Blackboard;
using CsTrees.Composites;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 把持久化的节点树回放成构建器
/// <para>
/// 用显式 <c>switch</c> 而不是反射：编译期可查、IDE 可跳转，新增节点漏写会落到 default 抛错，
/// 而不是静默跳过。代价是加节点要改两处（Catalog 与这里），由词汇表对齐测试守住。
/// </para>
/// <para>
/// 回放只是"重新调用一遍建树时 LLM 调用过的方法"，因此产出的构建器与 LLM 现场建出来的完全等价，
/// 且不依赖任何模型、网络或对话历史。
/// </para>
/// </summary>
public static class ComboTreeReplayer
{
    /// <summary>
    /// 回放主连招树
    /// </summary>
    /// <param name="root">树根</param>
    /// <param name="avatars">当前队伍成员实例（由调用方从游戏内识别）</param>
    /// <param name="blackboard">黑板，与兜底树共用同一个实例</param>
    public static AutoComboBuildBuilder ReplayMain(ComboTreeNodeDto root, Avatar[] avatars, Blackboard blackboard)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(avatars);
        ArgumentNullException.ThrowIfNull(blackboard);

        var builder = new AutoComboBuildBuilder(avatars).WithBlackboard(blackboard);
        AppendMainNode(builder, root);
        return builder;
    }

    /// <summary>
    /// 回放兜底攻击树
    /// <para>
    /// 兜底构建器的词汇表只有 5 个基础动作，根 Sequence 由程序预建（与 <c>BuildFallbackTreeAsync</c> 一致），
    /// 因此这里不接受任意复合节点
    /// </para>
    /// </summary>
    public static AutoComboBuildFallbackBuilder ReplayFallback(
        ComboTreeNodeDto root, Avatar[] avatars, Blackboard blackboard)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(avatars);
        ArgumentNullException.ThrowIfNull(blackboard);

        var builder = new AutoComboBuildFallbackBuilder(avatars).WithBlackboard(blackboard);

        if (root.Type == ComboTreeNodeTypes.Sequence)
        {
            var name = string.IsNullOrWhiteSpace(root.Name) ? "兜底攻击序列" : root.Name;
            builder.PushComposite(children => new Sequence(name, true, children));
            foreach (var child in RequireChildren(root))
            {
                AppendFallbackLeaf(builder, child);
            }

            builder.End();
            return builder;
        }

        if (IsFallbackLeaf(root.Type))
        {
            builder.PushComposite(children => new Sequence("兜底攻击序列", true, children));
            AppendFallbackLeaf(builder, root);
            builder.End();
            return builder;
        }

        throw new NotSupportedException(
            $"兜底树不支持节点类型「{root.Type}」，只支持 sequence 根节点与基础动作叶子（attack/charge/walk/dash/jump）");
    }

    /// <summary>
    /// 一次性回放整份文档。兜底树缺失时降级为「单个普攻叶子」，
    /// 与建树时兜底失败的降级策略保持一致
    /// </summary>
    public static (AutoComboBuildBuilder Main, AutoComboBuildFallbackBuilder Fallback) ReplayDocument(
        ComboTreeDocument document, Avatar[] avatars, Blackboard blackboard)
    {
        ArgumentNullException.ThrowIfNull(document);

        var main = ReplayMain(document.Main, avatars, blackboard);
        var fallback = document.Fallback is null
            ? BuildDegradedFallback(avatars, blackboard)
            : ReplayFallback(document.Fallback, avatars, blackboard);

        return (main, fallback);
    }

    /// <summary>
    /// 降级兜底树：队伍第一个角色普攻一次
    /// </summary>
    public static AutoComboBuildFallbackBuilder BuildDegradedFallback(Avatar[] avatars, Blackboard blackboard)
    {
        ArgumentNullException.ThrowIfNull(avatars);
        ArgumentNullException.ThrowIfNull(blackboard);
        if (avatars.Length == 0)
        {
            throw new ArgumentException("队伍为空，无法构建兜底树", nameof(avatars));
        }

        return new AutoComboBuildFallbackBuilder(avatars)
            .WithBlackboard(blackboard)
            .PushComposite(children => new Sequence("兜底攻击序列", true, children))
                .Attack("降级普攻", avatars[0].Name)
            .End();
    }

    // ── 主树 ────────────────────────────────────────────────────────

    private static void AppendMainNode(AutoComboBuildBuilder builder, ComboTreeNodeDto node)
    {
        switch (node.Type)
        {
            // 经典复合：打开作用域 → 子节点 → 关闭
            case ComboTreeNodeTypes.Sequence:
                builder.Sequence(node.Name);
                AppendMainChildren(builder, node);
                builder.End();
                break;

            case ComboTreeNodeTypes.Selector:
                builder.Selector(node.Name);
                AppendMainChildren(builder, node);
                builder.End();
                break;

            case ComboTreeNodeTypes.ParallelAll:
                builder.ParallelAll(node.Name);
                AppendMainChildren(builder, node);
                builder.End();
                break;

            case ComboTreeNodeTypes.ParallelOne:
                builder.ParallelOne(node.Name);
                AppendMainChildren(builder, node);
                builder.End();
                break;

            // 技能复合：注意战技类有 hold，爆发类没有
            case ComboTreeNodeTypes.UseSkillIfReadyThenDoActionsByDuration:
                builder.UseSkillIfReadyThenDoActionsByDuration(
                    node.Name, RequireAvatar(node), node.Hold ?? false, RequireSeconds(node));
                AppendMainChildren(builder, node);
                builder.End();
                break;

            case ComboTreeNodeTypes.UseSkillIfReadyThenDoActionsByCount:
                builder.UseSkillIfReadyThenDoActionsByCount(
                    node.Name, RequireAvatar(node), node.Hold ?? false, RequireTimes(node));
                AppendMainChildren(builder, node);
                builder.End();
                break;

            case ComboTreeNodeTypes.UseBurstIfReadyThenDoActionsByDuration:
                builder.UseBurstIfReadyThenDoActionsByDuration(
                    node.Name, RequireAvatar(node), RequireSeconds(node));
                AppendMainChildren(builder, node);
                builder.End();
                break;

            case ComboTreeNodeTypes.UseBurstIfReadyThenDoActionsByCount:
                builder.UseBurstIfReadyThenDoActionsByCount(
                    node.Name, RequireAvatar(node), RequireTimes(node));
                AppendMainChildren(builder, node);
                builder.End();
                break;

            // 叶子
            case ComboTreeNodeTypes.UseSkill:
                builder.UseSkill(node.Name, RequireAvatar(node), node.Hold ?? false);
                break;

            case ComboTreeNodeTypes.UseSkillIfReady:
                builder.UseSkillIfReady(node.Name, RequireAvatar(node), node.Hold ?? false);
                break;

            case ComboTreeNodeTypes.UseBurst:
                builder.UseBurst(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.IsSkillReady:
                builder.IsSkillReady(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.IsBurstReady:
                builder.IsBurstReady(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.UseBurstIfReady:
                builder.UseBurstIfReady(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.Attack:
                builder.Attack(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.Charge:
                builder.Charge(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.Walk:
                builder.Walk(node.Name, RequireAvatar(node), RequireDirection(node), RequireSeconds(node));
                break;

            case ComboTreeNodeTypes.Dash:
                builder.Dash(node.Name, RequireAvatar(node), RequireSeconds(node));
                break;

            case ComboTreeNodeTypes.Jump:
                builder.Jump(node.Name, RequireAvatar(node));
                break;

            default:
                throw Unsupported(node);
        }
    }

    private static void AppendMainChildren(AutoComboBuildBuilder builder, ComboTreeNodeDto node)
    {
        foreach (var child in RequireChildren(node))
        {
            AppendMainNode(builder, child);
        }
    }

    // ── 兜底树 ──────────────────────────────────────────────────────

    private static bool IsFallbackLeaf(string type) => type is
        ComboTreeNodeTypes.Attack or ComboTreeNodeTypes.Charge or ComboTreeNodeTypes.Walk
        or ComboTreeNodeTypes.Dash or ComboTreeNodeTypes.Jump;

    private static void AppendFallbackLeaf(AutoComboBuildFallbackBuilder builder, ComboTreeNodeDto node)
    {
        switch (node.Type)
        {
            case ComboTreeNodeTypes.Attack:
                builder.Attack(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.Charge:
                builder.Charge(node.Name, RequireAvatar(node));
                break;

            case ComboTreeNodeTypes.Walk:
                builder.Walk(node.Name, RequireAvatar(node), RequireDirection(node), RequireSeconds(node));
                break;

            case ComboTreeNodeTypes.Dash:
                builder.Dash(node.Name, RequireAvatar(node), RequireSeconds(node));
                break;

            case ComboTreeNodeTypes.Jump:
                builder.Jump(node.Name, RequireAvatar(node));
                break;

            default:
                throw Unsupported(node);
        }
    }

    // ── 参数校验：缺失时给出可定位的错误，而不是让 CsTrees 抛空引用 ──────

    private static string RequireAvatar(ComboTreeNodeDto node)
        => string.IsNullOrWhiteSpace(node.Avatar)
            ? throw new FormatException($"节点「{node.Name}」({node.Type}) 缺少 avatar 参数")
            : node.Avatar;

    private static double RequireSeconds(ComboTreeNodeDto node)
        => node.Seconds ?? throw new FormatException($"节点「{node.Name}」({node.Type}) 缺少 seconds 参数");

    private static int RequireTimes(ComboTreeNodeDto node)
        => node.Times ?? throw new FormatException($"节点「{node.Name}」({node.Type}) 缺少 times 参数");

    private static string RequireDirection(ComboTreeNodeDto node)
        => string.IsNullOrWhiteSpace(node.Direction)
            ? throw new FormatException($"节点「{node.Name}」({node.Type}) 缺少 direction 参数")
            : node.Direction;

    private static IReadOnlyList<ComboTreeNodeDto> RequireChildren(ComboTreeNodeDto node)
    {
        if (node.Children is not { Count: > 0 })
        {
            throw new FormatException($"复合节点「{node.Name}」({node.Type}) 没有任何子节点，无法构建");
        }

        return node.Children;
    }

    private static NotSupportedException Unsupported(ComboTreeNodeDto node)
        => new($"未知节点类型「{node.Type}」（节点名：{node.Name}），可能是更高版本创建的树");
}
