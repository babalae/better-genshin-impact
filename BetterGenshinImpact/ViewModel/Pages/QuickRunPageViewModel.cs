using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Pages.QuickRun;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 快速运行页：搜索或浏览素材、脚本，点“运行”直接开始，不需要任务计划。
/// 这里负责列表与导航；运行、设置面板见同名分部文件。
/// </summary>
public sealed partial class QuickRunPageViewModel : ViewModel
{
    /// <summary>搜索时直接带出素材的角色和武器最多几个，避免结果被同一批素材占满。</summary>
    private const int MaxExpandedCount = 3;

    /// <summary>输入停顿多久后开始搜索。</summary>
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>快速运行服务。</summary>
    private readonly QuickRunService _service;

    /// <summary>任务服务，提供运行状态变化和任务默认参数。</summary>
    private readonly IPuloniaTaskService _tasks;

    /// <summary>各账号的运行，包括在桌面分身和云原神中的。</summary>
    private readonly PuloniaRunOverview _overview;

    /// <summary>与任务计划共用的编辑会话，战斗队伍经它保存。</summary>
    private readonly PuloniaPlanEditingSession _session;

    /// <summary>独立任务注册表，提供秘境和首领的设置界面。</summary>
    private readonly SoloTaskRegistry _registry;

    /// <summary>保存队伍选择。</summary>
    private readonly QuickRunTeamSaver _teamSaver;

    /// <summary>战斗队伍窗口入口；测试中为空。</summary>
    private readonly ICombatTeamService? _combatTeams;

    /// <summary>脚本设置窗口入口；测试中为空。</summary>
    private readonly IPuloniaTaskSettingsDialogs? _dialogs;

    /// <summary>执行记录窗口入口；测试中为空。</summary>
    private readonly IPuloniaWindowService? _windows;

    /// <summary>页面导航；测试中为空。</summary>
    private readonly INavigationService? _navigation;

    /// <summary>创建任务设置所用的服务容器；为空时使用应用容器。</summary>
    private readonly IServiceProvider? _services;

    /// <summary>合并高频的运行状态变化。</summary>
    private readonly PuloniaCoalescedRefresh _runRefresh;

    /// <summary>页面是否正在接收运行状态变化。</summary>
    private bool _isListening;

    /// <summary>搜索请求的序号，只有最后一次输入会执行搜索。</summary>
    private int _searchVersion;

    /// <summary>固定与最近运行，固定的在前。</summary>
    public ObservableCollection<QuickRunItemRowViewModel> RecentRows { get; } = [];

    /// <summary>
    /// 搜索或浏览结果；切换内容时原位更新，界面沿用已经建立的行。
    /// 回到首页时只隐藏、不清空，下次显示不必重新建立；是否有效以 <see cref="IsShowingResults"/> 为准。
    /// </summary>
    public ObservableCollection<QuickRunRowViewModel> Results { get; } = [];

    /// <summary>键盘选中的结果。</summary>
    [ObservableProperty] private QuickRunRowViewModel? _selectedResult;

    /// <summary>当前结果对应的搜索文字或分类；改变时列表回到顶部，只是刷新时保持滚动位置。</summary>
    [ObservableProperty] private string _resultsKey = string.Empty;

    /// <summary>搜索文字。</summary>
    [ObservableProperty] private string _searchText = string.Empty;

    /// <summary>浏览分类。</summary>
    public IReadOnlyList<QuickRunCategoryViewModel> Categories { get; } =
    [
        new(QuickRunCategory.Characters, I18nService.Instance.Translate("角色")), new(QuickRunCategory.Weapons, I18nService.Instance.Translate("武器")), new(QuickRunCategory.Domains, I18nService.Instance.Translate("秘境")),
        new(QuickRunCategory.Artifacts, I18nService.Instance.Translate("圣遗物")), new(QuickRunCategory.Bosses, I18nService.Instance.Translate("首领")), new(QuickRunCategory.Specialties, I18nService.Instance.Translate("地方特产")),
        new(QuickRunCategory.Monsters, I18nService.Instance.Translate("怪物掉落")), new(QuickRunCategory.MineralsAndFood, I18nService.Instance.Translate("矿物与食材")), new(QuickRunCategory.Scripts, I18nService.Instance.Translate("脚本"))
    ];

    /// <summary>打开的角色页；没有打开时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCharacterVisible), nameof(IsListVisible))]
    private QuickRunCharacterViewModel? _character;

    /// <summary>是否正在显示搜索或浏览结果。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeVisible))]
    private bool _isShowingResults;

    /// <summary>是否显示角色页。</summary>
    public bool IsCharacterVisible => Character is not null;

    /// <summary>是否显示搜索框和列表。</summary>
    public bool IsListVisible => Character is null;

    /// <summary>是否显示首页内容。</summary>
    public bool IsHomeVisible => !IsShowingResults;

    /// <summary>没有结果时的说明；有结果时为空。</summary>
    [ObservableProperty] private string _emptyText = string.Empty;

    /// <summary>索引是否已经载入；载入前不显示列表。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecentEmpty))]
    private bool _isReady;

    /// <summary>是否还没有运行过任何内容。</summary>
    public bool IsRecentEmpty => IsReady && RecentRows.Count == 0;

    /// <summary>是否需要显示“先选好队伍”。</summary>
    [ObservableProperty] private bool _isTeamSetupVisible;

    /// <summary>“打秘境和首领”当前使用的队伍，或者还没有选。</summary>
    [ObservableProperty] private string _combatTeamText = string.Empty;

    /// <summary>“采集”当前使用的队伍，或者还没有选。</summary>
    [ObservableProperty] private string _collectTeamText = string.Empty;

    /// <summary>服务器日期，例如“今天 周四”。</summary>
    [ObservableProperty] private string _todayText = string.Empty;

    /// <summary>需要用户知道的问题；没有时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = string.Empty;

    /// <summary>是否有问题需要显示。</summary>
    public bool HasMessage => Message.Length > 0;

    /// <summary>建立页面。</summary>
    /// <param name="service">快速运行服务。</param>
    /// <param name="tasks">任务服务。</param>
    /// <param name="session">与任务计划共用的编辑会话。</param>
    /// <param name="store">计划与设置存储。</param>
    /// <param name="registry">独立任务注册表。</param>
    /// <param name="combatTeams">战斗队伍窗口入口；测试中为空。</param>
    /// <param name="dialogs">脚本设置窗口入口；测试中为空。</param>
    /// <param name="windows">执行记录窗口入口；测试中为空。</param>
    /// <param name="navigation">页面导航；测试中为空。</param>
    /// <param name="services">创建任务设置所用的服务容器；为空时使用应用容器。</param>
    /// <param name="overview">各账号的运行；为空时只看本进程的运行（测试用）。</param>
    public QuickRunPageViewModel(QuickRunService service, IPuloniaTaskService tasks, PuloniaPlanEditingSession session,
        PuloniaTaskStore store, SoloTaskRegistry registry, ICombatTeamService? combatTeams = null,
        IPuloniaTaskSettingsDialogs? dialogs = null, IPuloniaWindowService? windows = null,
        INavigationService? navigation = null, IServiceProvider? services = null, PuloniaRunOverview? overview = null)
    {
        _service = service;
        _tasks = tasks;
        _session = session;
        _registry = registry;
        _combatTeams = combatTeams;
        _dialogs = dialogs;
        _windows = windows;
        _navigation = navigation;
        _services = services;
        _overview = overview ?? new PuloniaRunOverview(tasks, store, session.AccountService.CurrentInstanceKey);
        _teamSaver = new QuickRunTeamSaver(service, session, store);
        _runRefresh = new PuloniaCoalescedRefresh(async () =>
        {
            if (_isListening) await RefreshRunsAsync();
        }, TimeSpan.FromMilliseconds(300));
    }

    /// <summary>
    /// 进入页面：先用现有资料显示，再在后台更新养成资料和脚本索引。
    /// 导航控件和页面 Loaded 都会调用，一次进入只处理第一次。
    /// </summary>
    public override async Task OnNavigatedToAsync()
    {
        if (_isListening) return;
        _isListening = true;
        _tasks.RunChanged += OnRunChanged;
        if (_session.Games is { } games) games.Changed += OnGamesChanged;
        _session.AccountService.CurrentAccountChanged += OnCurrentAccountChanged;

        try
        {
            if (await _session.ReloadCombatTeamsAsync() is { } error) Message = error;
            await _service.RefreshStateAsync();
            // 第一次显示不等待网络；之后进入时沿用已有索引，直接更新
            if (!IsReady) await _service.RefreshIndexAsync(updateCultivation: false);
            IsReady = true;
            await RefreshAllAsync();
            await _service.RefreshIndexAsync(updateCultivation: true);
            await RefreshAllAsync();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("读取失败：") + ex.Message;
        }
    }

    /// <summary>离开页面：停止接收状态变化，已经提交的运行不受影响。</summary>
    public override Task OnNavigatedFromAsync()
    {
        _isListening = false;
        _tasks.RunChanged -= OnRunChanged;
        if (_session.Games is { } games) games.Changed -= OnGamesChanged;
        _session.AccountService.CurrentAccountChanged -= OnCurrentAccountChanged;
        return base.OnNavigatedFromAsync();
    }

    /// <summary>换账号后显示新账号的固定项、队伍和路线刷新时间。</summary>
    private async void OnCurrentAccountChanged(object? sender, EventArgs e)
    {
        try
        {
            await _service.RefreshStateAsync();
            await RefreshAllAsync();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("读取失败：") + ex.Message;
        }
    }

    /// <summary>页面 Loaded 时进入，通过 Behaviors 接入。</summary>
    [RelayCommand]
    private Task OpenPageAsync() => OnNavigatedToAsync();

    /// <summary>页面 Unloaded 时离开，通过 Behaviors 接入。</summary>
    [RelayCommand]
    private Task ClosePageAsync() => OnNavigatedFromAsync();

    /// <summary>关闭问题说明。</summary>
    [RelayCommand]
    private void DismissMessage() => Message = string.Empty;

    /// <summary>重建全部列表并刷新运行状态。</summary>
    private async Task RefreshAllAsync()
    {
        // 角色页的条目来自旧索引，索引更新后重新建立
        if (Character is { } character && _service.Index.Cultivation.Characters.TryGetValue(character.Name, out var updated))
            OpenCharacter(updated);
        RebuildRecent();
        UpdateResults();
        await RefreshRunsAsync();
    }

    /// <summary>按固定和最近运行时间重建首页列表。</summary>
    private void RebuildRecent()
    {
        ReplaceRows(RecentRows, _service.Settings.Entries.Where(entry => entry.Value.IsPinned || entry.Value.LastRunAt is not null)
            .OrderByDescending(entry => entry.Value.IsPinned).ThenByDescending(entry => entry.Value.LastRunAt)
            .Select(entry => _service.Index.Find(entry.Key) is { } item
                ? new QuickRunItemRowViewModel(item) { IsRecent = true }
                : new QuickRunItemRowViewModel(entry.Key, entry.Value.Name ?? entry.Key) { IsRecent = true }).ToArray());
        OnPropertyChanged(nameof(IsRecentEmpty));
    }

    /// <summary>更换列表内容：先算好每一行的状态再放进列表，界面只更新一次。</summary>
    /// <param name="target">界面正在显示的列表。</param>
    /// <param name="rows">新的行。</param>
    private void ReplaceRows<T>(ObservableCollection<T> target, IReadOnlyList<T> rows) where T : QuickRunRowViewModel
    {
        foreach (var row in rows.OfType<QuickRunItemRowViewModel>()) RefreshRow(row);
        target.ReplaceWith(rows);
    }

    /// <summary>刷新当前能看到的全部行和页面顶部的说明；不重建列表。</summary>
    private void RefreshRows()
    {
        foreach (var row in RecentRows.Concat(Results.OfType<QuickRunItemRowViewModel>()).Concat(Character?.Rows ?? []))
            RefreshRow(row);
        var resolver = _service.TeamResolver;
        CombatTeamText = resolver.IsCombatReady ? resolver.Describe(QuickRunTeamChoice.Default) : I18nService.Instance.Translate("还没选");
        CollectTeamText = resolver.Collect is { } collect ? resolver.Describe(collect) : I18nService.Instance.Translate("还没选");
        IsTeamSetupVisible = IsReady && (!resolver.IsCombatReady || resolver.Collect is null);
        TodayText = QuickRunText.DescribeToday(ServerTimeHelper.GetServerTimeNow());
    }

    /// <summary>刷新一行。</summary>
    private void RefreshRow(QuickRunItemRowViewModel row)
        => row.Refresh(_service, _activeRuns.FirstOrDefault(run => run.Item?.Key == row.Key));

    /// <summary>输入停顿后搜索；连续输入只执行最后一次。</summary>
    partial void OnSearchTextChanged(string value) => _ = SearchAsync();

    /// <summary>等待输入停顿后更新结果。</summary>
    private async Task SearchAsync()
    {
        var version = ++_searchVersion;
        await Task.Delay(SearchDelay);
        if (version != _searchVersion) return;
        // 输入文字后不再停留在某个分类
        if (SearchText.Trim().Length > 0)
            foreach (var category in Categories) category.IsSelected = false;
        UpdateResults();
    }

    /// <summary>点分类浏览全部内容，再点一次回到首页。</summary>
    [RelayCommand]
    private void SelectCategory(QuickRunCategoryViewModel category)
    {
        var isSelected = !category.IsSelected;
        foreach (var item in Categories) item.IsSelected = false;
        category.IsSelected = isSelected;
        // 清空搜索文字会触发一次延时搜索，随后取消它，直接显示分类
        SearchText = string.Empty;
        _searchVersion++;
        UpdateResults();
    }

    /// <summary>按搜索文字或分类列出结果；两者都没有时回到首页。</summary>
    private void UpdateResults()
    {
        if (!IsReady) return;
        var query = SearchText.Trim();
        var category = Categories.FirstOrDefault(item => item.IsSelected);
        var key = query.Length > 0 ? query : category?.Name ?? string.Empty;
        // 只有刷新同一组结果时才保留原来的选择
        var selected = key == ResultsKey ? SelectedResult : null;
        IsShowingResults = query.Length > 0 || category is not null;
        if (IsShowingResults)
            ReplaceRows(Results, query.Length > 0 ? CreateSearchRows(query) : CreateBrowseRows(_service.Index.Browse(category!.Category)));
        EmptyText = !IsShowingResults || Results.Count > 0 ? string.Empty
            : !_service.Index.HasRepository ? I18nService.Instance.Translate("没有找到。采集路线和脚本来自脚本仓库，请先同步一次。")
            : query.Length > 0 ? string.Format(I18nService.Instance.Translate("没有找到“{0}”。可以换个说法，或者按分类浏览。"), query) : I18nService.Instance.Translate("这个分类还没有内容。");
        RefreshRows();

        // 搜索后默认选中第一行；搜武器时选中第一个现在能跑的材料，按 Enter 就能运行。浏览分类时不选，避免误按 Enter 运行
        SelectedResult = !IsShowingResults ? null
            : Results.FirstOrDefault(row => selected is not null && IsSameRow(row, selected))
                         ?? (query.Length > 0 && Results.FirstOrDefault() is QuickRunHeaderRowViewModel { Weapon: not null }
                             ? Results.OfType<QuickRunItemRowViewModel>().FirstOrDefault(row => row.Action == QuickRunRowAction.Run) : null)
                         ?? (query.Length > 0 ? Results.FirstOrDefault() : null);
        ResultsKey = key;
    }

    /// <summary>刷新前后的两行是否为同一条目、同一角色或武器。</summary>
    private static bool IsSameRow(QuickRunRowViewModel row, QuickRunRowViewModel other)
        => row.Name == other.Name && (row as QuickRunItemRowViewModel)?.Key == (other as QuickRunItemRowViewModel)?.Key;

    /// <summary>搜索结果：前几个角色和武器直接带出素材，同一条目只列一次。</summary>
    private List<QuickRunRowViewModel> CreateSearchRows(string query)
    {
        var index = _service.Index;
        var results = index.Search(query, key => _service.Settings.Entries.ContainsKey(key));
        var rows = new List<QuickRunRowViewModel>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var expanded = 0;
        foreach (var result in results)
        {
            if (result.Item is { } item)
            {
                if (listed.Add(item.Key)) rows.Add(new QuickRunItemRowViewModel(item, index.GetUsers(item)));
                continue;
            }

            var isExpanded = expanded++ < MaxExpandedCount;
            rows.Add(CreateHeaderRow(result, isExpanded));
            if (!isExpanded) continue;
            var materials = result.Character is { } character ? index.GetHighlights(character) : index.GetMaterials(result.Weapon!);
            rows.AddRange(materials.Where(material => listed.Add(material.Key))
                .Select(material => new QuickRunItemRowViewModel(material) { IsIndented = true }));
        }

        return rows;
    }

    /// <summary>浏览结果：角色和武器只列名称。</summary>
    private static QuickRunRowViewModel[] CreateBrowseRows(IReadOnlyList<QuickRunSearchResult> results)
        => results.Select(result => result.Item is { } item ? new QuickRunItemRowViewModel(item) : CreateHeaderRow(result, false)).ToArray();

    /// <summary>建立角色或武器标题。</summary>
    private static QuickRunRowViewModel CreateHeaderRow(QuickRunSearchResult result, bool isExpanded)
        => result.Character is { } character ? new QuickRunHeaderRowViewModel(character) : new QuickRunHeaderRowViewModel(result.Weapon!, isExpanded);

    /// <summary>搜索框中按方向键：在结果中移动选择。</summary>
    /// <param name="step">移动几行，负数向上。</param>
    [RelayCommand]
    private void MoveSelection(string step)
    {
        if (!IsShowingResults || Results.Count == 0) return;
        var current = SelectedResult is null ? -1 : Results.IndexOf(SelectedResult);
        SelectedResult = Results[Math.Clamp(current + int.Parse(step), 0, Results.Count - 1)];
    }

    /// <summary>搜索框中按 Enter：执行选中行的主要动作；需要确认的行只展开确认。</summary>
    [RelayCommand]
    private Task ActivateSelectionAsync() => SelectedResult is { } row ? ActivateRowAsync(row) : Task.CompletedTask;

    /// <summary>打开角色或武器：角色进入角色页，武器搜索它的材料。</summary>
    [RelayCommand]
    private void OpenHeader(QuickRunHeaderRowViewModel header)
    {
        if (header.Character is { } character) OpenCharacter(character);
        else SearchText = header.Name;
    }

    /// <summary>从材料的“谁需要它”打开角色页。</summary>
    [RelayCommand]
    private void OpenCharacterByName(string name)
    {
        if (_service.Index.Cultivation.Characters.TryGetValue(name, out var character)) OpenCharacter(character);
    }

    /// <summary>打开角色页。</summary>
    private void OpenCharacter(CultivationCharacter character)
    {
        Character = new QuickRunCharacterViewModel(character, _service.Index,
            _service.Settings.Characters.GetValueOrDefault(character.Name), OnCharacterChoiceChanged);
        RefreshRows();
    }

    /// <summary>从角色页返回。</summary>
    [RelayCommand]
    private void CloseCharacter()
    {
        Character = null;
        RefreshRows();
    }

    /// <summary>记住为角色选择的武器和圣遗物。</summary>
    private async void OnCharacterChoiceChanged(QuickRunCharacterViewModel character)
    {
        foreach (var row in character.Rows) RefreshRow(row);
        try
        {
            await _service.UpdateAsync(settings => settings.Characters[character.Name] = new QuickRunCharacterChoice
            {
                Weapon = character.SelectedWeapon?.Name, ArtifactDomain = character.SelectedArtifact?.Target
            });
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("没有记住选择：") + ex.Message;
        }
    }

    /// <summary>固定到首页或取消固定。</summary>
    [RelayCommand]
    private async Task TogglePinAsync(QuickRunItemRowViewModel row)
    {
        try
        {
            await _service.UpdateAsync(settings =>
            {
                var entry = settings.GetOrAddEntry(row.Key);
                entry.Name = row.Name;
                entry.IsPinned = !entry.IsPinned;
            });
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("没有保存：") + ex.Message;
            return;
        }

        RebuildRecent();
        RefreshRows();
    }

    /// <summary>从首页移除一条记录，设置保留。</summary>
    [RelayCommand]
    private async Task RemoveRecentAsync(QuickRunItemRowViewModel row)
    {
        try
        {
            await _service.UpdateAsync(settings =>
            {
                var entry = settings.GetOrAddEntry(row.Key);
                entry.IsPinned = false;
                entry.LastRunAt = null;
            });
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("没有保存：") + ex.Message;
            return;
        }

        RebuildRecent();
        RefreshRows();
    }

    /// <summary>打开执行记录，只看快速运行。</summary>
    [RelayCommand]
    private void ShowHistory() => _windows?.ShowHistory(PuloniaId.QuickRunPlanId);

    /// <summary>打开脚本仓库进行同步，关闭后重新读取路线和脚本。</summary>
    private async Task SyncRepositoryAsync()
    {
        ScriptRepoUpdater.Instance.OpenScriptRepoWindow();
        await _service.RefreshIndexAsync(updateCultivation: false);
        await RefreshAllAsync();
    }

    /// <summary>打开条目对应的页面。</summary>
    private void OpenItemPage() => _navigation?.Navigate(typeof(TaskSettingsPage));

    /// <summary>可以直接向用户说明的读写和业务错误。</summary>
    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or PuloniaTaskValidationException or Newtonsoft.Json.JsonException;
}
