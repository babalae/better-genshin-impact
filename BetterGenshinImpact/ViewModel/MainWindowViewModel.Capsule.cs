using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Remote;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 标题栏胶囊：每个在线实例正在为哪个账户做什么任务。只显示正在发生的事，不用来设置账户。
/// 始终显示，没有运行时显示本窗口的实例名；只有主实例的窗口列出其他实例。
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>有在线子实例时读取它们运行状态的间隔；本窗口的运行由事件通知，不需要定时读取。</summary>
    private static readonly TimeSpan ActivityRefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>账户目录，提供正在运行的账户名称。</summary>
    private readonly IPuloniaAccountService _puloniaAccounts;

    /// <summary>本窗口的任务服务：运行变化通知与停止。</summary>
    private readonly IPuloniaTaskService _puloniaTaskService;

    /// <summary>跨实例运行视图，读取各实例正在执行的运行。</summary>
    private readonly PuloniaRunOverview _puloniaRunOverview;

    /// <summary>主实例下发运行的跟踪器；子实例运行状态读不出时据此显示。</summary>
    private readonly PuloniaRunDispatcher _puloniaRunDispatcher;

    /// <summary>执行记录窗口与账户窗口的入口。</summary>
    private readonly IPuloniaWindowService _puloniaWindows;

    /// <summary>合并运行、账户、子实例变化和定时器的刷新请求，在 UI 线程逐次执行。</summary>
    private PuloniaCoalescedRefresh? _activityRefresh;

    /// <summary>有在线子实例期间的定时器。</summary>
    private DispatcherTimer? _activityTimer;

    /// <summary>本窗口正在执行的运行 ID；没有运行时为 null。</summary>
    private string? _localRunId;

    /// <summary>本窗口正在做什么。</summary>
    public InstanceActivity LocalActivity { get; }

    /// <summary>胶囊是否展开。</summary>
    [ObservableProperty] private bool _isCapsuleOpen;

    /// <summary>订阅运行与账户变化并读取一次；在构造函数末尾调用。</summary>
    private void InitializeCapsule()
    {
        _activityRefresh = new PuloniaCoalescedRefresh(RefreshActivitiesAsync, TimeSpan.FromMilliseconds(100));
        _puloniaTaskService.RunChanged += OnActivityChanged;
        _puloniaAccounts.AccountsChanged += OnActivityChanged;
        _puloniaRunDispatcher.Changed += OnActivityChanged;
        _activityRefresh.Request();
    }

    /// <summary>解除订阅并停止定时读取；在释放时调用。</summary>
    private void DisposeCapsule()
    {
        _puloniaTaskService.RunChanged -= OnActivityChanged;
        _puloniaAccounts.AccountsChanged -= OnActivityChanged;
        _puloniaRunDispatcher.Changed -= OnActivityChanged;
        _activityTimer?.Stop();
    }

    /// <summary>运行、账户目录、下发运行变化（可能来自后台线程）或定时器到点后请求刷新。</summary>
    private void OnActivityChanged(object? sender, EventArgs e) => _activityRefresh?.Request();

    /// <summary>在线子实例变化后：有子实例时开始定时读取并立即读取一次，没有时停止。</summary>
    partial void OnConnectedChildInstancesChanged(IReadOnlyList<ConnectedInstanceItem> value)
    {
        if (_activityTimer is null && Application.Current?.Dispatcher is { } dispatcher)
        {
            _activityTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = ActivityRefreshInterval };
            _activityTimer.Tick += OnActivityChanged;
        }
        if (value.Count > 0)
            _activityTimer?.Start();
        else
            _activityTimer?.Stop();
        _activityRefresh?.Request();
    }

    /// <summary>
    /// 读取各实例正在执行的运行与账户目录，更新本窗口与各在线子实例正在做什么；读取失败时保留上一次的显示。
    /// </summary>
    private async Task RefreshActivitiesAsync()
    {
        if (_disposed)
            return;
        // 1. 账户可能在其他实例中新增或改名，每次都重新读取目录
        IReadOnlyDictionary<string, PuloniaTaskRunView> active;
        IReadOnlyList<PuloniaGenshinAccountProfile> accounts;
        try
        {
            active = await _puloniaRunOverview.ListActiveRunsAsync();
            accounts = (await _puloniaAccounts.LoadAccountsAsync()).Accounts;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "读取 Pulonia 运行状态失败，标题栏暂不更新正在做的任务");
            return;
        }
        if (_disposed)
            return;

        // 2. 本窗口
        var local = active.GetValueOrDefault(_puloniaRunOverview.CurrentInstanceKey);
        _localRunId = local?.RunId;
        LocalActivity.Update(local?.PlanName, local?.AccountId, accounts);

        // 3. 在线子实例：优先取它 state.json 的活动运行，读不出时取下发跟踪器中连接正常的运行（不知道账户）
        var dispatched = _puloniaRunDispatcher.ListRuns();
        foreach (var item in ConnectedChildInstances)
        {
            var run = item.InstanceKey is { } key ? active.GetValueOrDefault(key) : null;
            var planName = run?.PlanName ?? dispatched.FirstOrDefault(tracked => tracked.Instance == item.InstanceKey
                && !tracked.IsDisconnected && tracked.PlanName.Length > 0
                && tracked.Status is PuloniaTaskRunStatus.Running or PuloniaTaskRunStatus.Cancelling)?.PlanName;
            item.Activity.Update(planName, run?.AccountId, accounts);
        }
    }

    /// <summary>展开胶囊，列出每个在线实例。</summary>
    [RelayCommand]
    private void OpenCapsule() => IsCapsuleOpen = true;

    /// <summary>打开执行记录窗口，显示全部计划的记录。</summary>
    [RelayCommand]
    private void ShowHistory()
    {
        IsCapsuleOpen = false;
        _puloniaWindows.ShowHistory();
    }

    /// <summary>打开账户窗口。</summary>
    [RelayCommand]
    private void ManageAccounts()
    {
        IsCapsuleOpen = false;
        _puloniaWindows.ShowAccounts();
    }

    /// <summary>停止本窗口正在执行的运行，等待当前任务退出；期间按钮不可用。</summary>
    [RelayCommand]
    private async Task StopLocalRunAsync()
    {
        if (_localRunId is not { } runId)
            return;
        try
        {
            await _puloniaTaskService.CancelAsync(runId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "停止 Pulonia 运行失败");
            await ThemedMessageBox.WarningAsync("停止失败：" + ex.Message, "停止任务");
        }
    }
}
