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
/// 三个页面依次叠放：列表、角色或武器页、选择武器或圣遗物的页面。这里负责列表与导航；运行、设置面板见同名分部文件。
/// </summary>
public sealed partial class QuickRunPageViewModel : ViewModel
{
    /// <summary>搜索时直接带出素材的角色和武器最多几个，避免结果被同一批素材占满。</summary>
    private const int MaxExpandedCount = 3;

    /// <summary>卡片的最小宽度与间距，决定一行放几张；秘境等三个一组的分类用更宽的卡片，列数取 3 的倍数。</summary>
    private const double MinCardWidth = 104, MinTripleCardWidth = 120, CardGap = 12;

    /// <summary>输入停顿多久后开始搜索。</summary>
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>快速运行服务。</summary>
    private readonly QuickRunService _service;

    /// <summary>任务服务，提供运行状态变化和任务默认参数。</summary>
    private readonly IPuloniaTaskService _tasks;

    /// <summary>各账号的运行，包括在桌面分身和网页版云原神中的。</summary>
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

    /// <summary>当前列表的各组卡片，列数改变时用它重新排列。</summary>
    private IReadOnlyList<QuickRunSection> _sections = [];

    /// <summary>正在浏览的分类；搜索时保留，清空搜索文字后回到这里。</summary>
    private QuickRunCategoryViewModel _category;

    /// <summary>是否正在用方向键选择卡片；重新输入文字后结束，左右键恢复为移动光标。</summary>
    private bool _isNavigating;

    /// <summary>
    /// 列表显示的行；切换内容时原位更新，界面沿用已经建立的控件。
    /// </summary>
    public ObservableCollection<QuickRunListRowViewModel> Rows { get; } = [];

    /// <summary>键盘选中的卡片。</summary>
    [ObservableProperty] private QuickRunCardViewModel? _selectedCard;

    /// <summary>选中的卡片所在的行，列表滚动到这一行。</summary>
    [ObservableProperty] private QuickRunListRowViewModel? _selectedRow;

    /// <summary>当前结果对应的搜索文字或分类；改变时列表回到顶部，只是刷新时保持滚动位置。</summary>
    [ObservableProperty] private string _resultsKey = string.Empty;

    /// <summary>页面内容的宽度，由界面写入，决定一行放几张卡片。</summary>
    [ObservableProperty] private double _contentWidth;

    /// <summary>一行几张卡片。</summary>
    private int _columns = 7;

    /// <summary>搜索文字。</summary>
    [ObservableProperty] private string _searchText = string.Empty;

    /// <summary>浏览分类，第一个是首页。</summary>
    public IReadOnlyList<QuickRunCategoryViewModel> Categories { get; } =
    [
        new(QuickRunCategory.Home, I18nService.Instance.Translate("常用")), new(QuickRunCategory.Characters, I18nService.Instance.Translate("角色养成")),
        new(QuickRunCategory.Weapons, I18nService.Instance.Translate("武器养成")), new(QuickRunCategory.TalentDomains, I18nService.Instance.Translate("秘境·天赋")),
        new(QuickRunCategory.WeaponDomains, I18nService.Instance.Translate("秘境·武器")), new(QuickRunCategory.Artifacts, I18nService.Instance.Translate("圣遗物")),
        new(QuickRunCategory.WeeklyBosses, I18nService.Instance.Translate("征讨领域")), new(QuickRunCategory.Bosses, I18nService.Instance.Translate("首领")),
        new(QuickRunCategory.Monsters, I18nService.Instance.Translate("怪物掉落")), new(QuickRunCategory.Specialties, I18nService.Instance.Translate("地方特产")),
        new(QuickRunCategory.Scripts, I18nService.Instance.Translate("脚本")), new(QuickRunCategory.MineralsAndFood, I18nService.Instance.Translate("矿物食材"))
    ];

    /// <summary>打开的角色页或武器页；没有打开时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailVisible), nameof(IsListVisible))]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand))]
    private QuickRunDetailViewModel? _detail;

    /// <summary>打开的选择页；没有打开时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailVisible), nameof(IsChooserVisible))]
    private QuickRunChooserViewModel? _chooser;

    /// <summary>是否显示搜索框和列表。</summary>
    public bool IsListVisible => Detail is null;

    /// <summary>是否显示角色页或武器页。</summary>
    public bool IsDetailVisible => Detail is not null && Chooser is null;

    /// <summary>是否显示选择页。</summary>
    public bool IsChooserVisible => Chooser is not null;

    /// <summary>没有结果时的说明；有结果时为空。</summary>
    [ObservableProperty] private string _emptyText = string.Empty;

    /// <summary>索引是否已经载入；载入前不显示列表。</summary>
    private bool _isReady;

    /// <summary>是否需要显示“先选好队伍”，只在首页出现。</summary>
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
        _category = Categories[0];
        _category.IsSelected = true;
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
            if (!_isReady) await _service.RefreshIndexAsync(updateCultivation: false);
            _isReady = true;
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
            // 面板里是原来账号的队伍和设置，继续编辑会写给新账号
            IsPanelOpen = false;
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
        if (Detail?.Character is { } character && _service.Index.Cultivation.Characters.TryGetValue(character.Name, out var updated))
            OpenCharacter(updated);
        else if (Detail?.Weapon is { } weapon && _service.Index.Cultivation.Weapons.TryGetValue(weapon.Name, out var updatedWeapon))
            OpenWeapon(updatedWeapon);
        UpdateResults();
        await RefreshRunsAsync();
    }

    /// <summary>列表和角色页中的全部卡片。</summary>
    private IEnumerable<QuickRunCardViewModel> AllCards => _sections.SelectMany(section => section.Cards).Concat(Detail?.Cards ?? []);

    /// <summary>刷新当前能看到的全部卡片和页面顶部的说明；不重建列表。</summary>
    private void RefreshCards()
    {
        foreach (var card in AllCards) RefreshCard(card);
        if (Detail is { } detail) detail.IsPinned = IsFavorite(detail.Character, detail.Weapon);
        var resolver = _service.TeamResolver;
        CombatTeamText = resolver.IsCombatReady ? resolver.Describe(QuickRunTeamChoice.Default) : I18nService.Instance.Translate("还没选");
        CollectTeamText = resolver.Collect is { } collect ? resolver.Describe(collect) : I18nService.Instance.Translate("还没选");
        IsTeamSetupVisible = _isReady && IsHome && (!resolver.IsCombatReady || resolver.Collect is null);
        TodayText = QuickRunText.DescribeToday(ServerTimeHelper.GetServerTimeNow());
    }

    /// <summary>刷新一张卡片。</summary>
    private void RefreshCard(QuickRunCardViewModel card)
    {
        if (card is QuickRunItemCardViewModel item) item.Refresh(_service, _activeRuns.FirstOrDefault(run => run.Item?.Key == item.Key));
        else if (card is QuickRunTargetCardViewModel target) target.IsPinned = IsFavorite(target.Character, target.Weapon);
    }

    /// <summary>是否收藏了角色或武器。</summary>
    private bool IsFavorite(CultivationCharacter? character, CultivationWeapon? weapon)
        => character is not null ? _service.Settings.FavoriteCharacters.Contains(character.Name)
            : weapon is not null && _service.Settings.FavoriteWeapons.Contains(weapon.Name);

    /// <summary>输入停顿后搜索；连续输入只执行最后一次。</summary>
    partial void OnSearchTextChanged(string value) => _ = SearchAsync();

    /// <summary>等待输入停顿后更新结果。</summary>
    private async Task SearchAsync()
    {
        _isNavigating = false;
        var version = ++_searchVersion;
        await Task.Delay(SearchDelay);
        if (version == _searchVersion) UpdateResults();
    }

    /// <summary>点分类浏览全部内容，同时结束搜索。</summary>
    [RelayCommand]
    private void SelectCategory(QuickRunCategoryViewModel category)
    {
        _category = category;
        // 清空搜索文字会触发一次延时搜索，随后取消它，直接显示分类
        SearchText = string.Empty;
        _searchVersion++;
        UpdateResults();
    }

    /// <summary>搜索文字，去掉首尾空格；为空时按分类浏览。</summary>
    private string Query => SearchText.Trim();

    /// <summary>是否正在显示首页，也就是没有搜索的“常用”。</summary>
    private bool IsHome => Query.Length == 0 && _category.Category == QuickRunCategory.Home;

    /// <summary>按搜索文字或分类列出结果。</summary>
    private void UpdateResults()
    {
        if (!_isReady) return;
        var query = Query;
        var key = query.Length > 0 ? "?" + query : _category.Name;
        // 1. 先算好每张卡片的状态再放进列表，界面只更新一次；输入文字后不再停留在某个分类
        foreach (var category in Categories) category.IsSelected = query.Length == 0 && category == _category;
        var (previous, isRefresh) = (SelectedCard, key == ResultsKey);
        SelectedCard = null;
        QuickRunCardViewModel? preferred = null;
        _sections = query.Length > 0 ? CreateSearchSections(query, out preferred)
            : _category.Category == QuickRunCategory.Home ? CreateHomeSections() : CreateBrowseSections(_category.Category);
        RefreshCards();
        ArrangeRows();
        EmptyText = Rows.Count > 0 ? string.Empty
            : IsHome ? I18nService.Instance.Translate("运行过的会留在这里，下次一点就行。点星标可以一直留着。")
            : !_service.Index.HasRepository ? I18nService.Instance.Translate("没有找到。采集路线和脚本来自脚本仓库，请先同步一次。")
            : query.Length > 0 ? string.Format(I18nService.Instance.Translate("没有找到“{0}”。可以换个说法，或者按分类浏览。"), query) : I18nService.Instance.Translate("这个分类还没有内容。");

        // 2. 搜索后默认选中最匹配的一项；是武器时选中第一个现在能跑的材料，按 Enter 就能运行。浏览分类时不选，避免误按 Enter 运行。
        //    只是刷新同一组结果时保留原来的选择
        if (preferred is QuickRunTargetCardViewModel { Weapon: not null })
            preferred = AllCards.OfType<QuickRunItemCardViewModel>().FirstOrDefault(card => card.Action == QuickRunItemAction.Run) ?? preferred;
        SelectedCard = (isRefresh && previous is not null ? _sections.SelectMany(section => section.Cards).FirstOrDefault(card => IsSameCard(card, previous)) : null) ?? preferred;
        ResultsKey = key;
    }

    /// <summary>刷新前后的两张卡片是否为同一条目、同一角色或武器。</summary>
    private static bool IsSameCard(QuickRunCardViewModel card, QuickRunCardViewModel other) => card.Name == other.Name
        && card.TileKind == other.TileKind && (card as QuickRunItemCardViewModel)?.Key == (other as QuickRunItemCardViewModel)?.Key;

    /// <summary>首页：收藏的角色和武器，收藏与最近运行过的素材，以及脚本。收藏的在前，其余按运行时间。</summary>
    private IReadOnlyList<QuickRunSection> CreateHomeSections()
    {
        var (index, settings) = (_service.Index, _service.Settings);
        var targets = settings.FavoriteCharacters.Select(name => index.Cultivation.Characters.GetValueOrDefault(name)).OfType<CultivationCharacter>()
            .Select(character => new QuickRunTargetCardViewModel(character))
            .Concat(settings.FavoriteWeapons.Select(name => index.Cultivation.Weapons.GetValueOrDefault(name)).OfType<CultivationWeapon>()
                .Select(weapon => new QuickRunTargetCardViewModel(weapon))).ToArray();
        var items = settings.Entries.Where(entry => entry.Value.IsPinned || entry.Value.LastRunAt is not null)
            .OrderByDescending(entry => entry.Value.IsPinned).ThenByDescending(entry => entry.Value.LastRunAt)
            .Select(entry => index.Find(entry.Key) is { } item
                ? new QuickRunItemCardViewModel(item) { IsRecent = true }
                : new QuickRunItemCardViewModel(entry.Key, entry.Value.Name ?? entry.Key) { IsRecent = true }).ToArray();
        return
        [
            new QuickRunSection(I18nService.Instance.Translate("角色·武器"), targets),
            new QuickRunSection(I18nService.Instance.Translate("素材·圣遗物"), items.Where(item => !item.IsRow).ToArray()),
            new QuickRunSection(I18nService.Instance.Translate("脚本"), items.Where(item => item is { IsRow: true, Item: not null }).ToArray()),
            new QuickRunSection(I18nService.Instance.Translate("仓库里已经没有的"), items.Where(item => item.Item is null).ToArray())
        ];
    }

    /// <summary>浏览一个分类；秘境每个地区只有三张卡片，放得下时并排。</summary>
    private IReadOnlyList<QuickRunSection> CreateBrowseSections(QuickRunCategory category)
        => _service.Index.Browse(category).Select(group => new QuickRunSection(I18nService.Instance.Translate(group.Name),
            group.Results.Select(CreateCard).ToArray())
        {
            RowKey = category is QuickRunCategory.TalentDomains or QuickRunCategory.WeaponDomains ? "domain" : null
        }).ToArray();

    /// <summary>搜索结果：角色和武器在前，前几个直接带出素材，然后是匹配的素材和脚本；同一条目只列一次。</summary>
    /// <param name="query">搜索文字。</param>
    /// <param name="best">最匹配的一项；没有结果时为 null。</param>
    private IReadOnlyList<QuickRunSection> CreateSearchSections(string query, out QuickRunCardViewModel? best)
    {
        var index = _service.Index;
        var results = index.Search(query, key => _service.Settings.Entries.ContainsKey(key));
        var cards = results.Select(result => (Result: result, Card: CreateCard(result))).ToArray();
        best = cards.FirstOrDefault().Card;

        // 1. 角色和武器，以及前几个的常用素材
        var targets = cards.Where(item => item.Result.Item is null).ToArray();
        var sections = new List<QuickRunSection> { new(I18nService.Instance.Translate("角色·武器"), targets.Select(item => item.Card).ToArray()) };
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (result, card) in targets.Take(MaxExpandedCount))
        {
            var materials = result.Character is { } character ? index.GetHighlights(character) : index.GetMaterials(result.Weapon!);
            sections.Add(new QuickRunSection(string.Format(I18nService.Instance.Translate("{0}的素材"), card.Name),
                materials.Where(material => listed.Add(material.Key)).Select(material => new QuickRunItemCardViewModel(material)).ToArray()) { RowKey = "materials" });
        }

        // 2. 直接匹配的素材与脚本
        var items = cards.Select(item => item.Card).OfType<QuickRunItemCardViewModel>().Where(card => listed.Add(card.Key)).ToArray();
        sections.Add(new QuickRunSection(I18nService.Instance.Translate("素材·圣遗物"), items.Where(card => !card.IsRow).ToArray()));
        sections.Add(new QuickRunSection(I18nService.Instance.Translate("脚本与任务"), items.Where(card => card.IsRow).ToArray()));
        // 最匹配的条目已经在角色的素材中列出时，选中列出的那一张
        if (best is QuickRunItemCardViewModel { Key: var bestKey })
            best = sections.SelectMany(section => section.Cards).OfType<QuickRunItemCardViewModel>().First(card => card.Key == bestKey);
        return sections;
    }

    /// <summary>为一条结果建立卡片。</summary>
    private static QuickRunCardViewModel CreateCard(QuickRunSearchResult result)
        => result.Item is { } item ? new QuickRunItemCardViewModel(item)
            : result.Character is { } character ? new QuickRunTargetCardViewModel(character) : new QuickRunTargetCardViewModel(result.Weapon!);

    /// <summary>窗口宽度改变后，一行能放的张数不同才重新排列。</summary>
    partial void OnContentWidthChanged(double value)
    {
        var columns = Math.Max(3, (int)((value + CardGap) / (MinCardWidth + CardGap)));
        if (columns == _columns) return;
        _columns = columns;
        ArrangeRows();
        Detail?.SetColumns(columns);
        Chooser?.SetColumns(columns);
    }

    /// <summary>把当前的卡片排成行。</summary>
    private void ArrangeRows()
    {
        var isTriple = Query.Length == 0 && _category.Category is QuickRunCategory.TalentDomains or QuickRunCategory.WeaponDomains
            or QuickRunCategory.Artifacts or QuickRunCategory.WeeklyBosses;
        var columns = isTriple ? Math.Max(3, (int)((ContentWidth + CardGap) / (MinTripleCardWidth + CardGap)) / 3 * 3) : _columns;
        Rows.ReplaceWith(QuickRunListRowViewModel.Create(_sections, columns));
        SelectedRow = FindRow(SelectedCard);
    }

    /// <summary>找到卡片所在的行。</summary>
    private QuickRunListRowViewModel? FindRow(QuickRunCardViewModel? card)
        => card is null ? null : Rows.FirstOrDefault(row => row.FindColumn(card) is not null);

    /// <summary>更换选中的卡片，并让列表滚动到它所在的行。</summary>
    partial void OnSelectedCardChanged(QuickRunCardViewModel? oldValue, QuickRunCardViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        SelectedRow = FindRow(newValue);
    }

    /// <summary>搜索框中按上下键：移动到相邻一行最近的卡片。</summary>
    /// <param name="step">1 向下，-1 向上。</param>
    [RelayCommand]
    private void MoveRow(string step)
    {
        if (Rows.Count == 0) return;
        _isNavigating = true;
        var (current, direction) = (SelectedRow is null ? -1 : Rows.IndexOf(SelectedRow), int.Parse(step));
        var column = SelectedRow?.FindColumn(SelectedCard) ?? 0;
        for (var i = current < 0 ? 0 : current + direction; i >= 0 && i < Rows.Count; i += direction)
        {
            if (Rows[i].FindNearest(column) is not { } card) continue;
            SelectedCard = card;
            return;
        }
    }

    /// <summary>搜索框中按左右键：在同一行中移动；还没有用上下键进入列表时不处理，左右键照常移动光标。</summary>
    /// <param name="step">1 向右，-1 向左。</param>
    [RelayCommand(CanExecute = nameof(CanMoveColumn))]
    private void MoveColumn(string step)
    {
        var cards = _sections.SelectMany(section => section.Cards).ToList();
        SelectedCard = cards[Math.Clamp(cards.IndexOf(SelectedCard!) + int.Parse(step), 0, cards.Count - 1)];
    }

    /// <summary>是否正在用方向键选择卡片。</summary>
    private bool CanMoveColumn(string step) => _isNavigating && SelectedCard is not null;

    /// <summary>搜索框中按 Enter：执行选中卡片的动作；需要确认的第一次只提示，再按一次才运行。</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ActivateSelectionAsync() => SelectedCard is { } card ? ActivateCardAsync(card) : Task.CompletedTask;

    /// <summary>点击卡片的图片和名称：角色和武器打开素材页，选项直接选中，其余打开设置。</summary>
    [RelayCommand]
    private Task OpenCardAsync(QuickRunCardViewModel card)
        => card is QuickRunItemCardViewModel item ? item.CanEditSettings ? OpenSettingsAsync(item) : Task.CompletedTask : ActivateCardAsync(card);

    /// <summary>从素材的“谁需要它”打开角色页。</summary>
    [RelayCommand]
    private void OpenCharacterByName(string name)
    {
        if (!_service.Index.Cultivation.Characters.TryGetValue(name, out var character)) return;
        IsPanelOpen = false;
        Chooser = null;
        OpenCharacter(character);
    }

    /// <summary>打开角色页。</summary>
    private void OpenCharacter(CultivationCharacter character)
    {
        Detail = new QuickRunDetailViewModel(character, _service.Index, _service.Settings.Characters.GetValueOrDefault(character.Name), _columns);
        RefreshCards();
    }

    /// <summary>打开武器页。</summary>
    private void OpenWeapon(CultivationWeapon weapon)
    {
        Detail = new QuickRunDetailViewModel(weapon, _service.Index, _columns);
        RefreshCards();
    }

    /// <summary>返回上一页：选择页回到角色页，角色页回到列表。</summary>
    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        if (Chooser is not null) Chooser = null;
        else Detail = null;
        RefreshCards();
    }

    /// <summary>是否有上一页；设置面板打开时按 Esc 不返回。</summary>
    private bool CanGoBack() => Detail is not null && !IsPanelOpen;

    /// <summary>打开选择页：武器只列角色能用的，按星级分组；圣遗物按地区分组。</summary>
    /// <param name="kind">选择什么。</param>
    [RelayCommand]
    private void OpenChooser(QuickRunChoiceKind kind)
    {
        if (Detail?.Character is not { } character) return;
        IReadOnlyList<QuickRunSection> sections = kind == QuickRunChoiceKind.Weapon
            ? _service.Index.GetWeapons(character).GroupBy(weapon => weapon.Rarity).OrderByDescending(group => group.Key)
                .Select(group => new QuickRunSection(string.Format(I18nService.Instance.Translate("{0} 星"), group.Key),
                    group.Select(weapon => new QuickRunOptionCardViewModel(kind, weapon.Name, string.Empty, weapon.Icon, weapon.Rarity)).ToArray())).ToArray()
            : _service.Index.Browse(QuickRunCategory.Artifacts).Select(group => new QuickRunSection(I18nService.Instance.Translate(group.Name),
                group.Results.Select(result => result.Item!).Select(item =>
                    new QuickRunOptionCardViewModel(kind, item.Name, QuickRunText.GetCaption(item), item.Icon, item.Rarity)).ToArray())).ToArray();
        Chooser = new QuickRunChooserViewModel(kind, sections, _columns);
    }

    /// <summary>为角色选中武器或圣遗物，返回角色页并记住。</summary>
    private async Task ChooseAsync(QuickRunOptionCardViewModel option)
    {
        if (Detail is not { Character: { } character } detail || option.Value is null) return;
        detail.Choose(option.Kind, option.Value);
        Chooser = null;
        RefreshCards();
        await SaveAsync(settings => settings.Characters[character.Name] = new QuickRunCharacterChoice
        {
            Weapon = detail.SelectedWeapon?.Name, Artifact = detail.SelectedArtifact?.Name
        });
    }

    /// <summary>保存用户的选择；失败时在页面上说明原因。</summary>
    /// <param name="update">修改方法。</param>
    /// <returns>是否已经保存。</returns>
    private async Task<bool> SaveAsync(Action<QuickRunSettings> update)
    {
        try
        {
            await _service.UpdateAsync(update);
            return true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Message = I18nService.Instance.Translate("没有保存：") + ex.Message;
            return false;
        }
    }

    /// <summary>收藏或取消收藏，收藏的排在“常用”最前面。</summary>
    [RelayCommand]
    private async Task TogglePinAsync(QuickRunCardViewModel card)
    {
        var isSaved = card switch
        {
            QuickRunItemCardViewModel item => await SaveAsync(settings =>
            {
                var entry = settings.GetOrAddEntry(item.Key);
                entry.Name = item.Item?.Name ?? item.Name;
                entry.IsPinned = !entry.IsPinned;
            }),
            QuickRunTargetCardViewModel target => await ToggleFavoriteAsync(target.Character, target.Weapon),
            _ => false
        };
        if (isSaved) RefreshAfterPin();
    }

    /// <summary>收藏或取消收藏角色页、武器页正在显示的内容。</summary>
    [RelayCommand]
    private async Task ToggleDetailPinAsync()
    {
        if (Detail is { } detail && await ToggleFavoriteAsync(detail.Character, detail.Weapon)) RefreshAfterPin();
    }

    /// <summary>收藏或取消收藏角色、武器，后收藏的在前。</summary>
    /// <returns>是否已经保存。</returns>
    private Task<bool> ToggleFavoriteAsync(CultivationCharacter? character, CultivationWeapon? weapon) => SaveAsync(settings =>
    {
        var (names, name) = character is not null ? (settings.FavoriteCharacters, character.Name) : (settings.FavoriteWeapons, weapon!.Name);
        if (!names.Remove(name)) names.Insert(0, name);
    });

    /// <summary>收藏改变后，首页增减卡片，其他页面只更新星标。</summary>
    private void RefreshAfterPin()
    {
        if (IsHome) UpdateResults();
        else RefreshCards();
    }

    /// <summary>从首页移除一条记录，设置保留。</summary>
    [RelayCommand]
    private async Task RemoveRecentAsync(QuickRunItemCardViewModel card)
    {
        if (await SaveAsync(settings =>
            {
                var entry = settings.GetOrAddEntry(card.Key);
                entry.IsPinned = false;
                entry.LastRunAt = null;
            })) UpdateResults();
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
