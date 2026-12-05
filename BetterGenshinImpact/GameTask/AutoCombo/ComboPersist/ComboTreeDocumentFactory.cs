using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 从建树脚本的提取结果组装可落盘的 <see cref="ComboTreeDocument"/>
/// <para>
/// 只做「校验 + 组装」，不碰磁盘、不碰游戏：调用方负责保存与选中。
/// 校验不通过时返回 <c>null</c> 并记录原因，此时建树会话仍在内存中可用 ——
/// 落盘是增强，不该因为一次提取瑕疵让整次建树失败。
/// </para>
/// </summary>
public static class ComboTreeDocumentFactory
{
    /// <summary>兜底树根节点名，与 <c>BuildFallbackTreeAsync</c> 预建的 Sequence 保持一致</summary>
    public const string FallbackRootName = "兜底攻击序列";

    /// <summary>兜底建树失败时的降级节点名，与 <c>BuildComboTreeAsync</c> 的降级构建保持一致</summary>
    public const string DegradedAttackName = "降级普攻";

    /// <summary>
    /// 组装一份连招树文档
    /// </summary>
    /// <param name="avatarNames">建树时的队伍成员名，顺序即队伍顺序</param>
    /// <param name="main">主建树响应中提取出的脚本</param>
    /// <param name="fallback">兜底建树响应中提取出的脚本；兜底未建树时为 null</param>
    /// <param name="fallbackDegraded">兜底建树是否因异常降级为「单个普攻」</param>
    /// <param name="model">建树使用的模型名，仅作记录</param>
    /// <param name="logger">日志</param>
    /// <returns>可保存的文档；脚本不可靠（含未知工具、无根节点）时返回 null</returns>
    public static ComboTreeDocument? TryCreate(
        IReadOnlyList<string> avatarNames,
        ComboTreeExtractionResult main,
        ComboTreeExtractionResult? fallback,
        bool fallbackDegraded,
        string? model,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(avatarNames);
        ArgumentNullException.ThrowIfNull(main);

        if (avatarNames.Count == 0)
        {
            logger?.LogWarning("队伍为空，无法生成连招树文档");
            return null;
        }

        // 未知工具意味着有节点没被提取到：存下来的树会与运行时不一致，宁可本次不落盘
        if (main.UnknownTools.Count > 0)
        {
            logger?.LogWarning(
                "主建树脚本含 {Count} 个无法识别的工具调用（{Tools}），保存的树会与运行时不一致，本次不落盘",
                main.UnknownTools.Count,
                string.Join("、", main.UnknownTools.Distinct(StringComparer.Ordinal)));
            return null;
        }

        if (main.EffectiveRoot is not { } root)
        {
            logger?.LogWarning("主建树脚本中没有可用的根节点，本次不落盘");
            return null;
        }

        if (main.Roots.Count > 1)
        {
            // CsTrees 只保留最后一个闭合的复合节点作为根，前面那些不会被 Build 返回，也不参与运行
            logger?.LogWarning(
                "主建树脚本包含 {Count} 个平级根节点，CsTrees 只会执行最后一个闭合的复合根节点，按实际生效的根保存",
                main.Roots.Count);
        }

        var manualSkillCds = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (avatar, seconds) in main.ManualSkillCds)
        {
            manualSkillCds[avatar] = seconds;
        }

        if (fallback is not null)
        {
            // 兜底建树是第二次独立调用，手动CD以它为准（后设置覆盖先设置）
            foreach (var (avatar, seconds) in fallback.ManualSkillCds)
            {
                manualSkillCds[avatar] = seconds;
            }
        }

        return new ComboTreeDocument
        {
            AvatarNames = [.. avatarNames],
            Main = root,
            Fallback = fallbackDegraded
                ? CreateDegradedFallback(avatarNames)
                : FoldFallbackRoots(fallback, logger),
            ManualSkillCds = manualSkillCds.Count == 0 ? null : manualSkillCds,
            Model = string.IsNullOrWhiteSpace(model) ? null : model,
        };
    }

    /// <summary>
    /// 兜底树的根 Sequence 由程序预建，LLM 的工具调用只会往里加叶子。
    /// 因此提取结果可能是「没有根，只有若干平级叶子」——按预建根包回一个 Sequence 即可还原。
    /// <para>
    /// 只有已经是 Sequence 的根才原样保留：文档里的兜底根必须与运行期形状一致，
    /// 否则编辑器看到的是一串平级节点，跑起来却多了一层序列。
    /// </para>
    /// </summary>
    private static ComboTreeNodeDto? FoldFallbackRoots(ComboTreeExtractionResult? fallback, ILogger? logger)
    {
        if (fallback is null || fallback.Roots.Count == 0)
        {
            // 兜底建树没有产生任何节点：回放时按「单普攻」降级，与运行期一致
            logger?.LogWarning("兜底建树脚本为空，回放时降级为单个普攻叶子");
            return null;
        }

        if (fallback.Roots.Count == 1 && fallback.Roots[0].Type == ComboTreeNodeTypes.Sequence)
        {
            return fallback.Roots[0];
        }

        logger?.LogInformation(
            "兜底建树脚本含 {Count} 个平级节点（首个为 {First}），按预建的根 Sequence 包回一层",
            fallback.Roots.Count,
            fallback.Roots[0].Type);

        return new ComboTreeNodeDto
        {
            Type = ComboTreeNodeTypes.Sequence,
            Name = FallbackRootName,
            Children = [.. fallback.Roots],
        };
    }

    /// <summary>
    /// 兜底建树失败时的降级树：队伍第一个角色普攻一次（与运行期降级构建等价）
    /// </summary>
    private static ComboTreeNodeDto CreateDegradedFallback(IReadOnlyList<string> avatarNames) => new()
    {
        Type = ComboTreeNodeTypes.Sequence,
        Name = FallbackRootName,
        Children =
        [
            new ComboTreeNodeDto
            {
                Type = ComboTreeNodeTypes.Attack,
                Name = DegradedAttackName,
                Avatar = avatarNames[0],
            },
        ],
    };
}
