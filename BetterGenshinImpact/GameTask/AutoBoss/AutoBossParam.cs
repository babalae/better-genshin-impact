using System.Text.Json.Serialization;
using System.Diagnostics.CodeAnalysis;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using System;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.GameTask.AutoBoss;

/// <summary>
/// 自动首领讨伐任务参数，供独立任务、一条龙和 JS 调用统一传递配置。
/// </summary>
public class AutoBossParam : BaseTaskParam
{
    /// <summary>参数独立持有的树脂设置，默认值来自任务能力。</summary>
    private ResinUsage _resinUsage = ResinCapabilities.Boss.Defaults;

    /// <summary>统一树脂设置；JSON null 回退为任务默认值，整体替换会清除待归一化的旧字段。</summary>
    [AllowNull]
    public ResinUsage ResinUsage
    {
        get => _resinUsage;
        set
        {
            _resinUsage = value ?? ResinCapabilities.Boss.Defaults;
        }
    }


    /// <summary>
    /// 配置根。参数类由脚本和界面直接 new，没有创建方可以传入配置，暂时读配置根（见 task-context-removal.md 第 5 节）
    /// </summary>
    private static AllConfig Config => ConfigService.Config!;

    /// <summary>战斗设置的存储字段。</summary>
    private CombatSetup _combat = new();

    /// <summary>JS 通过旧的策略名称和策略路径属性写入的值，决定两者谁优先。</summary>
    private readonly LegacyCombatStrategy _legacyStrategy = new();

    /// <summary>本次使用的队伍、战斗策略和打法；JSON null 回退为当前队伍加自动选择策略，整体替换会清除旧属性的记录。</summary>
    [AllowNull]
    public CombatSetup Combat
    {
        get => _combat;
        set
        {
            _combat = value ?? new CombatSetup();
            _legacyStrategy.Reset();
        }
    }

    /// <summary>
    /// 需要讨伐的 Boss 名称。
    /// </summary>
    public string BossName { get; set; } = string.Empty;

    /// <summary>
    /// UI 中选择的战斗策略名称；当没有自定义策略路径时会同步更新 <see cref="CombatStrategyPath"/>。
    /// </summary>
    /// <summary>JS 兼容属性，读写战斗设置中的策略，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string StrategyName
    {
        get => _legacyStrategy.GetName(Combat.Strategy);
        set => _combat = Combat with { Strategy = _legacyStrategy.SetName(value) };
    }

    /// <summary>
    /// 实际用于解析自动战斗脚本的路径。JS 可直接设置该路径来覆盖 UI 选择。
    /// </summary>
    /// <summary>JS 兼容属性，读写战斗设置中的策略，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string CombatStrategyPath
    {
        get => _legacyStrategy.GetPath(Combat.Strategy);
        set => _combat = Combat with { Strategy = _legacyStrategy.SetPath(value, Combat.Strategy) };
    }

    /// <summary>
    /// 讨伐前需要切换到的队伍名称；为空时保持当前队伍。
    /// </summary>
    /// <summary>JS 兼容属性，读写战斗设置中的队伍名，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string TeamName
    {
        get => Combat.PartyName;
        set => _combat = Combat with { PartyName = value };
    }

    /// <summary>
    /// 是否启用“指定讨伐次数”模式；关闭时刷取至原粹树脂耗尽。
    /// </summary>
    /// <summary>JS 兼容属性，直接读写统一树脂设置，不参与参数 JSON。</summary>
    [JsonIgnore]
    public bool SpecifyRunCount
    {
        get => ResinUsageLegacyMapper.ToBossSpecifyRunCount(ResinUsage);
        set => ResinUsage.Mode = value ? ResinUsageMode.RunCount : ResinUsageMode.Exhaust;
    }

    /// <summary>
    /// 指定模式下成功领取奖励的目标次数。
    /// </summary>
    /// <summary>JS 兼容属性，直接读写统一树脂设置，不参与参数 JSON。</summary>
    [JsonIgnore]
    public int RunCount
    {
        get => ResinUsage.RunCount;
        set => ResinUsage.RunCount = value;
    }

    /// <summary>
    /// 指定讨伐次数模式下，原粹树脂不足时是否允许使用须臾树脂补充。
    /// </summary>
    /// <summary>JS 兼容属性，直接读写统一树脂设置，不参与参数 JSON。</summary>
    [JsonIgnore]
    public bool UseTransientResin
    {
        get => ResinUsage.Allowed.Transient;
        set => ResinUsage.Allowed.Transient = value;
    }

    /// <summary>
    /// 指定讨伐次数模式下，原粹树脂不足时是否允许使用脆弱树脂补充。
    /// </summary>
    /// <summary>JS 兼容属性，直接读写统一树脂设置，不参与参数 JSON。</summary>
    [JsonIgnore]
    public bool UseFragileResin
    {
        get => ResinUsage.Allowed.Fragile;
        set => ResinUsage.Allowed.Fragile = value;
    }

    /// <summary>
    /// 检测到角色死亡后，回神像恢复并重试当前首领讨伐的最大次数。
    /// </summary>
    public int ReviveRetryCount { get; set; } = 3;

    /// <summary>
    /// 每轮领奖后是否先返回七天神像，再重新前往 Boss。
    /// </summary>
    public bool ReturnToStatueAfterEachRound { get; set; }

    /// <summary>
    /// 是否启用奖励名称识别。默认关闭。
    /// </summary>
    public bool RewardRecognitionEnabled { get; set; }
    
    /// <summary>
    /// 战斗超时
    /// </summary>
    public int Timeout { get; set; } = 240;

    /// <summary>
    /// JS 兼容属性：本次运行使用的自动战斗配置，不参与参数 JSON。默认为 null，使用全局 <see cref="AllConfig.AutoFightConfig"/>；
    /// 赋值后打法和结束检测等都以它为准，队伍和策略仍由各自的属性决定。
    /// </summary>
    [JsonIgnore]
    public AutoFightConfig? FightConfig { get; set; }

    /// <summary>
    /// 材料目标列表：按物品名与数量提前停止。
    /// </summary>
    public List<TargetItem> TargetItems { get; set; } = [];

    /// <summary>
    /// 每次成功领取奖励后的回调，仅供一条龙持久化累计成功次数。
    /// </summary>
    internal Action? RewardClaimedCallback { get; set; }

    /// <summary>
    /// 使用当前全局 AutoBoss 配置创建参数，主要用于 JS 无参构造和一条龙默认启动。
    /// </summary>
    public AutoBossParam() : this(true)
    {
    }

    /// <summary>
    /// 使用当前全局 AutoBoss 配置创建参数，并用传入路径覆盖实际战斗策略路径。
    /// </summary>
    /// <param name="combatStrategyPath">自动战斗策略文件或策略目录路径。</param>
    public AutoBossParam(string combatStrategyPath) : this(true)
    {
        CombatStrategyPath = combatStrategyPath;
    }

    private AutoBossParam(bool loadDefaultConfig) : base(null)
    {
        if (loadDefaultConfig)
        {
            SetDefault();
        }
    }

    /// <summary>
    /// 创建不读取全局 AutoBoss 配置的参数；打法与队伍绑定而不属于 AutoBoss 配置，仍取全局自动战斗配置。
    /// </summary>
    /// <param name="combatStrategyPath">自动战斗策略名称、文件或目录路径。</param>
    /// <param name="autoFight">提供打法的自动战斗配置；省略时使用全局配置。</param>
    /// <returns>只带战斗设置的参数。</returns>
    internal static AutoBossParam CreateWithoutDefaultConfig(string combatStrategyPath, AutoFightConfig? autoFight = null)
    {
        return new AutoBossParam(false)
        {
            Combat = CombatSetup.FromAutoFightConfig(null, combatStrategyPath, autoFight ?? Config.AutoFightConfig)
        };
    }

    /// <summary>
    /// 本次运行实际生效的战斗设置：JS 给出 <see cref="FightConfig"/> 时打法取自它，否则就是 <see cref="Combat"/>。
    /// </summary>
    /// <returns>战斗设置。</returns>
    internal CombatSetup ResolveCombat() => FightConfig is null
        ? Combat
        : CombatSetup.FromAutoFightConfig(Combat.PartyName, Combat.Strategy, FightConfig);

    /// <summary>
    /// 从当前全局 AutoBoss 配置填充默认参数。
    /// </summary>
    public void SetDefault()
    {
        SetAutoBossConfig(Config.AutoBossConfig);
    }

    /// <summary>
    /// 从指定 AutoBoss 配置复制可配置项，不覆盖已经通过构造参数或属性设置的自定义战斗策略路径。
    /// </summary>
    /// <param name="config">自动首领讨伐配置。</param>
    public void SetAutoBossConfig(AutoBossConfig config) => SetAutoBossConfig(config, Config.AutoFightConfig);

    /// <summary>从首领配置复制业务设置；首领配置没有的打法以及为空时的策略取自自动战斗配置。</summary>
    /// <param name="config">自动首领讨伐配置。</param>
    /// <param name="autoFight">自动战斗配置。</param>
    internal void SetAutoBossConfig(AutoBossConfig config, AutoFightConfig autoFight)
    {
        BossName = config.BossName;
        // 已显式设置的策略路径继续优先
        _combat = CombatSetup.FromAutoFightConfig(config.TeamName, _legacyStrategy.SetName(config.StrategyName), autoFight);
        ResinUsage = config.EnsureResinUsage().Clone();
        ReviveRetryCount = config.ReviveRetryCount;
        ReturnToStatueAfterEachRound = config.ReturnToStatueAfterEachRound;
        RewardRecognitionEnabled = config.RewardRecognitionEnabled;
        Timeout = config.Timeout;
        TargetItems = TargetItem.CloneAll(config.TargetItems);
    }

    /// <summary>
    /// 根据战斗策略名称重新计算实际策略路径，并清除“自定义路径”标记。
    /// </summary>
    /// <param name="strategyName">战斗策略名称；为空时使用当前全局 AutoBoss 配置的策略名称。</param>
    public void SetCombatStrategyPath(string? strategyName = null)
    {
        if (string.IsNullOrWhiteSpace(strategyName))
        {
            strategyName = Config.AutoBossConfig.StrategyName;
        }

        // 先清除显式设置过的路径，名称才能生效
        _legacyStrategy.Reset();
        StrategyName = strategyName;
    }
}
