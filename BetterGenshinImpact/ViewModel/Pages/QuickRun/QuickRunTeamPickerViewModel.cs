using BetterGenshinImpact.Service.I18n;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>队伍下拉框的一项。</summary>
/// <param name="Text">显示文字。</param>
/// <param name="Choice">对应的选择；沿用默认或填写新队伍时为 null。</param>
/// <param name="IsNewParty">是否为“填写游戏里的队伍名”。</param>
public sealed record QuickRunTeamOption(string Text, QuickRunTeamChoice? Choice, bool IsNewParty = false)
{
    /// <summary>下拉框和读屏使用显示文字。</summary>
    /// <returns>显示文字。</returns>
    public override string ToString() => Text;
}

/// <summary>
/// 选一支队伍：已有的战斗队伍、当前队伍，或直接填写游戏内队伍名。队伍引导、单项设置和队伍总览共用。
/// </summary>
public sealed partial class QuickRunTeamPickerViewModel : ObservableObject
{
    /// <summary>可选的队伍。</summary>
    public IReadOnlyList<QuickRunTeamOption> Options { get; }

    /// <summary>选中的队伍；只在界面移除下拉框时短暂为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnteringName), nameof(Error), nameof(HasError))]
    private QuickRunTeamOption? _selected;

    /// <summary>填写的游戏内队伍名。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(HasError))]
    private string _partyName = string.Empty;

    /// <summary>是否正在填写游戏内队伍名。</summary>
    public bool IsEnteringName => Selected?.IsNewParty == true;

    /// <summary>还不能使用的原因；可以使用时为 null。</summary>
    public string? Error => IsEnteringName ? QuickRunTeamEditor.Validate(PartyName) : null;

    /// <summary>填写的队伍名是否有问题；还没有填写时不提示。</summary>
    public bool HasError => PartyName.Length > 0 && Error is not null;

    /// <summary>建立队伍选择。</summary>
    /// <param name="teams">战斗队伍目录。</param>
    /// <param name="current">当前选择；没有选过时为 null。</param>
    /// <param name="inheritText">“沿用默认”一项的文字；必须明确选择时为 null。</param>
    /// <param name="allowsCondition">是否可以按地图追踪条件配置换队。</param>
    public QuickRunTeamPickerViewModel(PuloniaCombatTeamSettings teams, QuickRunTeamChoice? current, string? inheritText, bool allowsCondition)
    {
        var options = new List<QuickRunTeamOption>();
        if (inheritText is not null) options.Add(new QuickRunTeamOption(inheritText, null));
        options.AddRange(teams.Teams.Where(team => team.Setup.PartyName.Length > 0 || team.Id == current?.TeamId)
            .Select(team => new QuickRunTeamOption(QuickRunTeamResolver.Describe(team), new QuickRunTeamChoice(QuickRunTeamMode.Team, team.Id))));
        options.Add(new QuickRunTeamOption(I18nService.Instance.Translate("用当前队伍，不切换"), new QuickRunTeamChoice(QuickRunTeamMode.Current)));
        if (allowsCondition)
            options.Add(new QuickRunTeamOption(I18nService.Instance.Translate("按地图追踪条件配置"), new QuickRunTeamChoice(QuickRunTeamMode.Condition)));
        options.Add(new QuickRunTeamOption(I18nService.Instance.Translate("填写游戏里的队伍名…"), null, IsNewParty: true));
        Options = options;
        // 没有选过时：可以沿用默认就选中它，否则直接让用户填写
        _selected = current is null
            ? inheritText is null ? options[^1] : options[0]
            : options.FirstOrDefault(option => option.Choice == current) ?? options[0];
    }

    /// <summary>取得选择；填写了新队伍名时在目录草稿中登记。</summary>
    /// <param name="teams">战斗队伍目录草稿。</param>
    /// <param name="isCombat">是否为“打秘境和首领”；新队伍沿用原来默认队伍的策略和打法。</param>
    /// <returns>选择；沿用默认时为 null。</returns>
    public QuickRunTeamChoice? Resolve(PuloniaCombatTeamSettings teams, bool isCombat) => IsEnteringName
        ? new QuickRunTeamChoice(QuickRunTeamMode.Team, QuickRunTeamEditor.GetOrAddParty(teams, PartyName, isCombat ? teams.DefaultTeam.Setup : null).Id)
        : Selected?.Choice;
}
