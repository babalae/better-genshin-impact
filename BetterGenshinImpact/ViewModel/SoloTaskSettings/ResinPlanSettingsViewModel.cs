using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.GameTask.ResinPlan.Calendar;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.View;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Resin;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 体力计划的专属设置草稿。决定体力去向的选择（用量、合成、活动、首领与次数、秘境、地脉花等）都在本页直接编辑，
/// 修改后立即由 <see cref="Preview"/> 推算本次体力会用在哪里；弹窗只编辑队伍、战斗策略等执行细节。
/// 子任务的选择仍保存在各子任务参数的原有字段中，首领次数保存为首领自己的树脂使用设置。
/// </summary>
public partial class ResinPlanSettingsViewModel : SoloTaskSettingsViewModel
{
    /// <inheritdoc />
    public override string[] EditedParameterNames =>
        [
            "max_resin", "craft_condensed_first", "event_priority", "event_strict_resin", "domain_name", "sunday_selected_value",
            "domain", "boss", "stygian", "ley_line", "craft"
        ];

    /// <summary>开启限定用量时的初始点数，约等于一天自然恢复的树脂。</summary>
    public const int DefaultResinLimit = 180;

    /// <summary>载入时的体力用量；0 表示全部。</summary>
    private readonly int _originalMaxResin;

    /// <summary>载入时的优先合成开关。</summary>
    private readonly bool _originalCraftFirst;

    /// <summary>载入时的合成台地区。</summary>
    private readonly string _originalCraftCountry;

    /// <summary>载入时的优先满足活动开关；参数缺失时与任务默认值一致，视为开启。</summary>
    private readonly bool _originalEventPriority;

    /// <summary>载入时的严格使用 60 树脂开关。</summary>
    private readonly bool _originalEventStrictResin;

    /// <summary>载入时的秘境选择；参数缺失时与任务默认值一致，视为跟随培养计划。</summary>
    private readonly string _originalDomainName;

    /// <summary>载入时指定秘境的奖励序号。</summary>
    private readonly string _originalDomainSunday;

    /// <summary>是否优先满足活动：移涌领取与紊乱爆发期优先使用树脂。</summary>
    [ObservableProperty] private bool _eventPriority;

    /// <summary>移涌领取是否严格使用 20 档：开启时 20 档领取 3 次，关闭时 40 档领取 2 次。</summary>
    [ObservableProperty] private bool _eventStrictResin;

    /// <summary>是否限定本次体力用量；关闭时用完全部原粹与浓缩树脂。</summary>
    [ObservableProperty] private bool _limitResin;

    /// <summary>限定用量时本次最多消耗的点数。</summary>
    [ObservableProperty] private int _resinLimit;

    /// <summary>刷取前是否先合成浓缩树脂。</summary>
    [ObservableProperty] private bool _craftCondensedFirst;

    /// <summary>合成台所在地区。</summary>
    [ObservableProperty] private string _craftCountry;

    /// <summary>秘境阶段刷取的秘境；跟随培养计划时为提升指南选项值，空表示还没有选择。</summary>
    [ObservableProperty] private string _domainName;

    /// <summary>指定秘境在周日或限时全开时的奖励序号。</summary>
    [ObservableProperty] private string _domainSunday;

    /// <summary>合成台地区选项，与合成浓缩树脂任务一致。</summary>
    public static string[] CountryChoices => CraftCondensedResinSettingsViewModel.CountryChoices;

    /// <summary>地脉花国家选项。</summary>
    public static IReadOnlyList<string> LeyLineCountryChoices => TaskSettingsPageViewModel.LeyLineOutcropCountryList;

    /// <summary>地脉花类型选项。</summary>
    public static IReadOnlyList<string> LeyLineTypeChoices => TaskSettingsPageViewModel.LeyLineOutcropTypeList;

    /// <summary>按当前选择推算的本次体力去向与活动日历。</summary>
    public ResinPlanPreviewViewModel Preview { get; }

    /// <summary>秘境来源：跟随培养计划或指定秘境，读写 <see cref="DomainName"/>。</summary>
    public DomainSourceViewModel DomainSource { get; }

    /// <summary>自动秘境卡片。</summary>
    public ResinPlanSubTaskEntryViewModel Domain { get; }

    /// <summary>自动首领讨伐卡片。</summary>
    public ResinPlanSubTaskEntryViewModel Boss { get; }

    /// <summary>自动幽境危战卡片。</summary>
    public ResinPlanSubTaskEntryViewModel Stygian { get; }

    /// <summary>自动地脉花卡片。</summary>
    public ResinPlanSubTaskEntryViewModel LeyLine { get; }

    /// <summary>首领名称。</summary>
    public string BossName
    {
        get => Boss.GetText("boss_name");
        set => SetChoice(Boss, "boss_name", value, nameof(BossName));
    }

    /// <summary>首领是否刷至原粹耗尽；关闭时按 <see cref="BossRunCount"/> 讨伐。</summary>
    public bool BossExhaust
    {
        get => BossUsage.Mode == ResinUsageMode.Exhaust;
        set => BossUsage = BossUsage with { Mode = value ? ResinUsageMode.Exhaust : ResinUsageMode.RunCount };
    }

    /// <summary>首领讨伐次数。</summary>
    public int BossRunCount
    {
        get => Math.Max(1, BossUsage.RunCount);
        set => BossUsage = BossUsage with { RunCount = Math.Max(1, value) };
    }

    /// <summary>首领自己的树脂使用设置；体力计划只读取其中的使用方式与次数。</summary>
    private ResinUsage BossUsage
    {
        get => ResinUsageViewModelSupport.Read(Boss.Param["resin_usage"], ResinPlanBudget.BossCapability);
        set
        {
            if (value == BossUsage)
            {
                return;
            }

            Boss.SetValue("resin_usage", JObject.Parse(SoloTaskJson.Serialize(value)));
            OnPropertyChanged(nameof(BossExhaust));
            OnPropertyChanged(nameof(BossRunCount));
        }
    }

    /// <summary>盛材移涌的秘境；空表示跟随秘境阶段的选择。</summary>
    public string MaterialOverflowDomain
    {
        get => ResinPlanOptions.NormalizeDomain(Domain.GetText("material_overflow_domain_name"));
        set => SetChoice(Domain, "material_overflow_domain_name", value, nameof(MaterialOverflowDomain));
    }

    /// <summary>祝圣移涌的秘境；空表示跟随秘境阶段的选择。</summary>
    public string BlessingOverflowDomain
    {
        get => ResinPlanOptions.NormalizeDomain(Domain.GetText("blessing_overflow_domain_name"));
        set => SetChoice(Domain, "blessing_overflow_domain_name", value, nameof(BlessingOverflowDomain));
    }

    /// <summary>备选秘境；空表示保留剩余树脂。</summary>
    public string FallbackDomain
    {
        get => ResinPlanOptions.NormalizeDomain(Domain.GetText("training_guide_fallback_domain_name"));
        set => SetChoice(Domain, "training_guide_fallback_domain_name", value, nameof(FallbackDomain));
    }

    /// <summary>备选秘境在周日或限时全开时的奖励序号。</summary>
    public string FallbackSunday
    {
        get => Domain.GetText("training_guide_fallback_sunday_selected_value");
        set => SetChoice(Domain, "training_guide_fallback_sunday_selected_value", value, nameof(FallbackSunday));
    }

    /// <summary>幽境危战的首领序号，1～3。</summary>
    public int StygianBoss
    {
        get => ReadInt(Stygian.Param, "boss_num", 1);
        set
        {
            Stygian.SetValue("boss_num", value);
            OnPropertyChanged();
        }
    }

    /// <summary>地脉花所在国家。</summary>
    public string LeyLineCountry
    {
        get => LeyLine.GetText("country");
        set => SetChoice(LeyLine, "country", value, nameof(LeyLineCountry));
    }

    /// <summary>地脉花类型。</summary>
    public string LeyLineType
    {
        get => LeyLine.GetText("ley_line_outcrop_type");
        set => SetChoice(LeyLine, "ley_line_outcrop_type", value, nameof(LeyLineType));
    }

    /// <summary>从当前有效参数读取体力计划设置。</summary>
    /// <param name="original">当前有效参数快照。</param>
    public ResinPlanSettingsViewModel(JObject original) : this(original, null) { }

    /// <summary>注入可选的子任务设置弹窗、时钟与活动日历；隔离环境下子任务只显示摘要，预览使用本机时间与内置日历。</summary>
    /// <param name="original">当前有效参数快照。</param>
    /// <param name="dialogs">子任务设置弹窗。</param>
    /// <param name="clock">体力计划使用的服务器时间。</param>
    /// <param name="calendar">活动日历服务。</param>
    /// <param name="combatTeams">战斗队伍目录，用于子任务摘要。</param>
    [ActivatorUtilitiesConstructor]
    public ResinPlanSettingsViewModel(JObject original, IResinPlanSettingsDialogs? dialogs = null,
        ResinPlanClock? clock = null, ResinEventCalendarService? calendar = null,
        ICombatTeamService? combatTeams = null) : base(original)
    {
        // 1. 顶层设置
        _originalMaxResin = ReadInt(Original, "max_resin");
        _limitResin = _originalMaxResin > 0;
        _resinLimit = _originalMaxResin > 0 ? _originalMaxResin : DefaultResinLimit;
        _originalCraftFirst = ReadBool(Original, "craft_condensed_first");
        _craftCondensedFirst = _originalCraftFirst;
        _originalCraftCountry = Original["craft"] is JObject craft ? ReadString(craft, "country") : string.Empty;
        _craftCountry = _originalCraftCountry;
        _originalEventPriority = ReadBool(Original, "event_priority", true);
        _eventPriority = _originalEventPriority;
        _originalEventStrictResin = ReadBool(Original, "event_strict_resin");
        _eventStrictResin = _originalEventStrictResin;
        _originalDomainName = Original.ContainsKey("domain_name") ? ReadString(Original, "domain_name") : AutoDomainTask.TrainingGuideOption;
        _domainName = _originalDomainName;
        _originalDomainSunday = ReadString(Original, "sunday_selected_value");
        _domainSunday = _originalDomainSunday;
        DomainSource = new DomainSourceViewModel(() => DomainName, value => DomainName = value);

        // 2. 子任务卡片；首领战斗不稳定，参数缺失时默认不参与
        Domain = new(ResinPlanSubTaskSpec.Domain, Original, true, dialogs, combatTeams);
        Boss = new(ResinPlanSubTaskSpec.Boss, Original, false, dialogs, combatTeams);
        Stygian = new(ResinPlanSubTaskSpec.Stygian, Original, true, dialogs, combatTeams);
        LeyLine = new(ResinPlanSubTaskSpec.LeyLine, Original, true, dialogs, combatTeams);
        TrackEdits([Domain, Boss, Stygian, LeyLine], nameof(ResinPlanSubTaskEntryViewModel.Summary));

        // 3. 预览：任一选择变化后重新推算；预览自身的输入不属于任务参数，不转发为编辑
        Preview = new ResinPlanPreviewViewModel(clock, calendar);
        Preview.Update(BuildOptions());
        Edited += (_, _) => Preview.Update(BuildOptions());
    }

    /// <summary>计划默认战斗队伍或战斗队伍目录变化后刷新四个子任务的摘要。</summary>
    /// <param name="planTeamId">计划默认战斗队伍；没有设置时为 null。</param>
    public override void SetPlanCombatTeam(string? planTeamId)
    {
        foreach (var entry in new[] { Domain, Boss, Stygian, LeyLine })
        {
            entry.SetPlanCombatTeam(planTeamId);
        }
    }

    /// <summary>秘境变化后刷新秘境来源的两个单选项。</summary>
    partial void OnDomainNameChanged(string value) => DomainSource.Refresh();

    /// <summary>按当前输入生成排程所需的选择，字段含义与 <see cref="ResinPlanOptions.From"/> 一致。</summary>
    /// <returns>体力去向的选择。</returns>
    internal ResinPlanOptions BuildOptions() => new()
    {
        MaxResin = LimitResin ? Math.Max(1, ResinLimit) : 0,
        CraftFirst = CraftCondensedFirst,
        CraftCountry = CraftCountry,
        EventPriority = EventPriority,
        EventStrictResin = EventStrictResin,
        BossEnabled = Boss.Enabled,
        BossName = BossName,
        BossRunLimit = ResinPlanBudget.BossRunLimit(BossUsage),
        DomainEnabled = Domain.Enabled,
        DomainName = DomainName,
        DomainSunday = DomainSunday,
        FallbackDomain = FallbackDomain,
        FallbackSunday = FallbackSunday,
        MaterialOverflowDomain = MaterialOverflowDomain,
        BlessingOverflowDomain = BlessingOverflowDomain,
        StygianEnabled = Stygian.Enabled,
        StygianBoss = StygianBoss,
        LeyLineEnabled = LeyLine.Enabled,
        LeyLineCountry = LeyLineCountry,
        LeyLineType = LeyLineType
    };

    /// <summary>修改子任务中的一个选择，并通知界面；选择框在选项刷新时写回的 null 忽略。</summary>
    /// <param name="entry">子任务。</param>
    /// <param name="field">子任务参数名。</param>
    /// <param name="value">新值。</param>
    /// <param name="propertyName">对应的界面属性。</param>
    private void SetChoice(ResinPlanSubTaskEntryViewModel entry, string field, string? value, string propertyName)
    {
        if (value is null || value == entry.GetText(field))
        {
            return;
        }

        entry.SetValue(field, value);
        OnPropertyChanged(propertyName);
    }

    /// <summary>只提交相对快照真实变化的字段；子任务对象整体提交。</summary>
    /// <param name="changes">接收变化的对象。</param>
    public override void CollectChanges(JObject changes)
    {
        WriteInt(changes, "max_resin", _originalMaxResin, LimitResin ? Math.Max(1, ResinLimit) : 0);
        WriteBool(changes, "craft_condensed_first", _originalCraftFirst, CraftCondensedFirst);
        WriteBool(changes, "event_priority", _originalEventPriority, EventPriority);
        WriteBool(changes, "event_strict_resin", _originalEventStrictResin, EventStrictResin);
        WriteString(changes, "domain_name", _originalDomainName, DomainName);
        WriteString(changes, "sunday_selected_value", _originalDomainSunday, DomainSunday);
        if (!string.Equals(_originalCraftCountry, CraftCountry, StringComparison.Ordinal))
        {
            // 合成设置的其他字段由体力计划在运行时决定，这里只改地区
            var craft = Original["craft"] is JObject current ? (JObject)current.DeepClone() : new JObject();
            craft["country"] = CraftCountry;
            changes["craft"] = craft;
        }

        Domain.CollectChanges(changes);
        Boss.CollectChanges(changes);
        Stygian.CollectChanges(changes);
        LeyLine.CollectChanges(changes);
    }
}
