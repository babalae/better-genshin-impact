using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Resin;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>自动地脉花任务的专属设置草稿；对应 auto_ley_line_outcrop 的常用参数，沿用旧一条龙卡片布局。</summary>
public partial class AutoLeyLineOutcropSettingsViewModel : SoloTaskSettingsViewModel
{
    /// <inheritdoc />
    /// <remarks>跳过准备流程、战斗超时、寻敌与材料目标平时不需要改，由宿主放在折叠的“更多任务设置”中。</remarks>
    public override string[] EditedParameterNames =>
    [
        "ley_line_outcrop_type", "country", CombatKey, FriendshipTeamKey, "resin_usage",
        "scan_drops_after_reward_enabled", "scan_drops_after_reward_seconds", "kazuha_pickup_enabled", "qin_double_pick_up"
    ];

    /// <summary>参数键：好感队。</summary>
    private const string FriendshipTeamKey = "friendship_team";

    /// <summary>配置好感队但战斗队伍没有队伍名时的提示；领奖后无法切回战斗队伍，任务会拒绝执行。</summary>
    internal const string FriendshipTeamHint = "设置好感队时，战斗队伍需要填写游戏内队伍名。";

    /// <summary>地脉花类型选项。</summary>
    public static IReadOnlyList<string> TypeChoices => TaskSettingsPageViewModel.LeyLineOutcropTypeList;

    /// <summary>国家选项。</summary>
    public static IReadOnlyList<string> CountryChoices => TaskSettingsPageViewModel.LeyLineOutcropCountryList;

    /// <summary>载入时的地脉花类型快照。</summary>
    private readonly string _originalLeyLineType;
    /// <summary>载入时的国家快照。</summary>
    private readonly string _originalCountry;
    /// <summary>载入时的好感队快照。</summary>
    private readonly string _originalFriendshipTeam;
    /// <summary>载入时的领奖后扫描掉落物开关快照。</summary>
    private readonly bool _originalScanDrops;
    /// <summary>载入时的扫描时长快照。</summary>
    private readonly int _originalScanDropsSeconds;
    /// <summary>载入时的聚集掉落物开关快照。</summary>
    private readonly bool _originalKazuhaPickup;
    /// <summary>载入时的琴二次聚集快照。</summary>
    private readonly bool _originalQinDoublePickUp;

    /// <summary>地脉花类型：启示之花或藏金之花。</summary>
    [ObservableProperty] private string _leyLineType;
    /// <summary>地脉花所在国家。</summary>
    [ObservableProperty] private string _country;
    /// <summary>领取奖励前切换的好感队名称；留空不切换。</summary>
    [ObservableProperty] private string _friendshipTeam;
    /// <summary>领取奖励后是否扫描掉落物光柱。</summary>
    [ObservableProperty] private bool _scanDrops;
    /// <summary>扫描掉落物光柱的最长时间，单位秒。</summary>
    [ObservableProperty] private int _scanDropsSeconds;
    /// <summary>战斗结束后是否用枫原万叶或琴聚集掉落物。</summary>
    [ObservableProperty] private bool _kazuhaPickup;
    /// <summary>用琴聚集掉落物时是否执行两次。</summary>
    [ObservableProperty] private bool _qinDoublePickUp;

    /// <summary>从当前有效参数读取地脉花配置。</summary>
    /// <param name="original">当前有效参数快照。</param>
    public AutoLeyLineOutcropSettingsViewModel(JObject original) : this(original, null, null) { }

    /// <summary>初始化后的树脂快照，用于按结构收集变化。</summary>
    private readonly ResinUsage _originalResin;
    /// <summary>树脂使用设置入口。</summary>
    public ResinUsageEntryViewModel Resin { get; }

    /// <summary>注入可选的树脂弹窗与战斗队伍服务，不依赖应用静态容器。</summary>
    [ActivatorUtilitiesConstructor]
    public AutoLeyLineOutcropSettingsViewModel(JObject original, IResinSettingsDialogs? dialogs = null,
        ICombatTeamService? combatTeams = null) : base(original)
    {
        // 1. 树脂与战斗队伍
        _originalResin = ResinUsageViewModelSupport.Read(Original["resin_usage"], AutoLeyLineOutcropTask.ResinCapability);
        Resin = new("自动地脉花", AutoLeyLineOutcropTask.ResinCapability, _originalResin, dialogs);
        TrackEdits([Resin]);

        // 2. 目标、好感队与拾取
        _originalLeyLineType = ReadString(Original, "ley_line_outcrop_type");
        _originalCountry = ReadString(Original, "country");
        _originalFriendshipTeam = ReadString(Original, FriendshipTeamKey);
        _originalScanDrops = ReadBool(Original, "scan_drops_after_reward_enabled");
        _originalScanDropsSeconds = ReadInt(Original, "scan_drops_after_reward_seconds");
        _originalKazuhaPickup = ReadBool(Original, "kazuha_pickup_enabled", true);
        _originalQinDoublePickUp = ReadBool(Original, "qin_double_pick_up");
        _leyLineType = _originalLeyLineType;
        _country = _originalCountry;
        _friendshipTeam = _originalFriendshipTeam;
        _scanDrops = _originalScanDrops;
        _scanDropsSeconds = _originalScanDropsSeconds;
        _kazuhaPickup = _originalKazuhaPickup;
        _qinDoublePickUp = _originalQinDoublePickUp;

        // 3. 好感队领奖后需要切回战斗队伍，因此战斗队伍必须填写队伍名
        InitializeCombatTeam(AutoLeyLineOutcropTask.CombatCapability, combatTeams, CheckFriendshipTeam);
    }

    /// <summary>配置好感队但战斗队伍没有队伍名时给出警示，与任务入口的校验一致。</summary>
    /// <param name="setup">实际生效的战斗设置。</param>
    /// <returns>警示文字；没有问题时为 null。</returns>
    private string? CheckFriendshipTeam(CombatSetup setup)
        => !string.IsNullOrWhiteSpace(FriendshipTeam) && string.IsNullOrWhiteSpace(setup.PartyName)
            ? FriendshipTeamHint
            : null;

    /// <summary>好感队变化后重新检查战斗队伍。</summary>
    /// <param name="value">新的好感队名称。</param>
    partial void OnFriendshipTeamChanged(string value) => CombatTeam?.Refresh();

    /// <summary>收集地脉花配置的真实变化。</summary>
    /// <param name="changes">接收变化的对象。</param>
    public override void CollectChanges(JObject changes)
    {
        if (Resin.Value != _originalResin) changes["resin_usage"] = JObject.Parse(SoloTaskJson.Serialize(Resin.Value));
        WriteCombatTeam(changes);
        WriteString(changes, "ley_line_outcrop_type", _originalLeyLineType, LeyLineType);
        WriteString(changes, "country", _originalCountry, Country);
        WriteString(changes, FriendshipTeamKey, _originalFriendshipTeam, FriendshipTeam);
        WriteBool(changes, "scan_drops_after_reward_enabled", _originalScanDrops, ScanDrops);
        WriteInt(changes, "scan_drops_after_reward_seconds", _originalScanDropsSeconds, Math.Max(0, ScanDropsSeconds));
        WriteBool(changes, "kazuha_pickup_enabled", _originalKazuhaPickup, KazuhaPickup);
        WriteBool(changes, "qin_double_pick_up", _originalQinDoublePickUp, QinDoublePickUp);
    }
}
