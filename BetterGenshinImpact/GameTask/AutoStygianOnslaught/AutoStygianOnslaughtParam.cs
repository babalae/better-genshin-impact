using System;
using System.Text.Json.Serialization;
using System.Diagnostics.CodeAnalysis;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using System.Collections.Generic;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.GameTask.AutoStygianOnslaught;

public class AutoStygianOnslaughtParam:BaseTaskParam
{
    /// <summary>参数独立持有的树脂设置，默认值来自任务能力。</summary>
    private ResinUsage _resinUsage = ResinCapabilities.StygianOnslaught.Defaults;

    /// <summary>统一树脂设置；JSON null 回退为任务默认值，整体替换会清除待归一化的旧字段。</summary>
    [AllowNull]
    public ResinUsage ResinUsage
    {
        get => _resinUsage;
        set
        {
            _resinUsage = value ?? ResinCapabilities.StygianOnslaught.Defaults;
        }
    }


    /// <summary>
    /// 配置根。参数类由脚本和界面直接 new，没有创建方可以传入配置，暂时读配置根（见 task-context-removal.md 第 5 节）
    /// </summary>
    private static AllConfig Config => ConfigService.Config!;
   
    public int BossNum { get; set; }

    /// <summary>
    /// 危战勋望目标：每次领奖前读到勋望达到该值时停止，结束原因为达到目标；0 表示不限制。
    /// 体力计划在紊乱爆发期优先时传入 <see cref="StygianDirePrestigeReader.CommendationPrestige"/>。
    /// 勋望识别尚未实现（<see cref="StygianDirePrestigeReader.ReadAsync"/> 返回未识别），目前不会因此提前停止。
    /// </summary>
    public int DirePrestigeTarget { get; set; }

    // 结束后是否自动分解圣遗物
    public bool AutoArtifactSalvage { get; set; }

    /// <summary>Pulonia 快照中的分解最大星级；原调用为空时沿用旧全局设置。</summary>
    public string? MaxArtifactStar { get; set; }
    
    // 指定树脂的使用次数
    /// <summary>JS 兼容开关，直接在分别指定和耗尽方式之间切换，不清除隐藏字段。</summary>
    [JsonIgnore]
    public bool SpecifyResinUse
    {
        get => ResinUsageLegacyMapper.ToSpecifyResinUse(ResinUsage);
        set => ResinUsage.Mode = value ? ResinUsageMode.PerType : ResinUsageMode.Exhaust;
    }
    
    // 自定义使用树脂优先级
    /// <summary>JS 兼容列表，保留读写但不影响固定使用顺序，且不与全局配置共享。</summary>
    [JsonIgnore]
    public List<string> ResinPriorityList{ get; set; }=["浓缩树脂","原粹树脂"];
    // 使用原粹树脂刷取副本次数
    /// <summary>JS 兼容的原粹次数，直接读写统一设置中该类的领奖次数。</summary>
    [JsonIgnore]
    public int OriginalResinUseCount
    {
        get => ResinUsage.Counts.Original;
        set => ResinUsage.Counts.Original = value;
    }
    
    //使用浓缩树脂刷取副本次数
    /// <summary>JS 兼容的浓缩次数，直接读写统一设置中该类的领奖次数。</summary>
    [JsonIgnore]
    public int CondensedResinUseCount
    {
        get => ResinUsage.Counts.Condensed;
        set => ResinUsage.Counts.Condensed = value;
    }

    // 使用须臾树脂刷取副本次数
    /// <summary>JS 兼容的须臾次数，直接读写统一设置中该类的领奖次数。</summary>
    [JsonIgnore]
    public int TransientResinUseCount
    {
        get => ResinUsage.Counts.Transient;
        set => ResinUsage.Counts.Transient = value;
    }
    
    // 使用脆弱树脂刷取副本次数
    /// <summary>JS 兼容的脆弱次数，直接读写统一设置中该类的领奖次数。</summary>
    [JsonIgnore]
    public int FragileResinUseCount
    {
        get => ResinUsage.Counts.Fragile;
        set => ResinUsage.Counts.Fragile = value;
    }
    /// <summary>战斗设置的存储字段。</summary>
    private CombatSetup _combat = new();

    /// <summary>JS 通过旧的策略名称和脚本包路径属性写入的值，决定两者谁优先。</summary>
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

    // 指定战斗队伍
    /// <summary>JS 兼容属性，读写战斗设置中的队伍名，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string FightTeamName
    {
        get => Combat.PartyName;
        set => _combat = Combat with { PartyName = value };
    }
    // 战斗脚本包路径
    /// <summary>JS 兼容属性，读写战斗设置中的策略，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string CombatScriptBagPath
    {
        get => _legacyStrategy.GetPath(Combat.Strategy);
        set => _combat = Combat with { Strategy = _legacyStrategy.SetPath(value, Combat.Strategy) };
    }

    /// <summary>
    /// 战斗策略名称（可为策略名、路径或“根据队伍自动选择”）。
    /// 仅当没有显式设置过 <see cref="CombatScriptBagPath"/> 时生效。
    /// </summary>
    /// <summary>JS 兼容属性，读写战斗设置中的策略，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string? StrategyName
    {
        get => _legacyStrategy.GetName(Combat.Strategy);
        set => _combat = Combat with { Strategy = _legacyStrategy.SetName(value) };
    }

    public void SetDefault()
    {
        var config = Config.AutoStygianOnslaughtConfig;
        SetAutoStygianOnslaughtConfig(config);
    }
    public void SetAutoStygianOnslaughtConfig(AutoStygianOnslaughtConfig config)
        => SetAutoStygianOnslaughtConfig(config, Config.AutoFightConfig);

    /// <summary>从危战配置复制业务设置；危战配置没有的打法以及为空时的策略取自自动战斗配置。</summary>
    /// <param name="config">危战业务配置。</param>
    /// <param name="autoFight">自动战斗配置。</param>
    internal void SetAutoStygianOnslaughtConfig(AutoStygianOnslaughtConfig config, AutoFightConfig autoFight)
    {
        BossNum = config.BossNum;
        AutoArtifactSalvage = config.AutoArtifactSalvage;
        ResinUsage = config.EnsureResinUsage().Clone();
        // 危战配置只有队伍和策略，策略为空时取自动战斗策略；打法与队伍绑定，同样取自动战斗配置
        Combat = CombatSetup.FromAutoFightConfig(config.FightTeamName, config.StrategyName, autoFight);
    }
    public AutoStygianOnslaughtParam() : base(null)
    {
        SetDefault();
    }

    /// <summary>使用本次计划的独立配置创建参数，不加载全局业务默认值。</summary>
    internal AutoStygianOnslaughtParam(AutoStygianOnslaughtConfig config, AutoFightConfig autoFight) : base(null)
    {
        SetAutoStygianOnslaughtConfig(config, autoFight);
    }
    public AutoStygianOnslaughtParam(string combatScriptBagPath) : base(null)
    {
        SetDefault();
        CombatScriptBagPath=combatScriptBagPath;
    }
    /// <summary>JS 兼容入口；树脂使用顺序固定，传入的优先级不再生效。</summary>
    /// <param name="priorities">旧脚本传入的优先级。</param>
    [Obsolete("树脂使用顺序固定，此方法不再生效")]
    public void SetResinPriorityList(params string[] priorities)
    {
        // 保留旧方法供社区脚本调用。
    }
    
    
    /// <summary>  
    /// 设置战斗策略路径
    /// </summary>  
    /// <param name="strategyName">策略名称</param>  
    public void SetCombatStrategyPath(string? strategyName = null)
    {
        if (string.IsNullOrEmpty(strategyName))
        {
            strategyName = Config.AutoFightConfig.StrategyName;
        }

        // 先清除显式设置过的路径，名称才能生效
        _legacyStrategy.Reset();
        StrategyName = strategyName;
    }
}
