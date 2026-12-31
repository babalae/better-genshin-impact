using BetterGenshinImpact.Service.I18n;
using System;
using System.IO;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 任务“单独设置”弹窗：编辑一份只属于这个任务的战斗设置，也可以另存为战斗队伍供其他任务使用。
/// </summary>
public sealed partial class CombatSetupDialogViewModel : ObservableObject
{
    /// <summary>任务支持的战斗设置范围，确定前据此校验。</summary>
    private readonly CombatSetupCapability _capability;

    /// <summary>把设置存为新的战斗队伍，返回新队伍。</summary>
    private readonly Func<string, CombatSetup, Task<PuloniaCombatTeam>> _saveAsTeam;

    /// <summary>弹窗标题。</summary>
    public string WindowTitle => $"{_capability.TaskName}：单独设置战斗";

    /// <summary>战斗设置草稿。</summary>
    public CombatSetupEditorViewModel Editor { get; }

    /// <summary>校验或保存失败的原因。</summary>
    [ObservableProperty] private string _message = string.Empty;

    /// <summary>确认后的结果；取消时为 null。</summary>
    public CombatSetupEditResult? Result { get; private set; }

    /// <summary>请求宿主窗口按确认（true）或取消（false）关闭。</summary>
    public event EventHandler<bool>? RequestClose;

    /// <summary>建立单独设置弹窗。</summary>
    /// <param name="setup">初始内容，取当前生效的设置。</param>
    /// <param name="capability">任务支持的战斗设置范围。</param>
    /// <param name="saveAsTeam">把设置存为新的战斗队伍。</param>
    public CombatSetupDialogViewModel(CombatSetup setup, CombatSetupCapability capability,
        Func<string, CombatSetup, Task<PuloniaCombatTeam>> saveAsTeam)
    {
        _capability = capability;
        _saveAsTeam = saveAsTeam;
        Editor = new CombatSetupEditorViewModel(setup, capability.StrategyKinds);
    }

    /// <summary>校验后确认，只用于当前任务。</summary>
    [RelayCommand]
    private void Confirm()
    {
        if (TryGetSetup() is { } setup)
            Complete(new CombatSetupEditResult(setup, null));
    }

    /// <summary>输入名称后另存为战斗队伍，任务改为使用这支队伍。</summary>
    [RelayCommand]
    private async Task SaveAsTeamAsync()
    {
        if (TryGetSetup() is not { } setup)
            return;
        var name = PromptDialog.Prompt(I18nService.Instance.Translate("请输入战斗队伍名称，其他任务也可以选用它。"), I18nService.Instance.Translate("另存为战斗队伍"), setup.PartyName);
        if (!string.IsNullOrWhiteSpace(name))
            await SaveAsTeamAsync(name, setup);
    }

    /// <summary>以指定名称保存战斗队伍；失败时保留弹窗和输入。</summary>
    /// <param name="name">队伍名称。</param>
    /// <param name="setup">已通过校验的战斗设置。</param>
    internal async Task SaveAsTeamAsync(string name, CombatSetup setup)
    {
        try
        {
            var team = await _saveAsTeam(name, setup);
            Complete(new CombatSetupEditResult(setup, team.Id));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Message = "另存失败：" + ex.Message;
        }
    }

    /// <summary>放弃修改。</summary>
    [RelayCommand]
    private void Cancel() => RequestClose?.Invoke(this, false);

    /// <summary>按任务能力校验当前输入；无效时显示原因并返回 null。</summary>
    private CombatSetup? TryGetSetup()
    {
        var setup = Editor.Value;
        Message = setup.Validate(_capability) ?? string.Empty;
        return Message.Length == 0 ? setup : null;
    }

    /// <summary>记录结果并关闭弹窗。</summary>
    private void Complete(CombatSetupEditResult result)
    {
        Result = result;
        RequestClose?.Invoke(this, true);
    }
}
