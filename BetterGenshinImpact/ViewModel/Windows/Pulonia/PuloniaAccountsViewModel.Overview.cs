using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// “管理账号”窗口中的只读信息：每个账号正在哪个实例做什么、最近一次运行，以及指定了所选账号的计划（点击跳转到对应页面）。
/// 只针对已保存的账号；运行信息在窗口打开期间定时读取。
/// </summary>
public partial class PuloniaAccountsViewModel
{
    /// <summary>窗口打开期间读取运行信息的间隔。</summary>
    private static readonly TimeSpan RunRefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>编辑会话：跳转到计划前记下要打开的计划。</summary>
    private readonly PuloniaPlanEditingSession _session;

    /// <summary>跨实例运行视图，读取账号正在执行的运行和最近一次运行；为空时不显示。</summary>
    private readonly PuloniaRunOverview? _runOverview;

    /// <summary>窗口入口，跳转到计划时把主窗口显示到最前；测试直接构造时为空。</summary>
    private readonly IPuloniaWindowService? _windows;

    /// <summary>窗口打开期间定时读取运行信息。</summary>
    private DispatcherTimer? _runTimer;

    /// <summary>计划读取版本；切换账号后，较早读取的结果不再写入。</summary>
    private int _planUsagesVersion;

    /// <summary>指定了所选账号的计划；没有时为空。</summary>
    public ObservableCollection<PuloniaAccountPlanUsage> PlanUsages { get; } = [];

    /// <summary>是否有计划指定了所选账号。</summary>
    public bool HasPlanUsages => PlanUsages.Count > 0;

    /// <summary>窗口打开后开始定时读取运行信息。</summary>
    private void StartRunWatch()
    {
        if (_runOverview is null || _runTimer is not null)
            return;
        _runTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = RunRefreshInterval };
        _runTimer.Tick += OnRunTimerTick;
        _runTimer.Start();
    }

    /// <summary>窗口关闭后停止定时读取。</summary>
    private void StopRunWatch()
    {
        _runTimer?.Stop();
        _runTimer = null;
    }

    /// <summary>定时读取运行信息。</summary>
    private void OnRunTimerTick(object? sender, EventArgs e) => _ = RefreshRunsAsync();

    /// <summary>
    /// 读取每个账号正在做什么和最近一次运行。是否正在运行以账号占用为准：实例崩溃后留下的运行状态不算正在运行。
    /// 读取失败时只在“最近一次运行”中说明，不影响编辑。
    /// </summary>
    internal async Task RefreshRunsAsync()
    {
        IReadOnlyList<PuloniaTaskRunView> runs = [];
        string? failure = null;
        try
        {
            if (_runOverview is not null)
                runs = (await _runOverview.ListAsync()).Runs;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = "读取执行记录失败：" + ex.Message;
        }
        foreach (var item in Accounts)
        {
            // 新增尚未保存的账号没有占用文件和运行记录
            if (item.Saved is null)
            {
                item.LastRunText = "";
                continue;
            }
            item.RunningText = _accounts.GetAccountOccupant(item.Id) is { } occupant
                ? DescribeRunning(occupant, runs.FirstOrDefault(run => run.RunId == occupant.RunId))
                : "";
            var last = runs.Where(run => run.AccountId == item.Id).MaxBy(run => run.SubmittedAt);
            item.LastRunSummary = last is null
                ? ""
                : $"{PuloniaTaskHistoryText.ShortTime(last.FinishedAt ?? last.StartedAt ?? last.SubmittedAt)} · {last.PlanName}";
            item.LastRunText = failure ?? (last is null ? "还没有运行记录。" : DescribeRun(last));
        }
    }

    /// <summary>重新读取指定了所选账号的计划；新增尚未保存的账号没有。读取失败时不显示，不影响编辑。</summary>
    internal async Task RefreshPlanUsagesAsync()
    {
        var version = ++_planUsagesVersion;
        IReadOnlyList<PuloniaAccountPlanUsage> usages = [];
        try
        {
            if (SelectedAccount is { Saved: not null } account)
                usages = await _accounts.ListPlansTriggeredForAccountAsync(account.Id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        if (version != _planUsagesVersion)
            return;
        PlanUsages.Clear();
        foreach (var usage in usages)
            PlanUsages.Add(usage);
        OnPropertyChanged(nameof(HasPlanUsages));
    }

    /// <summary>账号正在做什么，例如“正在网页版云原神做 每日一条龙”；“测试切换”等没有运行的占用只说明在哪里使用。</summary>
    /// <param name="occupant">账号占用者</param>
    /// <param name="run">占用账号的运行；没有运行或读不出时为 null</param>
    private static string DescribeRunning(PuloniaLockOwner occupant, PuloniaTaskRunView? run)
    {
        var instance = string.IsNullOrEmpty(occupant.InstanceKey) ? "另一处" : PuloniaInstanceKey.Describe(occupant.InstanceKey);
        return run is null ? $"正在{instance}使用" : $"正在{instance}做 {run.PlanName}";
    }

    /// <summary>运行的一行说明：计划名 · 状态 · 时间 · 执行实例。</summary>
    /// <param name="run">运行</param>
    private static string DescribeRun(PuloniaTaskRunView run)
        => string.Join(" · ", run.PlanName, PuloniaTaskHistoryText.Status(run.Status),
            PuloniaTaskHistoryText.Time(run.FinishedAt ?? run.StartedAt ?? run.SubmittedAt), PuloniaInstanceKey.Describe(run.Instance));

    /// <summary>
    /// 在主窗口打开指定了该账号的计划：普通计划打开任务计划页，一条龙配置打开新一条龙页。
    /// 先记下请求再导航：目标页面正在显示时立即选中，否则加载后选中。
    /// </summary>
    /// <param name="usage">要打开的计划</param>
    [RelayCommand]
    private void OpenPlan(PuloniaAccountPlanUsage? usage)
    {
        if (usage is null || _navigation is null)
            return;
        _session.RequestOpenPlan(usage.PlanId);
        _navigation.Navigate(usage.Purpose == PuloniaTaskPlanPurpose.OneDragon ? typeof(PuloniaOneDragonPage) : typeof(PuloniaTaskPlanPage));
        _windows?.ActivateMainWindow();
    }
}
