using BetterGenshinImpact.Service.I18n;
using System;
using System.IO;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>
/// 队伍引导：点“运行”但还没有选过对应用途的队伍时显示。说明为什么要选，保存后直接运行。
/// </summary>
public sealed partial class QuickRunTeamGuideViewModel : QuickRunPanelViewModel
{
    /// <summary>运行前检查的结果，说明缺哪一项。</summary>
    private readonly QuickRunPreparation _preparation;

    /// <summary>这一次的临时选择。</summary>
    private readonly QuickRunOptions _options;

    /// <summary>保存队伍选择。</summary>
    private readonly QuickRunTeamSaver _teamSaver;

    /// <summary>用新的临时选择继续运行，由页面提供。</summary>
    private readonly Func<QuickRunOptions, Task> _continue;

    /// <summary>为什么要选队伍。</summary>
    public string Notice { get; }

    /// <summary>是否因为路线需要特定角色。</summary>
    public bool IsCharacterGap => _preparation.Gap == QuickRunTeamGap.Characters;

    /// <summary>是否正在选择战斗用的队伍；只有这时才需要说明战斗策略。</summary>
    public bool IsCombatGap => _preparation.Gap == QuickRunTeamGap.Combat;

    /// <summary>队伍选择。</summary>
    public QuickRunTeamPickerViewModel Team { get; }

    /// <summary>是否可以跳过需要特定角色的路线。</summary>
    public bool CanSkip => IsCharacterGap && _preparation.AffectedRoutes < _preparation.TotalRoutes;

    /// <summary>“换一支队伍”的文字。</summary>
    public string ChangeTeamText => string.Format(I18nService.Instance.Translate("换一支有{0}的队伍"), _preparation.MissingCharacters.DescribeCharacters());

    /// <summary>“跳过”的文字。</summary>
    public string SkipText => string.Format(I18nService.Instance.Translate("跳过这 {0} 条，只跑其余 {1} 条"), _preparation.AffectedRoutes, _preparation.TotalRoutes - _preparation.AffectedRoutes);

    /// <summary>“以后都用这支队伍”的文字。</summary>
    public string RememberText => string.Format(I18nService.Instance.Translate("以后需要{0}的路线都用这支队伍"), _preparation.MissingCharacters.DescribeCharacters());

    /// <summary>是否选择跳过需要特定角色的路线。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChangingTeam))]
    private bool _isSkipping;

    /// <summary>是否选择队伍，与跳过二选一。</summary>
    public bool IsChangingTeam
    {
        get => !IsSkipping;
        set => IsSkipping = !value;
    }

    /// <summary>是否以后需要这些角色的路线都用这支队伍；不勾选时只用于这一条。</summary>
    [ObservableProperty] private bool _isRemembered = true;

    /// <summary>建立队伍引导。</summary>
    /// <param name="preparation">运行前检查的结果。</param>
    /// <param name="options">这一次的临时选择。</param>
    /// <param name="service">快速运行服务。</param>
    /// <param name="teamSaver">保存队伍选择。</param>
    /// <param name="continueRun">继续运行的方法。</param>
    public QuickRunTeamGuideViewModel(QuickRunPreparation preparation, QuickRunOptions options, QuickRunService service,
        QuickRunTeamSaver teamSaver, Func<QuickRunOptions, Task> continueRun) : base(preparation.Item, () => Task.CompletedTask, [])
    {
        _preparation = preparation;
        _options = options;
        _teamSaver = teamSaver;
        _continue = continueRun;
        Notice = preparation.Gap switch
        {
            QuickRunTeamGap.Combat => I18nService.Instance.Translate("还没有选过战斗用的队伍。选一次，秘境、首领和打怪路线以后都用它；任务计划里没有单独选队伍的战斗任务也会使用。"),
            QuickRunTeamGap.Collect => I18nService.Instance.Translate("还没有选过采集用的队伍。选一次，以后采集都用它。"),
            _ => string.Format(I18nService.Instance.Translate("有 {0} 条路线需要{1}，队伍里没有就跑不了。"), preparation.AffectedRoutes, preparation.MissingCharacters.DescribeCharacters())
        };
        Team = new QuickRunTeamPickerViewModel(service.Teams, null, null,
            allowsCondition: preparation.Gap != QuickRunTeamGap.Combat && service.HasPartyConditions);
    }

    /// <summary>保存选择并继续运行；运行前会重新检查，还缺其他用途的队伍时继续引导。</summary>
    [RelayCommand]
    private async Task SaveAndRunAsync()
    {
        Message = string.Empty;
        if (IsSkipping)
        {
            await _continue(_options with { SkipsCharacterRoutes = true });
            return;
        }

        if (Team.Error is { } error)
        {
            Message = error;
            return;
        }

        try
        {
            await (_preparation.Gap switch
            {
                QuickRunTeamGap.Combat => _teamSaver.SaveAsync(Team, QuickRunTeamPurpose.Combat),
                QuickRunTeamGap.Collect => _teamSaver.SaveAsync(Team, QuickRunTeamPurpose.Collect),
                _ when IsRemembered => _teamSaver.SaveAsync(Team, QuickRunTeamPurpose.Characters, _preparation.MissingCharacters),
                _ => _teamSaver.SaveAsync(Team, QuickRunTeamPurpose.Entry, entryKey: _preparation.Item.Key)
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Message = I18nService.Instance.Translate("没有保存：") + ex.Message;
            return;
        }

        await _continue(_options);
    }
}
