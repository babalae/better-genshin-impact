using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// CD 总览中的一个筛选选项。
/// </summary>
/// <param name="Key">选项值；为空表示不筛选。</param>
/// <param name="Label">显示文字。</param>
public sealed record PuloniaCooldownFilterOption(string? Key, string Label);

/// <summary>
/// “管理账号”窗口的“路线 CD”页签：按计划、状态与关键词查看所选账号的完成记录，按材料分组，可清除选中或筛选出的记录。
/// 完成记录由编辑会话读取，变化后自动刷新。
/// </summary>
public partial class PuloniaRouteCooldownOverviewViewModel : ObservableObject, IDisposable
{
    /// <summary>只看本次会跳过的记录（CD 中与已完成）。</summary>
    private const string SkippedState = "skipped";

    /// <summary>编辑会话：各账号的完成记录、计划路线范围与清除入口。</summary>
    private readonly PuloniaPlanEditingSession _session;

    /// <summary>所选账号的全部完成记录，筛选不丢弃。</summary>
    private List<PuloniaRouteCooldownEntryViewModel> _all = [];

    /// <summary>外部指定的计划筛选，在计划选项建立后应用。</summary>
    private string? _requestedPlanId;

    /// <summary>正在重建选项，期间的选择变化不触发筛选。</summary>
    private bool _isRebuilding;

    /// <summary>当前查看的账号 ID；尚未选中账号时为空，列表为空。</summary>
    private string? _accountId;

    /// <summary>当前显示的记录；每次筛选替换为新列表，视图按材料分组。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private IReadOnlyList<PuloniaRouteCooldownEntryViewModel> _entries = [];

    /// <summary>计划筛选选项：全部计划与会话中的计划。</summary>
    public ObservableCollection<PuloniaCooldownFilterOption> PlanOptions { get; } = [];

    /// <summary>状态筛选选项。</summary>
    public IReadOnlyList<PuloniaCooldownFilterOption> StateOptions { get; } =
        [new(SkippedState, "CD 中与已完成"), new(null, "全部记录")];

    /// <summary>当前计划筛选。</summary>
    [ObservableProperty] private PuloniaCooldownFilterOption? _selectedPlan;

    /// <summary>当前状态筛选。</summary>
    [ObservableProperty] private PuloniaCooldownFilterOption _selectedState;

    /// <summary>按路线名、目录或材料搜索。</summary>
    [ObservableProperty] private string _searchText = string.Empty;

    /// <summary>当前列表为空。</summary>
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>空列表的说明。</summary>
    public string EmptyText => _accountId is null
        ? "请先选择账号。"
        : _all.Count == 0
            ? "还没有路线 CD 记录，地图追踪路线完整执行成功后会显示在这里。"
            : "没有符合筛选条件的记录。";

    /// <summary>建立总览并订阅账号进度变化。</summary>
    /// <param name="session">编辑会话。</param>
    public PuloniaRouteCooldownOverviewViewModel(PuloniaPlanEditingSession session)
    {
        _session = session;
        _selectedState = StateOptions[0];
        _session.EnsureCooldownSubscription();
        _session.CooldownsChanged += OnCooldownsChanged;
        Rebuild();
    }

    /// <summary>解除订阅；“管理账号”窗口的实例随程序存在，单独创建的临时实例用完后调用。</summary>
    public void Dispose() => _session.CooldownsChanged -= OnCooldownsChanged;

    /// <summary>
    /// 页签显示时重新读取完成记录（按修改时间比较）；“管理账号”窗口可能先于任务计划页打开，先完成会话的首次加载以列出计划选项。
    /// </summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        await _session.InitializeAsync();
        await _session.ReloadCooldownsAsync();
    }

    /// <summary>
    /// 切换查看的账号，计划、状态与关键词筛选不变；“管理账号”窗口切换所选账号时调用。
    /// </summary>
    /// <param name="accountId">账号 ID；为空表示尚未选中账号，列表为空。</param>
    public void SetAccount(string? accountId)
    {
        if (_accountId == accountId) return;
        _accountId = accountId;
        Rebuild();
    }

    /// <summary>按计划筛选；为空表示全部计划。计划选项尚未建立时，在下次重建时应用。</summary>
    /// <param name="planId">计划 ID。</param>
    public void SetPlanFilter(string? planId)
    {
        _requestedPlanId = planId;
        if (PlanOptions.FirstOrDefault(option => option.Key == planId) is not { } option)
            return;
        _requestedPlanId = null;
        SelectedPlan = option;
    }

    /// <summary>清除列表中选中的记录。</summary>
    /// <param name="selected">列表的选中项。</param>
    [RelayCommand]
    private async Task ClearSelectedAsync(IList? selected)
    {
        var keys = selected?.OfType<PuloniaRouteCooldownEntryViewModel>().Select(entry => entry.Key).Distinct().ToArray() ?? [];
        if (keys.Length == 0) return;
        await _session.ClearCooldownRecordsAsync(keys, "选中路线");
    }

    /// <summary>清除当前筛选出的全部记录；可先按计划或材料筛选，实现按计划或材料清除。</summary>
    [RelayCommand]
    private async Task ClearFilteredAsync()
    {
        var keys = Entries.Select(entry => entry.Key).Distinct().ToArray();
        if (keys.Length == 0) return;
        await _session.ClearCooldownRecordsAsync(keys, "当前列表中全部路线");
    }

    /// <summary>完成记录重新读取后重建列表。</summary>
    private void OnCooldownsChanged(object? sender, EventArgs e) => Rebuild();

    /// <summary>从会话读到的完成记录建立所选账号的记录与筛选选项，保留原有选择。</summary>
    private void Rebuild()
    {
        var now = DateTimeOffset.UtcNow;
        // 按账号自己的服务器时区推算记录时规则下的状态
        _all = _session.CooldownAccounts.Where(item => item.Account.Id == _accountId)
            .SelectMany(item => item.Completions.Completions.Select(completion =>
                new PuloniaRouteCooldownEntryViewModel(completion, item.Account.Id,
                    PuloniaServerTime.GetUtcOffsetMinutes(item.Account.ServerTimeZone), now)))
            .ToList();
        _isRebuilding = true;
        try
        {
            // 计划筛选：全部计划 + 普通计划 + 一条龙配置
            var planKey = _requestedPlanId ?? SelectedPlan?.Key;
            PlanOptions.Clear();
            PlanOptions.Add(new PuloniaCooldownFilterOption(null, "全部计划"));
            foreach (var document in _session.Documents)
                PlanOptions.Add(new PuloniaCooldownFilterOption(document.Id, document.Name));
            foreach (var document in _session.OneDragonDocuments)
                PlanOptions.Add(new PuloniaCooldownFilterOption(document.Id, "一条龙：" + document.Name));
            var plan = PlanOptions.FirstOrDefault(option => option.Key == planKey);
            if (plan is not null) _requestedPlanId = null;
            SelectedPlan = plan ?? PlanOptions[0];
        }
        finally
        {
            _isRebuilding = false;
        }
        ApplyFilter();
        OnPropertyChanged(nameof(EmptyText));
    }

    /// <summary>按当前筛选生成列表：按材料分组，组内 CD 中在前并按下次可执行时间排序。</summary>
    private void ApplyFilter()
    {
        var planFiles = SelectedPlan?.Key is { } planId
            && _session.AllDocuments.FirstOrDefault(document => document.Id == planId) is { } plan
            ? _session.GetCooldownFileSet(plan) : null;
        var keyword = SearchText.Trim();
        var filtered = _all.Where(entry =>
                (planFiles is null || planFiles.Contains(entry.Completion.Route))
                && (SelectedState.Key != SkippedState || entry.IsSkipped)
                && (keyword.Length == 0 || entry.SearchText.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        // 组头按当前显示的记录统计，筛选后数量与列表一致
        foreach (var group in filtered.GroupBy(entry => entry.Material, StringComparer.Ordinal))
        {
            var items = group.ToArray();
            var header = new PuloniaRouteCooldownGroupViewModel(group.Key, items);
            foreach (var entry in items) entry.Group = header;
        }
        Entries = filtered
            .OrderBy(entry => entry.Material == "未识别" ? 1 : 0).ThenBy(entry => entry.Material, StringComparer.Ordinal)
            .ThenBy(entry => entry.State switch
            {
                PuloniaRouteCooldownState.CoolingDown => 0,
                PuloniaRouteCooldownState.Completed => 1,
                _ => 2
            })
            .ThenBy(entry => entry.NextEligibleAt ?? DateTimeOffset.MaxValue)
            .ThenByDescending(entry => entry.Completion.CompletedAt)
            .ToArray();
        OnPropertyChanged(nameof(EmptyText));
    }

    /// <summary>计划筛选变化。</summary>
    partial void OnSelectedPlanChanged(PuloniaCooldownFilterOption? value)
    {
        if (!_isRebuilding) ApplyFilter();
    }

    /// <summary>状态筛选变化。</summary>
    partial void OnSelectedStateChanged(PuloniaCooldownFilterOption value)
    {
        if (!_isRebuilding) ApplyFilter();
    }

    /// <summary>搜索文字变化。</summary>
    partial void OnSearchTextChanged(string value)
    {
        if (!_isRebuilding) ApplyFilter();
    }
}
