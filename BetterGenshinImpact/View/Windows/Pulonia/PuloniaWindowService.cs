using System;
using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Games;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Microsoft.Extensions.DependencyInjection;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>
/// 执行记录窗口与“管理账号”窗口：非模态，各自最多一个。窗口不设置所有者，可以和主窗口并排查看，也不会挡在主窗口上面；
/// 主窗口退出时程序随之退出，两个窗口一并关闭。触发设置窗口是主窗口的模态子窗口。
/// </summary>
/// <param name="services">打开窗口时才取用视图模型；“管理账号”窗口的视图模型依赖本服务，不能在构造时注入。</param>
public sealed class PuloniaWindowService(IServiceProvider services) : IPuloniaWindowService
{
    /// <summary>已打开的“管理账号”窗口；没有打开时为 null。</summary>
    private PuloniaAccountsWindow? _accountsWindow;

    /// <summary>已打开的执行记录窗口；没有打开时为 null。</summary>
    private PuloniaTaskHistoryWindow? _historyWindow;

    /// <inheritdoc />
    public void ShowAccounts(bool addAccount = false)
    {
        // 重新打开时从当前账号的“资料”开始；已经打开的窗口保留正在查看的账号和页签
        if (_accountsWindow is null || addAccount)
            services.GetRequiredService<PuloniaAccountsViewModel>().RequestShowProfile(addAccount);
        OpenAccountsWindow();
    }

    /// <inheritdoc />
    public void ShowRouteCooldowns(string? accountId, string? planId)
    {
        // 先记下请求：窗口显示、账号列表就绪后再选中账号并切换页签
        services.GetRequiredService<PuloniaAccountsViewModel>().RequestShowRouteCooldowns(accountId, planId);
        OpenAccountsWindow();
    }

    /// <inheritdoc />
    public void ShowHistory(string? planId = null)
    {
        if (_historyWindow is null)
        {
            // 窗口使用自己的记录实例，不改写任务计划页“执行记录”页签的计划范围；关闭时解除订阅
            var history = new PuloniaTaskHistoryViewModel(
                services.GetRequiredService<IPuloniaTaskService>(), services.GetRequiredService<PuloniaTaskStore>(),
                services.GetRequiredService<PuloniaRunOverview>(), services.GetRequiredService<AccountGameActions>())
            {
                CanChoosePlan = true
            };
            _historyWindow = new PuloniaTaskHistoryWindow(history);
            _historyWindow.Closed += (_, _) =>
            {
                _historyWindow = null;
                history.Dispose();
            };
        }
        _historyWindow.ViewModel.PlanFilterId = planId;
        ShowWindow(_historyWindow);
    }

    /// <inheritdoc />
    public void ShowTriggers(PuloniaPlanTriggersViewModel triggers)
        => new PuloniaTriggerSettingsWindow(triggers) { Owner = Application.Current.MainWindow }.ShowDialog();

    /// <inheritdoc />
    public void ActivateMainWindow()
    {
        if (Application.Current?.MainWindow is not { } main)
            return;
        // 主窗口可能已隐藏到托盘或最小化
        main.Show();
        if (main.WindowState == WindowState.Minimized)
            SystemCommands.RestoreWindow(main);
        main.Activate();
    }

    /// <summary>打开“管理账号”窗口；视图模型是单例，窗口关闭后保留选中的账号。</summary>
    private void OpenAccountsWindow()
    {
        if (_accountsWindow is null)
        {
            _accountsWindow = new PuloniaAccountsWindow(services.GetRequiredService<PuloniaAccountsViewModel>());
            _accountsWindow.Closed += (_, _) => _accountsWindow = null;
        }
        ShowWindow(_accountsWindow);
    }

    /// <summary>显示并激活窗口；首次显示时居中到主窗口，已最小化时还原。</summary>
    /// <param name="window">要显示的窗口</param>
    private static void ShowWindow(Window window)
    {
        if (!window.IsVisible)
            WindowHelper.CenterOnVisibleOwner(window);
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            SystemCommands.RestoreWindow(window);
        window.Activate();
    }
}
