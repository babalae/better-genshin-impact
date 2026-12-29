using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Games;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 执行记录窗口和任务计划页“执行记录”页签共用的视图模型，维护记录列表、详情选择与从指定任务重新执行。
/// 任务计划页使用单例并固定为当前计划；窗口每次打开新建实例，可以按计划筛选。
/// 列表显示所有实例的运行（统筹设计 6.5）：本实例的运行实时更新，其他实例的运行与共享历史在视图可见时每 5 秒比较一次修改标记，有变化才重新读取。
/// </summary>
public partial class PuloniaTaskHistoryViewModel : ViewModel, IDisposable
{
    /// <summary>
    /// 视图可见时比较其他实例运行状态与共享历史修改标记的间隔。
    /// </summary>
    private static readonly TimeSpan ChangeCheckInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 历史、队列与当前状态的统一服务。
    /// </summary>
    private readonly IPuloniaTaskService _taskService;

    /// <summary>
    /// 跨实例运行视图：合并本实例内存中的运行、其他实例运行状态中的未归档运行与共享历史。
    /// </summary>
    private readonly PuloniaRunOverview _overview;

    /// <summary>
    /// 各账号的游戏，用于停止和重新执行；为空时只能操作本进程的运行。
    /// </summary>
    private readonly AccountGameActions? _games;

    /// <summary>
    /// 正在显示本视图模型的视图；视图可能先后加载与卸载，全部卸载后才停止定时比较。
    /// </summary>
    private readonly HashSet<object> _watchers = [];

    /// <summary>
    /// 定时比较修改标记的取消源；没有可见视图时为空。
    /// </summary>
    private CancellationTokenSource? _watchCancellation;

    /// <summary>
    /// 最近一次刷新所依据的修改标记；后台定时比较读取，UI 线程刷新时写入。
    /// </summary>
    private string? _lastChangeStamp;

    /// <summary>
    /// 最近一次刷新显示的读取提示（恢复提示、读不出的其他实例运行状态）；提示消失后据此清除说明。
    /// </summary>
    private string? _lastNotice;

    /// <summary>
    /// 当前加载的全部运行，不随计划过滤丢弃。
    /// </summary>
    private readonly List<PuloniaTaskRunItemViewModel> _allRuns = [];

    /// <summary>
    /// 执行器注册的任务类型显示名称。
    /// </summary>
    private readonly IReadOnlyDictionary<string, string> _typeNames;

    /// <summary>
    /// 读取账号目录以显示运行账号名称。
    /// </summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>
    /// 串行化运行列表刷新，避免多个节点事件同时重建集合。
    /// </summary>
    private readonly SemaphoreSlim _runRefreshGate = new(1, 1);

    /// <summary>
    /// 合并后台事件刷新，避免短时间多次上报堆积 UI 工作；读取期间又收到新事件时再取一次最新状态，不漏掉最终归档通知。
    /// </summary>
    private readonly PuloniaCoalescedRefresh _eventRefresh;

    /// <summary>
    /// 当前选中的进程内运行状态或本地历史。
    /// </summary>
    [ObservableProperty]
    private PuloniaTaskRunItemViewModel? _selectedRun;

    /// <summary>
    /// 运行详情中展开的节点尝试，也是“从这里重新执行”的起点；为空时全部收起。
    /// </summary>
    [ObservableProperty]
    private PuloniaTaskNodeResultViewModel? _selectedRunNodeResult;

    /// <summary>
    /// 选中运行的任务列表，按执行顺序排列；没有选中运行时为空。
    /// </summary>
    public IReadOnlyList<PuloniaTaskNodeResultViewModel>? NodeDetails => SelectedRun?.NodeDetails;

    /// <summary>
    /// 只看这个计划的记录；为空时展示全部计划的记录。任务计划页固定为当前计划，窗口由用户选择。
    /// </summary>
    [ObservableProperty]
    private string? _planFilterId;

    /// <summary>
    /// 是否显示全部账号的记录；否则只显示当前账号的，以及没有识别账号的旧记录。
    /// </summary>
    [ObservableProperty]
    private bool _showAllAccounts;

    /// <summary>
    /// 是否有多个账号；只有一个账号时不需要选择显示哪些账号。
    /// </summary>
    [ObservableProperty]
    private bool _hasMultipleAccounts;

    /// <summary>
    /// 最近一次操作的结果、读取失败或恢复提示；没有需要告知的内容时为空，界面隐藏。
    /// </summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>
    /// 上一次刷新是否失败；刷新恢复后清除失败提示，但不覆盖用户操作的结果说明。
    /// </summary>
    private bool _lastRefreshFailed;

    /// <summary>
    /// 当前队列、活动运行与已经落盘的不可变历史。
    /// </summary>
    public ObservableCollection<PuloniaTaskRunItemViewModel> Runs { get; } = [];

    /// <summary>
    /// 列表为空时的解释，不把计划过滤无结果误显示为历史丢失。
    /// </summary>
    public string EmptyText => PlanFilterId is null
        ? "还没有执行记录\n执行任务计划或一条龙后会显示在这里"
        : "这个计划还没有执行记录";

    /// <summary>
    /// 是否允许选择计划；任务计划页固定为当前计划，不显示筛选，也不重复显示计划名。
    /// </summary>
    public bool CanChoosePlan { get; init; }

    /// <summary>
    /// 记录是否以计划名为标题；固定为一个计划时改用时间作标题。
    /// </summary>
    public bool ShowPlanTitle => CanChoosePlan;

    /// <summary>
    /// 计划筛选的选项：全部计划，加上有执行记录的计划。
    /// </summary>
    public ObservableCollection<PuloniaHistoryPlanOption> PlanOptions { get; } = [];

    /// <summary>
    /// 是否显示计划筛选：只有一个计划有记录、也没有按计划筛选时没有可选的内容，不显示。
    /// </summary>
    public bool ShowPlanFilter => CanChoosePlan && (PlanOptions.Count > 2 || PlanFilterId is not null);

    /// <summary>
    /// 下拉框当前选中的计划。
    /// </summary>
    public PuloniaHistoryPlanOption? SelectedPlanOption
    {
        get => PlanOptions.FirstOrDefault(option => option.PlanId == PlanFilterId);
        set
        {
            // 重建选项时下拉框会先写回 null，不能据此改变筛选
            if (value is not null)
                PlanFilterId = value.PlanId;
        }
    }

    /// <summary>
    /// 记录卡片是否显示执行实例：当前列表中有子实例的运行记录时每条都显示，只有主实例的运行时不显示。
    /// </summary>
    [ObservableProperty]
    private bool _showInstanceBadges;

    /// <summary>
    /// 是否已选择运行。
    /// </summary>
    public bool HasSelectedRun => SelectedRun is not null;

    /// <summary>
    /// 当前选中运行是否可以显式取消。
    /// </summary>
    public bool CanCancelRun => SelectedRun?.CanCancel == true;

    /// <summary>
    /// 是否可以从展开的任务开始一次新运行。
    /// </summary>
    // 快速运行没有保存计划，无法按“计划现在的内容”重新执行，需要回到快速运行页再次运行
    public bool CanRunFromNode => SelectedRun?.IsHistorical == true && SelectedRunNodeResult?.CanStartFrom == true
        && SelectedRun.Run.PlanId != PuloniaId.QuickRunPlanId;

    /// <summary>
    /// 注入统一运行服务。任务计划页使用注入的单例；执行记录窗口另建实例，
    /// 关闭时调用 <see cref="Dispose"/> 解除订阅，不改写单例的计划范围。
    /// </summary>
    /// <param name="taskService">本实例的任务服务</param>
    /// <param name="store">共享的 Pulonia 存储</param>
    /// <param name="runOverview">跨实例运行视图；为空时按主实例建立（测试用）</param>
    /// <param name="games">各账号的游戏，用于停止和重新执行；为空时只能操作本进程的运行（测试用）</param>
    public PuloniaTaskHistoryViewModel(IPuloniaTaskService taskService, PuloniaTaskStore store,
        PuloniaRunOverview? runOverview = null, AccountGameActions? games = null)
    {
        _taskService = taskService;
        _store = store;
        _overview = runOverview ?? new PuloniaRunOverview(taskService, store, PuloniaInstanceKey.Primary);
        _games = games;
        _typeNames = taskService.Definitions.ToDictionary(item => item.TaskType, item => item.DisplayName);
        // 给一批节点结果与本次完成的路线一个合并窗口，不阻塞 UI 线程。
        _eventRefresh = new PuloniaCoalescedRefresh(() => RefreshAsync(), TimeSpan.FromMilliseconds(100));
        _taskService.RunChanged += OnRunChanged;
        // 后台进程的任务和连接变化（来自任意线程）同样合并刷新
        if (_games is not null)
        {
            _games.Changed += OnGamesChanged;
            _games.CurrentAccountChanged += OnCurrentAccountChanged;
        }
    }

    /// <summary>
    /// 解除运行事件订阅并停止定时比较；只用于窗口专属的实例，共享单例随程序存在。
    /// </summary>
    public void Dispose()
    {
        _taskService.RunChanged -= OnRunChanged;
        if (_games is not null)
        {
            _games.Changed -= OnGamesChanged;
            _games.CurrentAccountChanged -= OnCurrentAccountChanged;
        }
        _watchers.Clear();
        StopChangeCheck();
    }

    /// <summary>
    /// 执行记录窗口打开时读取记录，并选中最近一次运行，打开就能看到结果。
    /// </summary>
    [RelayCommand]
    private async Task OpenAsync()
    {
        await RefreshAsync();
        SelectedRun ??= Runs.FirstOrDefault();
    }

    /// <summary>
    /// 执行记录视图加载（页面、页签或窗口可见）时登记，开始每 5 秒比较其他实例运行状态与共享历史的修改标记。
    /// </summary>
    /// <param name="view">加载的视图，用于与卸载配对</param>
    [RelayCommand]
    private void StartWatching(object? view)
    {
        if (view is null || !_watchers.Add(view) || _watchCancellation is not null
            || Application.Current?.Dispatcher is not { } dispatcher)
            return;
        _watchCancellation = new CancellationTokenSource();
        _ = WatchChangesAsync(dispatcher, _watchCancellation.Token);
    }

    /// <summary>
    /// 执行记录视图卸载时注销；全部视图都卸载后停止定时比较，运行事件仍会刷新列表。
    /// </summary>
    /// <param name="view">卸载的视图</param>
    [RelayCommand]
    private void StopWatching(object? view)
    {
        if (view is null || !_watchers.Remove(view) || _watchers.Count > 0)
            return;
        StopChangeCheck();
    }

    /// <summary>
    /// 停止定时比较。
    /// </summary>
    private void StopChangeCheck()
    {
        if (_watchCancellation is not { } cancellation)
            return;
        _watchCancellation = null;
        cancellation.Cancel();
        cancellation.Dispose();
    }

    /// <summary>
    /// 视图可见期间先比较一次，之后每 5 秒比较一次修改标记（只读取文件与目录元数据），与上次刷新不同才在 UI 线程刷新。
    /// </summary>
    /// <param name="dispatcher">UI 调度器</param>
    /// <param name="ct">视图全部卸载时取消</param>
    private async Task WatchChangesAsync(Dispatcher dispatcher, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(ChangeCheckInterval);
        try
        {
            do
            {
                // 1. 在后台线程比较标记；目录暂时不可访问时等下一次
                string stamp;
                try
                {
                    stamp = await Task.Run(() => _overview.GetChangeStamp(), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (stamp == Volatile.Read(ref _lastChangeStamp))
                    continue;

                // 2. 有变化才刷新；刷新记下新的标记
                if (dispatcher.HasShutdownStarted)
                    return;
                await dispatcher.InvokeAsync(() => RefreshAsync(), DispatcherPriority.Background, ct).Task.Unwrap()
                    .ConfigureAwait(false);
            } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || dispatcher.HasShutdownStarted)
        {
            // 视图卸载或程序退出，正常结束。
        }
        catch (Exception ex)
        {
            // 比较失败不得成为未处理异常；下次视图加载会重新开始。
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// 显式取消选中运行，不等待执行器退出，最终状态随后更新。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCancelRun))]
    private async Task CancelRunAsync()
    {
        var selected = SelectedRun;
        if (selected is null)
            return;
        try
        {
            StatusMessage = "正在停止，等待当前任务退出……";
            if (_games is not null)
            {
                await _games.CancelRunAsync(selected.RunId);
                await RefreshAsync(selected.RunId);
                return;
            }
            await _taskService.CancelAsync(selected.RunId);
            await RefreshAsync(selected.RunId);
            StatusMessage = "已停止。";
        }
        catch (Exception ex)
        {
            await ShowOperationErrorAsync("停止失败：", ex);
        }
    }

    /// <summary>
    /// 用计划的当前内容从展开的任务开始一次新运行，之前的任务记为跳过；执行范围与原运行相同，为原来的账号运行。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunFromNode))]
    private async Task RunFromNodeAsync()
    {
        var selected = SelectedRun;
        var node = SelectedRunNodeResult;
        if (selected is null || node is null)
            return;
        // 起点之后已经成功的任务也会重复执行，始终需要确认；结果不确定时提示先到游戏中核对
        var result = await ThemedMessageBox.ShowAsync(
            string.Format(I18nService.Instance.Translate("将按“{0}”现在的内容，从“{1}”开始执行，它和之后的任务都会再执行一次。"), selected.PlanName, node.TaskName)
            + (selected.NeedsVerification ? I18nService.Instance.Translate("\n这次运行有结果无法确认的任务，请先在游戏中核对。") : "")
            + I18nService.Instance.Translate("\n是否继续？"), I18nService.Instance.Translate("从这里重新执行"), MessageBoxButton.YesNo,
            ThemedMessageBox.MessageBoxIcon.Warning, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
            return;
        try
        {
            var request = new PuloniaTaskRequest
            {
                PlanId = selected.Run.PlanId,
                TargetTaskId = selected.Run.TargetTaskId,
                StartTaskAddress = node.TaskAddress,
                Source = "ui"
            };
            var runId = _games is null
                ? await _taskService.EnqueueAsync(request)
                : await _games.StartRunAsync([selected.Run.AccountId ?? _games.CurrentAccountId], selected.PlanName, request);
            // 用户取消，或失败原因已经提示过
            if (runId is null)
                return;
            await RevealRunAsync(runId);
            StatusMessage = $"已提交“{selected.PlanName}”，从“{node.TaskName}”开始。";
        }
        catch (Exception ex)
        {
            await ShowOperationErrorAsync("重新执行失败：", ex);
        }
    }

    /// <summary>
    /// 点击任务行：展开它，已经展开时收起。
    /// </summary>
    /// <param name="node">被点击的任务。</param>
    [RelayCommand]
    private void ToggleNode(PuloniaTaskNodeResultViewModel? node)
        => SelectedRunNodeResult = ReferenceEquals(node, SelectedRunNodeResult) ? null : node;

    /// <summary>
    /// 在资源管理器中定位选中运行的记录文件；完整的原始数据都在文件中，反馈问题时可以附上。
    /// </summary>
    [RelayCommand]
    private async Task OpenRecordFileAsync()
    {
        if (SelectedRun is not { IsHistorical: true } selected)
            return;
        try
        {
            var path = _store.GetHistoryPath(selected.Run.PlanId, selected.RunId);
            if (!File.Exists(path))
                throw new FileNotFoundException("记录文件已被移动或删除。");
            Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
        }
        catch (Exception ex)
        {
            await ShowOperationErrorAsync("无法打开记录文件：", ex);
        }
    }

    /// <summary>
    /// 用户主动提交时显示新运行，立即定位到该运行的最新状态。
    /// </summary>
    public async Task RevealRunAsync(string runId)
    {
        await RefreshAsync(runId);
        // 为其他账号开始的，只看当前账号时找不到
        if (SelectedRun is null && _allRuns.Any(item => item.RunId == runId))
        {
            ShowAllAccounts = true;
            ApplyPlanFilter(runId);
        }
    }

    /// <summary>
    /// 按“只看当前账号”的设置，是否显示这次运行。
    /// </summary>
    private bool IsAccountShown(PuloniaTaskRunView run)
        => ShowAllAccounts || !HasMultipleAccounts || _games is null || run.AccountId is null || run.AccountId == _games.CurrentAccountId;

    /// <summary>
    /// 改变显示哪些账号后重新筛选。
    /// </summary>
    partial void OnShowAllAccountsChanged(bool value) => ApplyPlanFilter();

    /// <summary>
    /// 换账号后显示新账号的记录；事件可能来自任意线程。
    /// </summary>
    private void OnCurrentAccountChanged(object? sender, EventArgs e) => _eventRefresh.Request();

    /// <summary>
    /// 读取账号 ID → 名称；账号目录读不出时返回空表，执行记录改为显示账号 ID，不影响列表刷新。
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> LoadAccountNamesAsync()
    {
        try
        {
            var accounts = await _store.LoadAccountSettingsAsync();
            return accounts.Accounts.ToDictionary(account => account.Id, account => account.Name, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return new Dictionary<string, string>();
        }
    }

    /// <summary>
    /// 刷新运行列表并优先选中指定运行，后台事件不抢占用户正在查看的记录。
    /// 列表合并所有实例的运行：本实例内存中的运行、其他实例运行状态中的未归档运行与共享历史，同一运行以历史为准。
    /// </summary>
    public async Task RefreshAsync(string? preferredRunId = null)
    {
        await _runRefreshGate.WaitAsync();
        try
        {
            var overview = await _overview.ListAsync();
            var accountNames = await LoadAccountNamesAsync();
            // 已归档历史不会改变，复用条目避免每个实时事件重建旧快照和滚动内容。
            var archived = _allRuns.Where(item => item.IsHistorical).ToDictionary(item => item.Run.RunId);
            HasMultipleAccounts = accountNames.Count > 1;
            _allRuns.Clear();
            foreach (var run in overview.Runs)
                _allRuns.Add(run.IsHistorical && archived.TryGetValue(run.RunId, out var cached)
                    ? cached : new PuloniaTaskRunItemViewModel(run, _typeNames, accountNames, CanStop(run)));
            Volatile.Write(ref _lastChangeStamp, overview.ChangeStamp);
            ApplyPlanFilter(preferredRunId);
            // 成功刷新只在有恢复提示、读不出的其他实例运行状态，或需要清除上次失败与已消失的提示时改写说明，保留用户操作的结果
            var notice = string.Join("\n", new[] { _taskService.RecoveryNotice, DescribeStateFailures(overview.StateFailures) }
                .OfType<string>());
            if (notice.Length > 0)
                StatusMessage = notice;
            else if (_lastRefreshFailed || (_lastNotice is not null && StatusMessage == _lastNotice))
                StatusMessage = string.Empty;
            _lastNotice = notice.Length > 0 ? notice : null;
            _lastRefreshFailed = false;
        }
        catch (Exception ex)
        {
            StatusMessage = "刷新执行记录失败：" + ex.Message;
            _lastRefreshFailed = true;
        }
        finally
        {
            _runRefreshGate.Release();
        }
    }

    /// <summary>
    /// 服务状态变化时把刷新安排到 WPF UI 线程。
    /// </summary>
    private void OnRunChanged(object? sender, PuloniaTaskRunChangedEventArgs e) => _eventRefresh.Request();

    /// <summary>
    /// 有账号的游戏状态变化时同样合并刷新；事件可能来自任意线程。
    /// </summary>
    private void OnGamesChanged() => _eventRefresh.Request();

    /// <summary>
    /// 能否停止一次运行：还没有结束。
    /// </summary>
    /// <param name="run">运行视图</param>
    private bool CanStop(PuloniaTaskRunView run)
        => _games is null ? run.Instance == _overview.CurrentInstanceKey : _games.FindOwner(run.RunId) is not null;

    /// <summary>
    /// 读不出的其他实例运行状态的说明；全部可读时为空。
    /// </summary>
    /// <param name="failures">读不出的运行状态文件</param>
    private static string? DescribeStateFailures(IReadOnlyList<PuloniaTaskFileLoadFailure> failures)
        => failures.Count == 0
            ? null
            : $"有 {failures.Count} 处的运行状态无法读取，已跳过那里排队和运行中的记录（文件未改动）："
              + string.Join("；", failures.Select(failure =>
                  PuloniaInstanceKey.DescribeDirectory(Path.GetFileName(Path.GetDirectoryName(failure.Path)) ?? "") + "：" + failure.Message));

    /// <summary>
    /// 在 UI 线程按计划范围同步列表，并按运行、节点地址、尝试次数恢复选择。
    /// </summary>
    private void ApplyPlanFilter(string? preferredRunId = null)
    {
        var previousRunId = SelectedRun?.RunId;
        var selectedRunId = preferredRunId ?? previousRunId;
        var selectedAddress = SelectedRunNodeResult?.TaskAddress;
        var selectedAttempt = SelectedRunNodeResult?.Attempt;
        RefreshPlanOptions();
        var filtered = _allRuns.Where(item => (PlanFilterId is null || item.Run.PlanId == PlanFilterId) && IsAccountShown(item.Run)).ToArray();
        // 同步差异而非清空列表，保持选中历史条目和虚拟化列表的滚动位置。
        for (var index = 0; index < filtered.Length; index++)
        {
            if (index < Runs.Count && ReferenceEquals(Runs[index], filtered[index]))
                continue;
            var oldIndex = Runs.IndexOf(filtered[index]);
            if (oldIndex >= 0)
                Runs.Move(oldIndex, index);
            else
                Runs.Insert(index, filtered[index]);
        }
        while (Runs.Count > filtered.Length)
            Runs.RemoveAt(Runs.Count - 1);
        // 有子实例的运行记录时每条都标明执行实例；只有主实例的运行时不显示
        ShowInstanceBadges = filtered.Any(item => item.Run.Instance != PuloniaInstanceKey.Primary);
        // 未选中也是有效状态；后台刷新和计划切换不得强制选回第一条历史。
        // 只有显式提交指定请求，或保留用户正在查看的请求时才恢复选择。
        SelectedRun = selectedRunId is { } runId
            ? Runs.FirstOrDefault(item => item.RunId == runId)
            : null;
        // 仍是同一次运行时保留用户展开的任务；用户已全部收起时也保持收起
        if (SelectedRun is { } current && current.RunId == previousRunId)
            SelectedRunNodeResult = current.NodeDetails.FirstOrDefault(item =>
                item.TaskAddress == selectedAddress && item.Attempt == selectedAttempt);
        OnPropertyChanged(nameof(EmptyText));
    }

    /// <summary>
    /// 按已读取的记录重建计划筛选的选项，内容不变时不改动，避免下拉框闪动；计划名取最近一次运行时的名称，
    /// 计划已删除时仍可查看它的记录。
    /// </summary>
    private void RefreshPlanOptions()
    {
        if (!CanChoosePlan)
            return;
        var options = _allRuns.GroupBy(item => item.Run.PlanId, StringComparer.Ordinal)
            // 快速运行的每次运行名称不同（秘境、材料等），筛选时合并为一项
            .Select(group => new PuloniaHistoryPlanOption(group.Key,
                group.Key == PuloniaId.QuickRunPlanId ? "快速运行" : group.First().PlanName))
            .Prepend(new PuloniaHistoryPlanOption(null, "全部计划")).ToList();
        // 指定的计划还没有记录时也要有对应选项，用户才能看出正在筛选并改回全部
        if (PlanFilterId is { } planId && options.All(option => option.PlanId != planId))
            options.Add(new PuloniaHistoryPlanOption(planId, "当前计划（没有记录）"));
        // 已有的选项不移除：用户正在下拉框中切换时改动选项会打断选择
        options.AddRange(PlanOptions.Where(existing => options.All(option => option.PlanId != existing.PlanId)).ToArray());
        if (!PlanOptions.SequenceEqual(options))
        {
            PlanOptions.Clear();
            foreach (var option in options)
                PlanOptions.Add(option);
        }
        OnPropertyChanged(nameof(SelectedPlanOption));
        OnPropertyChanged(nameof(ShowPlanFilter));
    }

    /// <summary>
    /// 使用主题对话框报告操作失败，不影响后台任务执行。
    /// </summary>
    private async Task ShowOperationErrorAsync(string prefix, Exception ex)
    {
        StatusMessage = prefix + ex.Message;
        await ThemedMessageBox.ErrorAsync(StatusMessage, I18nService.Instance.Translate("执行记录操作失败"));
    }

    /// <summary>
    /// 选中运行变化后刷新取消命令。
    /// </summary>
    partial void OnSelectedRunChanged(PuloniaTaskRunItemViewModel? value)
    {
        // 先换成新的任务列表再设置展开项：列表控件收到不在列表中的选中项时会清空选择
        SelectedRunNodeResult = null;
        OnPropertyChanged(nameof(NodeDetails));
        // 默认展开最近一个失败或需要核对的任务，打开记录即可看到问题所在；没有问题时全部收起
        SelectedRunNodeResult = value?.NodeDetails.LastOrDefault(item =>
            item.StatusCategory is PuloniaTaskRunStatusCategory.Failed or PuloniaTaskRunStatusCategory.Attention);
        OnPropertyChanged(nameof(HasSelectedRun));
        OnPropertyChanged(nameof(CanCancelRun));
        OnPropertyChanged(nameof(CanRunFromNode));
        CancelRunCommand.NotifyCanExecuteChanged();
        RunFromNodeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 节点结果选择变化后刷新“从这里重新执行”命令。
    /// </summary>
    partial void OnSelectedRunNodeResultChanged(PuloniaTaskNodeResultViewModel? value)
    {
        OnPropertyChanged(nameof(CanRunFromNode));
        RunFromNodeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 计划范围变化立即同步列表；窗口中切换计划后选中最近一次运行，不留空白详情。
    /// </summary>
    partial void OnPlanFilterIdChanged(string? value)
    {
        ApplyPlanFilter();
        if (CanChoosePlan)
            SelectedRun ??= Runs.FirstOrDefault();
    }

    /// <summary>
    /// 说明文字变化后同步其显隐。
    /// </summary>
    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatusMessage));

    /// <summary>
    /// 是否有需要显示的操作结果或错误说明。
    /// </summary>
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
}
