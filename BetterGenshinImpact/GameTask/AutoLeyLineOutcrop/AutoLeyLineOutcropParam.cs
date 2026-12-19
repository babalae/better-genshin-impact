using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Diagnostics.CodeAnalysis;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;

public class AutoLeyLineOutcropParam:BaseTaskParam
{
    /// <summary>参数独立持有的树脂设置，默认值来自任务能力。</summary>
    private ResinUsage _resinUsage = ResinCapabilities.LeyLineOutcrop.Defaults;

    /// <summary>JS 已赋值的耗尽开关；null 表示尚未赋值或已归一化。</summary>
    private bool? _legacyExhaustion;

    /// <summary>JS 已赋值的取小值开关；null 表示尚未赋值或已归一化。</summary>
    private bool? _legacyMin;

    /// <summary>JS 已赋值的领奖次数；null 表示尚未赋值或已归一化。</summary>
    private int? _legacyCount;

    /// <summary>JS 已赋值的须臾开关；null 表示尚未赋值或已归一化。</summary>
    private bool? _legacyTransient;

    /// <summary>JS 已赋值的脆弱开关；null 表示尚未赋值或已归一化。</summary>
    private bool? _legacyFragile;

    /// <summary>统一树脂设置；JSON null 回退为任务默认值，整体替换会清除待归一化的旧字段。</summary>
    [AllowNull]
    public ResinUsage ResinUsage
    {
        get => _resinUsage;
        set
        {
            _resinUsage = value ?? ResinCapabilities.LeyLineOutcrop.Defaults;
            _legacyExhaustion = null;
            _legacyMin = null;
            _legacyCount = null;
            _legacyTransient = null;
            _legacyFragile = null;
        }
    }


    /// <summary>
    /// 配置根。参数类由脚本和界面直接 new，没有创建方可以传入配置，暂时读配置根（见 task-context-removal.md 第 5 节）
    /// </summary>
    private static AllConfig Config => ConfigService.Config!;

    // 刷取次数
    /// <summary>JS 兼容属性，已赋值时读取暂存值，否则投影统一设置，调用 ResolveResinUsage 后归一化。</summary>
    [JsonIgnore]
    public int Count
    {
        get => _legacyCount ?? (ResinUsage.Mode == ResinUsageMode.PerType ? ResinKinds.InOrder.Sum(kind => ResinUsage.Counts[kind]) : ResinUsage.RunCount);
        set => _legacyCount = value;
    }
    // 地区
    public string Country { get; set; }
    //地脉花类型
    public string LeyLineOutcropType { get; set; }
    // 开启取小值模式
    /// <summary>JS 兼容属性，已赋值时读取暂存值，否则投影统一设置，调用 ResolveResinUsage 后归一化。</summary>
    [JsonIgnore]
    public bool OpenModeCountMin
    {
        get => _legacyMin ?? (ResinUsageLegacyMapper.ToLeyLineOpenModeCountMin(ResinUsage));
        set => _legacyMin = value;
    }
    // 是否开启树脂耗尽模式
    /// <summary>JS 兼容属性，已赋值时读取暂存值，否则投影统一设置，调用 ResolveResinUsage 后归一化。</summary>
    [JsonIgnore]
    public bool IsResinExhaustionMode
    {
        get => _legacyExhaustion ?? (ResinUsageLegacyMapper.ToLeyLineIsResinExhaustionMode(ResinUsage));
        set => _legacyExhaustion = value;
    }
    //好感队名称
    public string FriendshipTeam { get; set; }
    /// <summary>战斗设置的存储字段。</summary>
    private CombatSetup _combat = new();

    /// <summary>本次使用的队伍、战斗策略和打法；JSON null 回退为当前队伍加自动选择策略，整体替换会丢弃 JS 的战斗配置。</summary>
    [AllowNull]
    public CombatSetup Combat
    {
        get => _combat;
        set
        {
            _combat = value ?? new CombatSetup();
            _legacyFightConfig = null;
        }
    }

    //战斗的队伍名称
    /// <summary>JS 兼容属性，读写战斗设置中的队伍名，不参与参数 JSON。</summary>
    [JsonIgnore]
    public string Team
    {
        get => Combat.PartyName;
        set => _combat = Combat with { PartyName = value };
    }

    /// <summary>战斗超时的存储字段。</summary>
    private int _timeout;

    //战斗超时时间
    /// <summary>战斗超时，单位秒；JS 已经建立战斗配置时同步写入，避免归一化时被旧值覆盖。</summary>
    public int Timeout
    {
        get => _timeout;
        set
        {
            _timeout = value;
            if (_legacyFightConfig is not null) _legacyFightConfig.Timeout = value;
        }
    }

    /// <summary>战斗中没有锁定敌人时，是否由地脉花任务转动视角寻敌；键鼠录制策略不寻敌。</summary>
    public bool SeekEnemyEnabled { get; set; }

    /// <summary>两次寻敌之间的间隔，单位秒，有效范围 1—60。</summary>
    public int SeekEnemyIntervalSeconds { get; set; } = 3;

    /// <summary>寻敌时转动视角的速度，有效范围 1—13，越大越快。</summary>
    public int SeekEnemyRotaryFactor { get; set; } = 6;

    /// <summary>战斗结束后，队伍中有枫原万叶或琴时是否用其元素战技聚集掉落物。</summary>
    public bool KazuhaPickupEnabled { get; set; } = true;

    /// <summary>用琴聚集掉落物时是否执行两次。</summary>
    public bool QinDoublePickUp { get; set; }

    /// <summary>JS 通过旧属性读取或写入过的战斗配置；null 表示没有使用过。</summary>
    private AutoLeyLineOutcropFightConfig? _legacyFightConfig;

    //地脉花独立战斗配置
    /// <summary>
    /// JS 兼容属性，不参与参数 JSON。第一次读取时按当前设置建立独立副本，不与全局配置共享；
    /// 使用过后以它为准，由 <see cref="ResolveFightConfig"/> 合并回 <see cref="Combat"/> 和各寻敌、拾取设置。
    /// </summary>
    [JsonIgnore]
    public AutoLeyLineOutcropFightConfig FightConfig
    {
        get => _legacyFightConfig ??= new AutoLeyLineOutcropFightConfig
        {
            StrategyName = Combat.Strategy,
            ActionSchedulerByCd = Combat.ActionSchedulerByCd,
            GuardianAvatar = Combat.GuardianAvatar,
            GuardianAvatarHold = Combat.GuardianAvatarHold,
            GuardianCombatSkip = Combat.GuardianCombatSkip,
            BurstEnabled = Combat.GuardianBurstEnabled,
            Timeout = Timeout,
            SeekEnemyEnabled = SeekEnemyEnabled,
            SeekEnemyIntervalSeconds = SeekEnemyIntervalSeconds,
            SeekEnemyRotaryFactor = SeekEnemyRotaryFactor,
            KazuhaPickupEnabled = KazuhaPickupEnabled,
            QinDoublePickUp = QinDoublePickUp
        };
        set => _legacyFightConfig = value;
    }
    //是否前往合成台合成浓缩树脂
    /// <summary>JS 兼容的无效属性，保留读写但不影响执行。</summary>
    [JsonIgnore]
    public bool IsGoToSynthesizer { get; set; }
    //是否使用脆弱树脂
    /// <summary>JS 兼容属性，已赋值时读取暂存值，否则投影统一设置，调用 ResolveResinUsage 后归一化。</summary>
    [JsonIgnore]
    public bool UseFragileResin
    {
        get => _legacyFragile ?? (ResinUsage.Allowed.Fragile);
        set => _legacyFragile = value;
    }
    //是否使用须臾树脂
    /// <summary>JS 兼容属性，已赋值时读取暂存值，否则投影统一设置，调用 ResolveResinUsage 后归一化。</summary>
    [JsonIgnore]
    public bool UseTransientResin
    {
        get => _legacyTransient ?? (ResinUsage.Allowed.Transient);
        set => _legacyTransient = value;
    }
    /// <summary>
    /// 是否在领取奖励后扫描掉落物光柱。
    /// </summary>
    public bool ScanDropsAfterRewardEnabled { get; set; }

    /// <summary>
    /// 领取奖励后扫描掉落物光柱的最长时长，单位为秒。
    /// </summary>
    public int ScanDropsAfterRewardSeconds { get; set; }

    /// <summary>
    /// 是否为一条龙模式：为 true 时开始前不先传送到七天神像。默认 false（原任务构造参数 oneDragonMode）。
    /// </summary>
    public bool OneDragonMode { get; set; }

    /// <summary>
    /// 材料目标列表：按物品名与数量提前停止。
    /// </summary>
    public List<TargetItem> TargetItems { get; set; } = [];
    
    /// <summary>归一化 JS 已赋值的组合字段；未赋值的模式、补充开关及新模型专属字段保持原值。</summary>
    public void ResolveResinUsage()
    {
        if (_legacyExhaustion is null && _legacyMin is null && _legacyCount is null
            && _legacyTransient is null && _legacyFragile is null) return;
        var mapped = ResinUsageLegacyMapper.FromLeyLine(IsResinExhaustionMode, OpenModeCountMin, Count,
            UseTransientResin, UseFragileResin);
        var next = ResinUsage.Clone();
        // 仅旧模式开关参与方式换算；单独设置补充开关不会抹掉新模型的 PerType 方式。
        if (_legacyExhaustion is not null || _legacyMin is not null)
        {
            // 旧一条龙总会写两个 false；未显式指定 Count 时不能覆盖新界面的分别指定目标。
            if (!(mapped.Mode == ResinUsageMode.RunCount && _legacyCount is null
                && ResinUsage.Mode == ResinUsageMode.PerType)) next.Mode = mapped.Mode;
        }
        if (_legacyCount is not null) next.RunCount = mapped.RunCount;
        if (_legacyTransient is not null) next.Allowed.Transient = mapped.Allowed.Transient;
        if (_legacyFragile is not null) next.Allowed.Fragile = mapped.Allowed.Fragile;
        ResinUsage = next;
    }

    /// <summary>把 JS 使用过的旧战斗配置合并到当前参数；没有使用过时不做任何事，可以重复调用。</summary>
    public void ResolveFightConfig()
    {
        if (_legacyFightConfig is { } fight) ApplyFightConfig(Team, fight, Config.AutoFightConfig);
    }

    /// <summary>
    /// 从地脉花战斗配置取得策略、打法、超时以及寻敌与拾取设置。
    /// 配置没有选择策略时表示沿用自动战斗：策略、打法和拾取都取自动战斗配置，超时保留任务自己的值。
    /// </summary>
    /// <param name="partyName">游戏内队伍名称。</param>
    /// <param name="fight">地脉花战斗配置。</param>
    /// <param name="autoFight">自动战斗配置。</param>
    private void ApplyFightConfig(string? partyName, AutoLeyLineOutcropFightConfig fight, AutoFightConfig autoFight)
    {
        var followsAutoFight = string.IsNullOrWhiteSpace(fight.StrategyName);
        _combat = CombatSetup.FromAutoFightConfig(partyName, null, followsAutoFight ? autoFight : fight.ToAutoFightConfig());
        KazuhaPickupEnabled = followsAutoFight ? autoFight.KazuhaPickupEnabled : fight.KazuhaPickupEnabled;
        QinDoublePickUp = followsAutoFight ? autoFight.QinDoublePickUp : fight.QinDoublePickUp;
        if (!followsAutoFight && fight.Timeout > 0) _timeout = fight.Timeout;
        SeekEnemyEnabled = fight.SeekEnemyEnabled;
        SeekEnemyIntervalSeconds = fight.SeekEnemyIntervalSeconds;
        SeekEnemyRotaryFactor = fight.SeekEnemyRotaryFactor;
    }

    public void SetDefault()
    {
        var config = Config.AutoLeyLineOutcropConfig;
        SetAutoLeyLineOutcropConfig(config);
    }

    public void SetAutoLeyLineOutcropConfig(AutoLeyLineOutcropConfig config)
        => SetAutoLeyLineOutcropConfig(config, Config.AutoFightConfig);

    /// <summary>从地脉花配置复制业务设置；没有选择地脉花策略时打法取自自动战斗配置。</summary>
    /// <param name="config">地脉花业务配置。</param>
    /// <param name="autoFight">自动战斗配置。</param>
    internal void SetAutoLeyLineOutcropConfig(AutoLeyLineOutcropConfig config, AutoFightConfig autoFight)
    {
        ResinUsage = config.EnsureResinUsage().Clone();
        FriendshipTeam= config.FriendshipTeam;
        _legacyFightConfig = null;
        Timeout= config.Timeout;
        ApplyFightConfig(config.Team, config.FightConfig ?? new AutoLeyLineOutcropFightConfig(), autoFight);
        ScanDropsAfterRewardEnabled = config.ScanDropsAfterRewardEnabled;
        ScanDropsAfterRewardSeconds = config.ScanDropsAfterRewardSeconds;
        Country = config.Country;
        LeyLineOutcropType = config.LeyLineOutcropType;
        TargetItems = TargetItem.CloneAll(config.TargetItems);
    }

    public AutoLeyLineOutcropParam() : base(null)
    {
        SetDefault();
    }

    /// <summary>使用快照配置创建参数，避免构造期间读取独立任务页面的业务配置。</summary>
    internal AutoLeyLineOutcropParam(AutoLeyLineOutcropConfig config, AutoFightConfig autoFight) : base(null)
    {
        SetAutoLeyLineOutcropConfig(config, autoFight);
    }
    
    public AutoLeyLineOutcropParam(int count, string country, string leyLineOutcropType) : base(null)
    {
        SetDefault();
        this.Count = count;
        this.Country = country;
        this.LeyLineOutcropType = leyLineOutcropType;
    }
}
