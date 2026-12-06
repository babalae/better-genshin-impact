using System;
using System.Collections.Generic;
using System.Text;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 连招行为树节点词汇表
/// <para>
/// type 与建树工具名严格一一对应（snake_case ↔ PascalCase），是树文件、GUI 编辑器、
/// LLM 改树共用的稳定契约。取值来自 <see cref="ComboBuild.AutoComboBuildCatalog"/>、
/// <see cref="ComboBuild.AutoComboBuildFallbackCatalog"/> 与
/// <see cref="ComboBuild.ClassicCompositesCatalog"/> 的工厂方法名。
/// </para>
/// <para>
/// 新增节点时必须同时更新三处：Catalog 工厂方法、本表常量、<see cref="ComboTreeReplayer"/> 的 case。
/// 词汇表对齐测试会守住这三者的一致性。
/// </para>
/// </summary>
public static class ComboTreeNodeTypes
{
    // ── 叶子：元素战技 / 爆发相关（6）────────────────────────────────

    /// <summary>使用元素战技E，不检查冷却</summary>
    public const string UseSkill = "use_skill";

    /// <summary>检查并使用元素战技E，冷却中返回失败</summary>
    public const string UseSkillIfReady = "use_skill_if_ready";

    /// <summary>使用元素爆发Q，能量不足时静默跳过</summary>
    public const string UseBurst = "use_burst";

    /// <summary>查询元素战技E是否就绪</summary>
    public const string IsSkillReady = "is_skill_ready";

    /// <summary>查询元素爆发Q是否就绪</summary>
    public const string IsBurstReady = "is_burst_ready";

    /// <summary>检查并使用元素爆发Q，未就绪返回失败</summary>
    public const string UseBurstIfReady = "use_burst_if_ready";

    // ── 叶子：基础动作（5）──────────────────────────────────────────

    /// <summary>普攻</summary>
    public const string Attack = "attack";

    /// <summary>重击</summary>
    public const string Charge = "charge";

    /// <summary>朝指定方向行走指定秒数</summary>
    public const string Walk = "walk";

    /// <summary>冲刺指定秒数</summary>
    public const string Dash = "dash";

    /// <summary>跳跃一次</summary>
    public const string Jump = "jump";

    // ── 复合：技能就绪后按时长/轮数循环子节点（4）───────────────────

    /// <summary>战技就绪后释放，并在随后指定秒数内循环执行子节点</summary>
    public const string UseSkillIfReadyThenDoActionsByDuration = "use_skill_if_ready_then_do_actions_by_duration";

    /// <summary>战技就绪后释放，并在随后指定轮数内循环执行子节点</summary>
    public const string UseSkillIfReadyThenDoActionsByCount = "use_skill_if_ready_then_do_actions_by_count";

    /// <summary>爆发就绪后释放，并在随后指定秒数内循环执行子节点</summary>
    public const string UseBurstIfReadyThenDoActionsByDuration = "use_burst_if_ready_then_do_actions_by_duration";

    /// <summary>爆发就绪后释放，并在随后指定轮数内循环执行子节点</summary>
    public const string UseBurstIfReadyThenDoActionsByCount = "use_burst_if_ready_then_do_actions_by_count";

    // ── 经典复合（4）────────────────────────────────────────────────

    /// <summary>序列：顺序执行，全部成功才成功</summary>
    public const string Sequence = "sequence";

    /// <summary>选择：顺序尝试，第一个成功即成功</summary>
    public const string Selector = "selector";

    /// <summary>并行：同时执行，全部成功才成功</summary>
    public const string ParallelAll = "parallel_all";

    /// <summary>并行：同时执行，任意一个成功即成功</summary>
    public const string ParallelOne = "parallel_one";

    private static readonly string[] leafTypes =
    [
        UseSkill, UseSkillIfReady, UseBurst, IsSkillReady, IsBurstReady, UseBurstIfReady,
        Attack, Charge, Walk, Dash, Jump,
    ];

    private static readonly string[] compositeTypes =
    [
        UseSkillIfReadyThenDoActionsByDuration, UseSkillIfReadyThenDoActionsByCount,
        UseBurstIfReadyThenDoActionsByDuration, UseBurstIfReadyThenDoActionsByCount,
        Sequence, Selector, ParallelAll, ParallelOne,
    ];

    /// <summary>全部叶子节点 type</summary>
    public static IReadOnlyList<string> Leaves { get; } = Array.AsReadOnly(leafTypes);

    /// <summary>全部复合节点 type（构建时需要配对 End）</summary>
    public static IReadOnlyList<string> Composites { get; } = Array.AsReadOnly(compositeTypes);

    /// <summary>全部合法 type</summary>
    public static IReadOnlySet<string> All { get; } =
        new HashSet<string>([.. leafTypes, .. compositeTypes], StringComparer.Ordinal);

    /// <summary>
    /// 是否为复合节点：复合节点带 children，回放时先打开作用域、递归子节点、再 End
    /// </summary>
    public static bool IsComposite(string type) => Array.IndexOf(compositeTypes, type) >= 0;

    /// <summary>
    /// 工具名（PascalCase）转 type（snake_case）：<c>UseSkillIfReady</c> → <c>use_skill_if_ready</c>
    /// </summary>
    public static string ToSnakeCase(string toolName)
    {
        if (string.IsNullOrEmpty(toolName))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(toolName.Length + 8);
        for (var i = 0; i < toolName.Length; i++)
        {
            var c = toolName[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// type（snake_case）转工具名（PascalCase）：<c>use_skill_if_ready</c> → <c>UseSkillIfReady</c>
    /// </summary>
    public static string ToPascalCase(string type)
    {
        if (string.IsNullOrEmpty(type))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(type.Length);
        var upperNext = true;
        foreach (var c in type)
        {
            if (c == '_')
            {
                upperNext = true;
                continue;
            }

            sb.Append(upperNext ? char.ToUpperInvariant(c) : c);
            upperNext = false;
        }

        return sb.ToString();
    }
}
