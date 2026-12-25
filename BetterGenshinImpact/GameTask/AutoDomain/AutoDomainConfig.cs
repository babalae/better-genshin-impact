using BetterGenshinImpact.GameTask.Common.Resin;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;

namespace BetterGenshinImpact.GameTask.AutoDomain;

[Serializable]
public partial class AutoDomainConfig : ObservableObject
{
    /// <summary>统一树脂设置；为空时在读取配置后由旧字段迁移。</summary>
    [ObservableProperty]
    private ResinUsage? _resinUsage;

    /// <summary>
    /// 战斗结束后延迟几秒再开始寻找石化古树，秒
    /// </summary>
    [ObservableProperty]
    private double _fightEndDelay = 5;

    /// <summary>
    /// 寻找古树时，短距离移动，用于识别速度过慢的计算机使用
    /// </summary>
    [ObservableProperty]
    private bool _shortMovement = false;

    /// <summary>
    /// 寻找古树时，短距离移动，用于识别速度过慢的计算机使用
    /// </summary>
    [ObservableProperty]
    private bool _walkToF = true;

    /// <summary>
    /// 寻找古树时，短距离移动的次数
    /// </summary>
    [ObservableProperty]
    private int _leftRightMoveTimes = 3;

    /// <summary>
    /// 自动吃药
    /// </summary>
    [ObservableProperty]
    private bool _autoEat = false;
    
    // 刷副本使用的队伍名称
    [ObservableProperty]
    private string _partyName = string.Empty;

    // 需要刷取的副本名称
    [ObservableProperty]
    private string _domainName = string.Empty;

    /// <summary>
    /// 用户自定义的秘境（BetterGI 尚未收录的新秘境），会出现在秘境选择框的「自定义秘境」分组中，只能通过冒险之证传送。
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<CustomDomainEntry> _customDomains = [];

    // 结束后是否自动分解圣遗物
    [ObservableProperty]
    private bool _autoArtifactSalvage = false;
    
    // 周日奖励序号
    [ObservableProperty]
    private string _sundaySelectedValue = string.Empty;
    
    // 指定树脂的使用次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private bool _specifyResinUse = false;
    
    // 自定义使用树脂优先级
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private List<string> _resinPriorityList =
    [
        "浓缩树脂",
        "原粹树脂"
    ];
    
    // 使用原粹树脂刷取副本次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private int _originalResinUseCount = 0;
    // 使用原粹树脂(20)刷取副本次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private int _originalResin20UseCount = 0;

    // 使用原粹树脂(40)刷取副本次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private int _originalResin40UseCount = 0;
    
    //使用浓缩树脂刷取副本次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private int _condensedResinUseCount = 0;

    // 使用须臾树脂刷取副本次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private int _transientResinUseCount = 0;
    
    // 使用脆弱树脂刷取副本次数
    /// <summary>仅用于迁移旧树脂设置；界面与执行层使用 ResinUsage。</summary>
    [ObservableProperty]
    private int _fragileResinUseCount = 0;

    // 战斗死亡后重试次数
    [ObservableProperty]
    private int _reviveRetryCount = 3;

    /// <summary>
    /// 是否启用奖励名称识别。默认关闭。
    /// 开启后每轮领取奖励时会用 ONNX 图标匹配 + OCR 材料名双路识别奖励名称与数量，秘境结束打印汇总。
    /// </summary>
    [ObservableProperty]
    private bool _rewardRecognitionEnabled = false;

    /// <summary>
    /// 材料目标列表：按物品名与数量提前停止。
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<TargetItem> _targetItems = [];

    /// <summary>
    /// 是否根据提升指南中的培养计划自动计算今日刷取次数。
    /// 这是培养计划扫描、动态调整和备选秘境逻辑的总开关。
    /// </summary>
    [ObservableProperty]
    private bool _trainingGuideCalculateRunsEnabled = true;

    /// <summary>
    /// 培养计划刷取偏好。0：预留合成天赋收益；1：不依赖合成天赋收益。
    /// </summary>
    [ObservableProperty]
    private int _trainingGuideRunPreference;

    /// <summary>
    /// 预留的合成天赋收益百分比，取值范围 0～20。
    /// </summary>
    [ObservableProperty]
    private int _trainingGuideCraftingBonusReservePercent = 7;

    partial void OnTrainingGuideRunPreferenceChanged(int value)
    {
        if (value is not (0 or 1))
        {
            TrainingGuideRunPreference = 0;
        }
    }

    partial void OnTrainingGuideCraftingBonusReservePercentChanged(int value)
    {
        var normalized = Math.Clamp(value, 0, TrainingGuideRunCalculator.MaxCraftingBonusReservePercent);
        if (value != normalized)
        {
            TrainingGuideCraftingBonusReservePercent = normalized;
        }
    }

    /// <summary>
    /// 使用培养计划刷取时是否启用奖励识别。默认开启，用于后续动态调整刷取次数。
    /// 即使常规自动秘境奖励识别关闭，本选项开启时培养计划刷取仍会识别奖励。
    /// </summary>
    [ObservableProperty]
    private bool _trainingGuideRewardRecognitionEnabled = true;

    /// <summary>奖励识别失败后允许当前入口按原预算继续；默认关闭，失败即结束任务。</summary>
    [ObservableProperty]
    private bool _trainingGuideRewardFailureBudgetEnabled;

    /// <summary>培养详细诊断开关，默认关闭；统一保存文字记录和诊断截图。</summary>
    [ObservableProperty]
    private bool _trainingGuideDiagnosticsEnabled;

    /// <summary>仅培养指南启用入口选中、解锁检查和难度降级；默认关闭。</summary>
    [ObservableProperty]
    private bool _trainingGuideLowARAdaptationEnabled;

    // 培养计划完成或当天没有可刷取目标时使用的备选秘境
    [ObservableProperty]
    private string _trainingGuideFallbackDomainName = string.Empty;

    // 备选秘境在周日或限时活动中的奖励选择序号
    [ObservableProperty]
    private string _trainingGuideFallbackSundaySelectedValue = string.Empty;

    /// <summary>仅在尚无统一设置时，从旧字段迁移一次；已有新设置始终优先。</summary>
    public void MigrateLegacyResinUsage()
    {
        if (ResinUsage is not null) return;
        ResinUsage = ResinUsageLegacyMapper.FromDomain(SpecifyResinUse, OriginalResinUseCount, CondensedResinUseCount,
            TransientResinUseCount, FragileResinUseCount, OriginalResin20UseCount, OriginalResin40UseCount, out var warning);
        if (warning is not null) Serilog.Log.Warning("{Warning}", warning);
    }

    /// <summary>确保完成旧字段迁移并返回配置持有的设置；参数类读取后必须 Clone。</summary>
    /// <returns>配置持有的非空树脂设置。</returns>
    public ResinUsage EnsureResinUsage()
    {
        MigrateLegacyResinUsage();
        return ResinUsage!;
    }
}
