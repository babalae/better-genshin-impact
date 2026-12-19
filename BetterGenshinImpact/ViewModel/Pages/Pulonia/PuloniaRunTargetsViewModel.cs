using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Remote;
using BetterGenshinImpact.Service.Instance;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 任务计划页与新一条龙页共用的“运行于”：只在主实例且有在线子实例时显示，选项为主实例加各在线子实例，只选择在哪里运行。
/// 计划指定账户时只能单选，没有指定账户时可多选；默认选中主实例。
/// 提交时每个选中实例各提交一次：主实例本地入队，子实例经一步下发（共用一次保存后的修订号）。子实例不显示本组件，运行提交到本实例。
/// </summary>
public sealed partial class PuloniaRunTargetsViewModel : ObservableObject
{
    /// <summary>编辑会话：运行提交。</summary>
    private readonly PuloniaPlanEditingSession _session;

    /// <summary>主实例的多实例服务，用于订阅子实例上线下线；子实例或测试中为空。</summary>
    private readonly InstanceService? _instances;

    /// <summary>列出在线子实例；只有主实例能下发，子实例与测试直接构造时为空。</summary>
    private readonly Func<IReadOnlyList<InstanceEndpoint>>? _listChildren;

    /// <summary>把来自管道后台线程的子实例上下线事件合并到 UI 线程刷新。</summary>
    private readonly PuloniaCoalescedRefresh _refresh;

    /// <summary>当前显示的计划 ID；换计划后恢复默认选择。</summary>
    private string? _planId;

    /// <summary>当前计划的运行账户设置：为空表示为游戏里登录的账户执行（可多选），否则为指定账户（只能单选）。</summary>
    private string? _planAccountId;

    /// <summary>计划指定账户的名称，用于云原神不能切换账户的说明；没有指定账户时为空。</summary>
    private string? _planAccountName;

    /// <summary>正在由本类批量设置选择，选项的变化回调不计为用户操作。</summary>
    private bool _isApplyingSelection;

    /// <summary>页面是否可见并已订阅变化。</summary>
    private bool _isActive;

    /// <summary>选项：本实例在首位，其后是在线子实例。</summary>
    public ObservableCollection<PuloniaRunTargetOptionViewModel> Options { get; } = [];

    /// <summary>弹出层是否展开。</summary>
    [ObservableProperty] private bool _isOpen;

    /// <summary>是否显示“运行于”：主实例且有在线子实例。</summary>
    [ObservableProperty] private bool _isChoiceVisible;

    /// <summary>
    /// 需要就地说明的情况：没有选择实例，或计划指定了账户而选中的是不能切换账户的云原神；没有时为空。
    /// </summary>
    public string Message
    {
        get
        {
            var selected = Options.Where(option => option.IsSelected).ToArray();
            if (selected.Length == 0)
                return "请至少选择一个实例。";
            return _planAccountId is not null && selected.Any(option =>
                option.InstanceKey.StartsWith(PuloniaInstanceKey.WebViewPrefix, StringComparison.Ordinal))
                ? $"云原神不能切换账户，需要那里已经登录着“{_planAccountName ?? "指定的账户"}”。"
                : string.Empty;
        }
    }

    /// <summary>是否有需要显示的说明。</summary>
    public bool HasMessage => Message.Length > 0;

    /// <summary>是否允许多选：计划没有指定账户时可选多个实例，指定账户时只能选一个。</summary>
    public bool IsMultiSelect => _planAccountId is null;

    /// <summary>弹出层顶部的说明，随计划的运行账户设置变化。</summary>
    public string HintText => IsMultiSelect
        ? "可以选择多个实例，每个实例各运行一次，为那里游戏里登录的账户执行。"
        : "计划指定了运行账户：同一账户不能同时在多个实例运行，只能选一个实例。";

    /// <summary>收起时按钮上的摘要，例如“运行于：主实例、云原神 · A”。</summary>
    public string SummaryText => Options.Where(option => option.IsSelected).Select(option => option.InstanceName).ToArray()
        is { Length: > 0 } names
        ? "运行于：" + string.Join("、", names)
        : "运行于：请选择实例";

    /// <summary>
    /// 由页面建立：主实例时列出在线子实例并订阅上下线，子实例时只提交到本实例。
    /// </summary>
    /// <param name="session">编辑会话</param>
    /// <param name="instances">多实例服务；为空时只提交到本实例</param>
    public PuloniaRunTargetsViewModel(PuloniaPlanEditingSession session, InstanceService? instances)
        : this(session, CreateChildSource(instances))
    {
        _instances = instances is { Context.IsRoot: true } ? instances : null;
    }

    /// <summary>
    /// 以指定的在线子实例来源建立；测试用它提供子实例端点。
    /// </summary>
    /// <param name="session">编辑会话</param>
    /// <param name="listChildren">列出在线子实例；为空表示不是主实例，只提交到本实例</param>
    internal PuloniaRunTargetsViewModel(PuloniaPlanEditingSession session, Func<IReadOnlyList<InstanceEndpoint>>? listChildren)
    {
        _session = session;
        _listChildren = listChildren;
        _refresh = new PuloniaCoalescedRefresh(() =>
        {
            Refresh();
            return Task.CompletedTask;
        });
        // 首次读取前只有本实例一项并选中：组件隐藏时运行提交到本实例
        Options.Add(CreateOption(LocalKey, PuloniaInstanceKey.Describe(LocalKey), null));
        SelectLocal();
    }

    /// <summary>本实例的实例键。</summary>
    private string LocalKey => _session.AccountService.CurrentInstanceKey;

    /// <summary>主实例列出在线子实例；子实例或没有多实例服务时为空。</summary>
    /// <param name="instances">多实例服务</param>
    private static Func<IReadOnlyList<InstanceEndpoint>>? CreateChildSource(InstanceService? instances)
        => instances is { Context.IsRoot: true } ? () => instances.GetConnectedChildInstances() : null;

    /// <summary>页面进入时调用：订阅子实例上下线并重读一次。</summary>
    public void Activate()
    {
        if (!_isActive)
        {
            _isActive = true;
            if (_instances is not null)
                _instances.ConnectedInstancesChanged += OnConnectedInstancesChanged;
        }
        Refresh();
    }

    /// <summary>页面离开时调用：解除订阅并收起弹出层，保留当前选择。</summary>
    public void Deactivate()
    {
        IsOpen = false;
        if (!_isActive)
            return;
        _isActive = false;
        if (_instances is not null)
            _instances.ConnectedInstancesChanged -= OnConnectedInstancesChanged;
    }

    /// <summary>
    /// 页面显示的计划或其运行账户设置变化时调用：切换单选或多选，并恢复默认选择。
    /// </summary>
    /// <param name="planId">当前计划 ID；没有计划时为空</param>
    /// <param name="planAccountId">计划的运行账户设置；为空表示为游戏里登录的账户执行</param>
    /// <param name="accounts">页面最近读取的账户目录，用于显示指定账户的名称</param>
    public void SetPlan(string? planId, string? planAccountId, IEnumerable<PuloniaGenshinAccountProfile> accounts)
    {
        _planAccountName = accounts.FirstOrDefault(account => account.Id == planAccountId)?.Name;
        if (planId != _planId || planAccountId != _planAccountId)
        {
            _planId = planId;
            _planAccountId = planAccountId;
            foreach (var option in Options)
                option.IsMultiSelect = IsMultiSelect;
            SelectLocal();
            OnPropertyChanged(nameof(IsMultiSelect));
            OnPropertyChanged(nameof(HintText));
        }
        NotifySelectionChanged();
    }

    /// <summary>
    /// 重读在线子实例并更新选项：实例集合变化时重建，按实例键保留选择；选中的实例都已下线时恢复默认选择。
    /// </summary>
    public void Refresh()
    {
        // 1. 本实例加在线子实例；只有主实例能列出并下发到子实例，无法识别实例键的子实例不能运行计划
        var rows = new List<(string Key, string Name, InstanceEndpoint? Endpoint)>
            { (LocalKey, PuloniaInstanceKey.Describe(LocalKey), null) };
        foreach (var endpoint in _listChildren?.Invoke() ?? [])
        {
            if (endpoint.InstanceType == BetterGiInstanceType.Primary
                || PuloniaRunDispatcher.TryGetInstanceKey(endpoint) is not { } key
                || rows.Any(row => row.Key == key))
                continue;
            rows.Add((key, PuloniaRunDispatcher.Describe(endpoint), endpoint));
        }

        // 2. 实例集合没有变化时不重建，避免弹出层闪动
        if (!Options.Select(option => option.Identity)
                .SequenceEqual(rows.Select(row => PuloniaRunTargetOptionViewModel.CreateIdentity(row.Key, row.Endpoint))))
        {
            var selectedKeys = Options.Where(option => option.IsSelected).Select(option => option.InstanceKey)
                .ToHashSet(StringComparer.Ordinal);
            Options.Clear();
            foreach (var row in rows)
                Options.Add(CreateOption(row.Key, row.Name, row.Endpoint));
            SetSelection(option => selectedKeys.Contains(option.InstanceKey));
            if (Options.All(option => !option.IsSelected))
                SelectLocal();
        }

        // 3. 只有本实例时隐藏
        IsChoiceVisible = _listChildren is not null && Options.Count > 1;
        NotifySelectionChanged();
    }

    /// <summary>
    /// 按选择逐个实例提交一次运行：交给编辑会话保存一次计划并逐个提交，结果按实例汇总。
    /// 组件隐藏时只提交到本实例；没有选择实例时展开弹出层提示，不提交。
    /// 账户是否可用、是否正在别处运行，都在各实例的运行开始时判断。
    /// </summary>
    /// <param name="document">要运行的计划</param>
    /// <returns>每个实例的提交结果；未提交时为空</returns>
    public async Task<IReadOnlyList<PuloniaRunSubmitResult>> SubmitAsync(PuloniaTaskPlanDocumentViewModel document)
    {
        var targets = GetTargets(document);
        if (targets.Count == 0)
        {
            IsOpen = true;
            return [];
        }
        return await _session.RunPlanOnTargetsAsync(document, targets.Select(target => target.Endpoint).ToArray());
    }

    /// <summary>
    /// 保存计划后从指定任务开始在本实例运行一次；节点地址只按本实例准备的快照解析，不下发到子实例。
    /// </summary>
    /// <param name="document">要运行的计划</param>
    /// <param name="startTaskAddress">起始任务的节点地址</param>
    /// <returns>本实例的提交结果；未提交时为空</returns>
    public Task<IReadOnlyList<PuloniaRunSubmitResult>> SubmitFromTaskAsync(PuloniaTaskPlanDocumentViewModel document,
        string startTaskAddress)
        => _session.RunPlanOnTargetsAsync(document, [null], startTaskAddress);

    /// <summary>
    /// 本次提交的目标实例：组件隐藏，或不是当前显示的计划（例如从计划卡片直接运行）时为本实例；否则为选中的实例。
    /// </summary>
    /// <param name="document">要运行的计划</param>
    internal IReadOnlyList<PuloniaRunTargetOptionViewModel> GetTargets(PuloniaTaskPlanDocumentViewModel document)
        => Options.Where(option => IsChoiceVisible && document.Id == _planId ? option.IsSelected : option.IsLocal).ToArray();

    /// <summary>展开弹出层。</summary>
    [RelayCommand]
    private void Open() => IsOpen = true;

    /// <summary>建立选项，选择变化回到本类处理。</summary>
    /// <param name="instanceKey">实例键</param>
    /// <param name="instanceName">实例显示名</param>
    /// <param name="endpoint">在线子实例端点；本实例为 null</param>
    private PuloniaRunTargetOptionViewModel CreateOption(string instanceKey, string instanceName, InstanceEndpoint? endpoint)
        => new(instanceKey, instanceName, endpoint, OnOptionSelectionChanged) { IsMultiSelect = IsMultiSelect };

    /// <summary>恢复默认选择：只选本实例。</summary>
    private void SelectLocal() => SetSelection(option => option.IsLocal);

    /// <summary>批量设置选择；期间的选项回调不计为用户操作。</summary>
    /// <param name="isSelected">每个选项是否选中</param>
    private void SetSelection(Func<PuloniaRunTargetOptionViewModel, bool> isSelected)
    {
        _isApplyingSelection = true;
        try
        {
            foreach (var option in Options)
                option.IsSelected = isSelected(option);
        }
        finally
        {
            _isApplyingSelection = false;
        }
    }

    /// <summary>用户勾选或取消一个实例：指定账户的计划只能选一个，选中一个即取消其他。</summary>
    /// <param name="option">变化的选项</param>
    private void OnOptionSelectionChanged(PuloniaRunTargetOptionViewModel option)
    {
        if (_isApplyingSelection)
            return;
        if (!IsMultiSelect && option.IsSelected)
            SetSelection(other => ReferenceEquals(other, option));
        NotifySelectionChanged();
    }

    /// <summary>选择或计划变化后更新摘要与说明。</summary>
    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    /// <summary>子实例上线或下线后刷新；事件来自管道后台线程，刷新合并到 UI 线程。</summary>
    private void OnConnectedInstancesChanged(object? sender, EventArgs e) => _refresh.Request();
}
