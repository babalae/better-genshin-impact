using BetterGenshinImpact.GameTask.AutoFight.Strategy;

namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>任务支持的战斗设置范围，供入口校验及界面提示共用。</summary>
public sealed class CombatSetupCapability
{
    /// <summary>任务名称，用于提示文案。</summary>
    public required string TaskName { get; init; }

    /// <summary>允许使用的战斗策略类型。</summary>
    public required CombatStrategyKind StrategyKinds { get; init; }

    /// <summary>
    /// 盾奶位是否可能生效。只有经过自动战斗执行文本策略时才会处理盾奶位，
    /// 秘境和幽境危战的文本策略使用任务自己的出招循环，因此不生效。
    /// </summary>
    public required bool SupportsGuardian { get; init; }

    /// <summary>不支持某种策略类型时的说明。</summary>
    /// <param name="kind">策略类型。</param>
    /// <returns>中文说明。</returns>
    public string UnsupportedStrategyMessage(CombatStrategyKind kind)
        => $"{TaskName}不支持{CombatSetupText.StrategyKindName(kind)}策略。";
}
