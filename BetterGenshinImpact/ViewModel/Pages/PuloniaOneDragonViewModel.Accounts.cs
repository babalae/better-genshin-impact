using System;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 一条龙页与账号有关的部分：为谁运行、管理账号和路线 CD。
/// </summary>
public partial class PuloniaOneDragonViewModel
{
    /// <summary>“开始”旁边的箭头：改为其他账号，或为多个账号运行。</summary>
    public PuloniaPlanStartViewModel StartOptions { get; }

    /// <summary>账号列表或当前账号变化（可能来自后台线程）后更新账号选择和运行状态。</summary>
    private void OnAccountsChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.InvokeAsync(StartOptions.RefreshAsync);
        QueueStatusRefresh();
    }

    /// <summary>打开“管理账号”窗口，添加账号、填写 UID 或登录资料。</summary>
    [RelayCommand] private void ManageGenshinAccounts() => _windows?.ShowAccounts();

    /// <summary>
    /// “更多 → 查看路线 CD”：打开“管理账号”窗口的“路线 CD”，选中当前账号，并按这份配置筛选。本页不显示路线 CD 标记。
    /// </summary>
    [RelayCommand]
    private async Task ShowRouteCooldownsAsync()
    {
        if (SelectedConfiguration is not { } document) return;
        // 账号目录可能尚未读取（本页不计算路线 CD），先确保读取后再选账号
        await Session.EnsureCooldownAccountsAsync();
        _windows?.ShowRouteCooldowns(Session.GetCooldownAccount()?.Id, document.Id);
    }
}
