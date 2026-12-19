using System;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.GameTask.Common.Combat;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Combat;

/// <summary>一份战斗设置的编辑草稿，战斗队伍管理窗口与单独设置弹窗共用。</summary>
public sealed partial class CombatSetupEditorViewModel : ObservableObject
{
    /// <summary>任一输入变化时触发，供宿主标记未保存的修改。</summary>
    public event EventHandler? Edited;

    /// <summary>可以选择的战斗策略类型。</summary>
    public CombatStrategyKind StrategyKinds { get; }

    /// <summary>游戏内队伍名称；留空使用当前队伍。</summary>
    [ObservableProperty] private string _partyName;

    /// <summary>战斗策略，使用策略选择器的规范值。</summary>
    [ObservableProperty] private string _strategy;

    /// <summary>按 CD 跳过出招的角色与秒数。</summary>
    [ObservableProperty] private string _actionSchedulerByCd;

    /// <summary>盾奶位编号；空字符串表示不使用。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGuardian))]
    private string _guardianAvatar;

    /// <summary>盾奶位的元素战技是否长按。</summary>
    [ObservableProperty] private bool _guardianAvatarHold;

    /// <summary>盾奶位是否自动释放元素战技并跳过该角色的策略。</summary>
    [ObservableProperty] private bool _guardianCombatSkip;

    /// <summary>盾奶位是否自动释放元素爆发并跳过该角色的策略。</summary>
    [ObservableProperty] private bool _guardianBurstEnabled;

    /// <summary>打法区域是否展开；已有打法设置时默认展开，避免用户看不到它们。</summary>
    [ObservableProperty] private bool _isTacticsExpanded;

    /// <summary>是否选择了盾奶位；未选择时相关开关不可用。</summary>
    public bool HasGuardian => !string.IsNullOrEmpty(GuardianAvatar);

    /// <summary>当前输入对应的战斗设置。</summary>
    public CombatSetup Value => new()
    {
        PartyName = PartyName?.Trim(),
        Strategy = Strategy,
        ActionSchedulerByCd = ActionSchedulerByCd?.Trim(),
        GuardianAvatar = GuardianAvatar,
        GuardianAvatarHold = GuardianAvatarHold,
        GuardianCombatSkip = GuardianCombatSkip,
        GuardianBurstEnabled = GuardianBurstEnabled
    };

    /// <summary>从一份战斗设置建立草稿。</summary>
    /// <param name="setup">初始内容。</param>
    /// <param name="strategyKinds">可以选择的战斗策略类型；战斗队伍可被多种任务使用，因此允许全部类型。</param>
    public CombatSetupEditorViewModel(CombatSetup setup, CombatStrategyKind strategyKinds = CombatStrategyKind.All)
    {
        StrategyKinds = strategyKinds;
        _partyName = setup.PartyName;
        // 参数可能保存旧名称或绝对路径，选择器统一使用规范值
        _strategy = CombatStrategyResolver.Parse(setup.Strategy).Value;
        _actionSchedulerByCd = setup.ActionSchedulerByCd;
        _guardianAvatar = setup.GuardianAvatar;
        _guardianAvatarHold = setup.GuardianAvatarHold;
        _guardianCombatSkip = setup.GuardianCombatSkip;
        _guardianBurstEnabled = setup.GuardianBurstEnabled;
        _isTacticsExpanded = HasGuardian || !string.IsNullOrWhiteSpace(_actionSchedulerByCd);
        PropertyChanged += (_, e) =>
        {
            // 展开折叠只是界面状态
            if (e.PropertyName is not (nameof(IsTacticsExpanded) or nameof(HasGuardian)))
                Edited?.Invoke(this, EventArgs.Empty);
        };
    }
}
