using System.Diagnostics.CodeAnalysis;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;

namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>
/// 一次挑战使用的队伍、战斗策略和打法，由任务入参携带。
/// 这里只有具体的值；对“战斗队伍”的引用由 Pulonia 在运行准备时展开，任务不认识它。
/// </summary>
public sealed record CombatSetup
{
    /// <summary>游戏内队伍名称的存储字段。</summary>
    private readonly string _partyName = string.Empty;

    /// <summary>战斗策略的存储字段。</summary>
    private readonly string _strategy = CombatStrategyResolver.AutoSelectName;

    /// <summary>按 CD 跳过出招设置的存储字段。</summary>
    private readonly string _actionSchedulerByCd = string.Empty;

    /// <summary>盾奶位编号的存储字段。</summary>
    private readonly string _guardianAvatar = string.Empty;

    /// <summary>游戏内队伍名称；为空时不切换队伍。</summary>
    [AllowNull]
    public string PartyName
    {
        get => _partyName;
        init => _partyName = value ?? string.Empty;
    }

    /// <summary>战斗策略名称或路径，取值规则见 <see cref="CombatStrategyResolver"/>；空值表示根据队伍自动选择。</summary>
    [AllowNull]
    public string Strategy
    {
        get => _strategy;
        init => _strategy = string.IsNullOrWhiteSpace(value) ? CombatStrategyResolver.AutoSelectName : value;
    }

    /// <summary>按 CD 跳过出招的角色与秒数，格式与自动战斗配置相同。</summary>
    [AllowNull]
    public string ActionSchedulerByCd
    {
        get => _actionSchedulerByCd;
        init => _actionSchedulerByCd = value ?? string.Empty;
    }

    /// <summary>盾奶位编号 1–4，战斗中优先释放该角色的技能；为空时不使用。</summary>
    [AllowNull]
    public string GuardianAvatar
    {
        get => _guardianAvatar;
        init => _guardianAvatar = value ?? string.Empty;
    }

    /// <summary>盾奶位的元素战技是否长按。</summary>
    public bool GuardianAvatarHold { get; init; }

    /// <summary>盾奶位自动释放元素战技，不再执行该角色的策略。</summary>
    public bool GuardianCombatSkip { get; init; }

    /// <summary>盾奶位自动释放元素爆发，不再执行该角色的策略。</summary>
    public bool GuardianBurstEnabled { get; init; }

    /// <summary>用自动战斗配置中的打法建立战斗设置，供没有战斗队伍的入口（独立任务页、旧一条龙、JS）使用。</summary>
    /// <param name="partyName">游戏内队伍名称。</param>
    /// <param name="strategy">战斗策略；为空时使用配置中的策略。</param>
    /// <param name="config">提供打法的自动战斗配置。</param>
    /// <returns>独立的战斗设置。</returns>
    public static CombatSetup FromAutoFightConfig(string? partyName, string? strategy, AutoFightConfig config) => new()
    {
        PartyName = partyName,
        Strategy = string.IsNullOrWhiteSpace(strategy) ? config.StrategyName : strategy,
        ActionSchedulerByCd = config.ActionSchedulerByCd,
        GuardianAvatar = config.GuardianAvatar,
        GuardianAvatarHold = config.GuardianAvatarHold,
        GuardianCombatSkip = config.GuardianCombatSkip,
        GuardianBurstEnabled = config.BurstEnabled
    };

    /// <summary>按任务能力校验；策略文件是否存在由任务入口另行检查，因为两者的失败原因不同。</summary>
    /// <param name="capability">任务支持的战斗设置范围。</param>
    /// <returns>无效原因；有效时为 null。</returns>
    public string? Validate(CombatSetupCapability capability)
    {
        var kind = CombatStrategyResolver.Parse(Strategy).Kind;
        if (kind != CombatStrategyKind.None && !capability.StrategyKinds.HasFlag(kind))
            return capability.UnsupportedStrategyMessage(kind);
        return IsValidGuardianAvatar(GuardianAvatar) ? null : "盾奶位只能为空或 1—4。";
    }

    /// <summary>盾奶位编号是否有效：空值表示不使用，其余只能是 1—4。</summary>
    /// <param name="value">盾奶位编号。</param>
    /// <returns>有效时返回 true。</returns>
    public static bool IsValidGuardianAvatar(string? value)
        => string.IsNullOrWhiteSpace(value) || value is "1" or "2" or "3" or "4";
}
