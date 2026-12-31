using System.Linq;
using System.Windows;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>战斗队伍目录与窗口入口：目录取自编辑会话，窗口在视图层创建。</summary>
/// <param name="session">两个页面共用的编辑会话，负责目录的读取、保存与通知。</param>
public sealed class CombatTeamService(PuloniaPlanEditingSession session) : ICombatTeamService
{
    /// <inheritdoc />
    public PuloniaCombatTeamSettings? Teams => session.CombatTeams;

    /// <inheritdoc />
    public CombatSetupEditResult? EditSetup(CombatSetup setup, CombatSetupCapability capability)
    {
        var viewModel = new CombatSetupDialogViewModel(setup, capability, session.AddCombatTeamAsync);
        return new CombatSetupDialog(viewModel) { Owner = GetOwner() }.ShowDialog() == true ? viewModel.Result : null;
    }

    /// <inheritdoc />
    public void ManageTeams(string? selectTeamId = null)
        => new PuloniaCombatTeamManagerWindow(new PuloniaCombatTeamManagerViewModel(session, selectTeamId))
        {
            Owner = GetOwner()
        }.ShowDialog();

    /// <summary>以当前活动窗口为所有者，使窗口显示在打开它的窗口之上。</summary>
    private static Window GetOwner()
        => Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
           ?? Application.Current.MainWindow;
}
