using BetterGenshinImpact.GameTask.AutoFight.Strategy;

namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>四类战斗任务的战斗设置能力声明，由对应任务类引用。</summary>
public static class CombatCapabilities
{
    /// <summary>自动秘境：支持全部策略类型，盾奶位不生效。</summary>
    public static CombatSetupCapability Domain { get; } = new()
    {
        TaskName = "自动秘境", StrategyKinds = CombatStrategyKind.All, SupportsGuardian = false
    };

    /// <summary>自动首领讨伐：不支持自动连招，盾奶位生效。</summary>
    public static CombatSetupCapability Boss { get; } = new()
    {
        TaskName = "自动首领讨伐", StrategyKinds = CombatStrategyKind.WithoutCombo, SupportsGuardian = true
    };

    /// <summary>自动幽境危战：不支持自动连招，盾奶位不生效。</summary>
    public static CombatSetupCapability StygianOnslaught { get; } = new()
    {
        TaskName = "自动幽境危战", StrategyKinds = CombatStrategyKind.WithoutCombo, SupportsGuardian = false
    };

    /// <summary>自动地脉花：不支持自动连招，盾奶位生效。</summary>
    public static CombatSetupCapability LeyLineOutcrop { get; } = new()
    {
        TaskName = "自动地脉花", StrategyKinds = CombatStrategyKind.WithoutCombo, SupportsGuardian = true
    };
}
