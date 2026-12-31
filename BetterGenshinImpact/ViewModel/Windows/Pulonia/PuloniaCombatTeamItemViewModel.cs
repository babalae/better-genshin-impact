using System;
using System.ComponentModel;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>战斗队伍管理窗口中的一支队伍，名称和设置都是草稿。</summary>
public sealed partial class PuloniaCombatTeamItemViewModel : ObservableObject
{
    /// <summary>队伍身份，保存后保持不变。</summary>
    public string Id { get; }

    /// <summary>队伍名称草稿。</summary>
    [ObservableProperty] private string _name;

    /// <summary>是否为全局默认。</summary>
    [ObservableProperty] private bool _isDefault;

    /// <summary>战斗设置草稿。</summary>
    public CombatSetupEditorViewModel Setup { get; }

    /// <summary>列表中的第二行：游戏内队伍与策略，列表较窄所以不带标签。</summary>
    public string Detail => CombatSetupText.Brief(Setup.Value);

    /// <summary>第二行的悬停提示：完整摘要，包含打法。</summary>
    public string DetailToolTip => CombatSetupText.Summary(Setup.Value);

    /// <summary>使用此队伍的计划，打开窗口时统计。</summary>
    public string UsageText { get; }

    /// <summary>名称、设置或全局默认变化时触发，供窗口标记未保存的修改。</summary>
    public event EventHandler? Edited;

    /// <summary>从一支战斗队伍建立草稿。</summary>
    /// <param name="team">战斗队伍。</param>
    /// <param name="isDefault">是否为全局默认。</param>
    /// <param name="usageText">使用情况说明。</param>
    public PuloniaCombatTeamItemViewModel(PuloniaCombatTeam team, bool isDefault, string usageText)
    {
        Id = team.Id;
        _name = team.Name;
        _isDefault = isDefault;
        UsageText = usageText;
        Setup = new CombatSetupEditorViewModel(team.Setup);
        Setup.Edited += (_, _) =>
        {
            OnPropertyChanged(nameof(Detail));
            OnPropertyChanged(nameof(DetailToolTip));
            Edited?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>按当前草稿生成要保存的战斗队伍。</summary>
    /// <returns>独立的战斗队伍。</returns>
    public PuloniaCombatTeam ToTeam() => new() { Id = Id, Name = Name.Trim(), Setup = Setup.Value };

    /// <inheritdoc />
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Name) or nameof(IsDefault))
            Edited?.Invoke(this, EventArgs.Empty);
    }
}
