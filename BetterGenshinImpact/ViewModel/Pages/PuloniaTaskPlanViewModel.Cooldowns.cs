using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 任务计划页头部的“查看路线 CD”。任务树的路线 CD 标记按当前账号显示。
/// </summary>
public partial class PuloniaTaskPlanViewModel
{
    /// <summary>“管理账号”窗口入口；测试直接构造时为空。</summary>
    private readonly IPuloniaWindowService? _windows;

    /// <summary>
    /// 在“管理账号”窗口查看路线 CD：选中本页当前显示 CD 的账号，并按当前计划筛选。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanShowRouteCooldowns))]
    private void ShowRouteCooldowns()
    {
        if (SelectedDocument is { } document)
            _windows?.ShowRouteCooldowns(Session.GetCooldownAccount()?.Id, document.Id);
    }

    /// <summary>选中了计划时可以查看路线 CD。</summary>
    private bool CanShowRouteCooldowns() => SelectedDocument is not null && _windows is not null;
}
