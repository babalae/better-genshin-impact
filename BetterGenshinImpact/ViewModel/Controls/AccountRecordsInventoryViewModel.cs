using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Core.Config;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using System.Diagnostics;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.AccountRecords.Model;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Controls;

/// <summary>
/// “管理账号”窗口“库存”页签：显示所选账号的库存，提供筛选、编辑、异常处理和保存设置。
/// 账号切换与显示时机见 AccountRecordsInventoryViewModel.Account.cs，导入、导出与清空见 AccountRecordsInventoryViewModel.Exchange.cs。
/// </summary>
public partial class AccountRecordsInventoryViewModel : ObservableObject
{
    /// <summary>集中生成展示快照，刷新流程只负责应用结果。</summary>
    private readonly AccountRecordsInventoryRowFactory _rowFactory;
    /// <summary>只有完整加载成功的当前账号快照才可在返回页面时直接复用。</summary>
    private bool _hasSnapshot;
    /// <summary>唯一库存写入入口。</summary>
    private readonly InventoryStore _store;
    /// <summary>公共名称字典。</summary>
    private readonly InventoryCatalog _catalog;
    /// <summary>跨账号图标缓存。</summary>
    private readonly InventoryIconCache _icons;
    /// <summary>最近一次完整读取结果。</summary>
    private InventoryWorkspace _workspace = new();
    /// <summary>异步切换序号，避免旧账号结果覆盖新账号。</summary>
    private int _loadVersion;
    /// <summary>当前显示库存的账号 ID；没有选中已保存的账号时为空。</summary>
    public string? AccountId { get; private set; }
    /// <summary>显示行集合。</summary>
    public AccountRecordsInventoryRows Rows { get; } = [];
    /// <summary>上次显示分隔线的行；更新时只修改旧、新边界。</summary>
    private AccountRecordsInventoryRow? _priorBoundary;
    /// <summary>页面排序和筛选视图。</summary>
    public ICollectionView Items { get; }
    /// <summary>是否没有匹配行。</summary>
    public bool IsEmpty => !IsLoading && Items.IsEmpty;
    /// <summary>大表加载期间仅隐藏表体，账号、页签和其他页面操作继续可用。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(ShowPlaceholder))]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private bool _isLoading;
    /// <summary>加载或没有匹配行时展示占位说明。</summary>
    public bool ShowPlaceholder => IsLoading || IsEmpty;
    /// <summary>占位说明：加载中、未选中已保存的账号、没有记录，或筛选后没有匹配项。</summary>
    public string EmptyText => IsLoading ? "加载中…"
        : !HasAccount ? "保存账号后才能记录库存。"
        : Rows.Count == 0 ? "还没有库存记录，可以导入 JSON 文件，或由脚本写入。"
        : "没有符合筛选条件的物品。";
    /// <summary>各账号共用的图像缓存显示偏好。</summary>
    public bool UseImageCache => _workspace.Settings.UseImageCache;

    /// <summary>切换后重建行模型以释放旧图片引用，不删除磁盘文件。</summary>
    [RelayCommand]
    private Task ToggleImageCache() => RunDisplayAsync(async () =>
    {
        await UpdateSettingsAsync(settings => settings.UseImageCache = !settings.UseImageCache);
        OnPropertyChanged(nameof(UseImageCache));
    });
    /// <summary>无图标行的占位显示偏好。</summary>
    public bool ShowMissingIconRowNumbers => _workspace.Settings.ShowMissingIconRowNumbers;
    /// <summary>用户主动选择的过期时间列显示偏好。</summary>
    public bool ShowExpirationColumn => _workspace.Settings.ShowExpirationColumn;

    /// <summary>保存表头列选择，不根据是否有到期数据自动改变。</summary>
    [RelayCommand]
    private Task ToggleExpirationColumn() => RunDisplayAsync(async () =>
    {
        await UpdateSettingsAsync(settings => settings.ShowExpirationColumn = !settings.ShowExpirationColumn);
        OnPropertyChanged(nameof(ShowExpirationColumn));
    });

    /// <summary>保存跨账号共享的行号占位开关。</summary>
    [RelayCommand]
    private Task ToggleMissingIconRowNumbers() => RunDisplayAsync(async () =>
    {
        await UpdateSettingsAsync(settings => settings.ShowMissingIconRowNumbers = !settings.ShowMissingIconRowNumbers);
        OnPropertyChanged(nameof(ShowMissingIconRowNumbers));
    });
    /// <summary>当前账号的总项数与搜索、分类筛选后可见的项数。</summary>
    public string ItemCountText => $"共 {Rows.Count} 项，筛选后 {Items.Cast<AccountRecordsInventoryRow>().Count()} 项";
    /// <summary>是否选中了已保存的账号。</summary>
    public bool HasAccount => AccountId != null;
    /// <summary>默认显示来源名称。</summary>
    public bool PreferReadableSource => _workspace.Settings.PreferReadableSource;
    /// <summary>快照开关状态。</summary>
    public bool SnapshotsEnabled => _workspace.Settings.SnapshotsEnabled;
    /// <summary>底部事件说明、导入摘要或操作错误；空文本时隐藏提示区。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyPropertyChangedFor(nameof(ShowStatusMessage))]
    private string _status = "";
    /// <summary>是否显示提示区，不控制下方常驻项数区域。</summary>
    public bool HasStatus => !string.IsNullOrEmpty(Status) || HasNoticeCards;
    /// <summary>当前底部提示对应行。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBatchArchive))]
    [NotifyPropertyChangedFor(nameof(HasCompletedEvents))]
    private AccountRecordsInventoryRow? _noticeRow;
    /// <summary>提示打开时固定账号。</summary>
    private string? _noticeAccountId;
    /// <summary>点击固定的材料；其他状态灯的悬停不会替换此目标。</summary>
    private AccountRecordsInventoryRow? _selectedNoticeRow;

    /// <summary>只高亮实际占用底部提示的材料行。</summary>
    partial void OnNoticeRowChanged(AccountRecordsInventoryRow? oldValue, AccountRecordsInventoryRow? newValue)
    {
        if (oldValue != null) oldValue.IsNoticeActive = false;
        if (newValue != null) newValue.IsNoticeActive = true;
        if (newValue == null) RefreshNoticeCards();
    }
    /// <summary>打开阈值规则配置，首次创建禁用的示例；保存后刷新或等候分钟检查生效。</summary>
    [RelayCommand]
    private async Task EditWarningRules()
    {
        try
        {
            await AccountRecordsInteractionGate.Instance.ExecuteManualAsync(async () =>
            {
                var path = await _store.GetWarningRulesPathAsync();
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            });
        }
        catch (Exception ex) { await ThemedMessageBox.ShowAsync(AccountRecordsErrorMessages.Describe(ex), I18nService.Instance.Translate("打开 Warning 规则"), MessageBoxButton.OK); }
    }

    /// <summary>当前搜索词。</summary>
    [ObservableProperty] private string _searchText = "";
    /// <summary>完整字典中的分类，包含当前没有库存的分类。</summary>
    public ObservableCollection<AccountRecordsCategoryOption> Categories { get; } = [];
    /// <summary>批量勾选时只刷新一次。</summary>
    private bool _updatingCategories;
    /// <summary>非全选时显示蓝色漏斗。</summary>
    public bool HasCategoryFilter => Categories.Any(category => !category.IsSelected);
    /// <summary>全部类型开关，可一键全选或取消全选。</summary>
    public bool AllCategoriesSelected
    {
        get => !HasCategoryFilter;
        set
        {
            _updatingCategories = true;
            foreach (var category in Categories) category.IsSelected = value;
            _updatingCategories = false;
            CategoriesChanged();
        }
    }

    /// <summary>创建分页视图，不在构造时执行磁盘读取。</summary>
    public AccountRecordsInventoryViewModel(InventoryStore store, InventoryCatalog catalog, InventoryIconCache icons)
    {
        _store = store; _catalog = catalog; _icons = icons;
        _rowFactory = new AccountRecordsInventoryRowFactory(catalog, icons);
        Items = CollectionViewSource.GetDefaultView(Rows);
        if (Items is ListCollectionView list) list.IsLiveSorting = false;
        // 名称、类型及来源等文本列共用字典的中文排序规则，数值和时间列保持原有排序。
        Items.Culture = _catalog.TextSortCulture;
        Items.Filter = value => value is AccountRecordsInventoryRow row &&
            (!HasCategoryFilter || Categories.Any(category => category.Name == row.Category && category.IsSelected)) &&
            (row.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase) || row.Category.Contains(SearchText, StringComparison.OrdinalIgnoreCase));
        Items.SortDescriptions.Add(new SortDescription("SortValues.Prior", ListSortDirection.Descending));
        Items.SortDescriptions.Add(new SortDescription("SortValues.RecordedAt", ListSortDirection.Descending));
        Items.CollectionChanged += (_, _) => UpdatePriorSeparator();
    }

    /// <summary>筛选、排序或重载后，分别编号两个可见分区，并更新置顶分隔线。</summary>
    private void UpdatePriorSeparator()
    {
        if (IsLoading) return;
        var visible = Items.Cast<AccountRecordsInventoryRow>().ToArray();
        // 有图标的行同样计数，普通区编号不受置顶区数量影响。
        var pinnedNumber = 0;
        var regularNumber = 0;
        foreach (var row in visible)
            row.DisplayRowNumber = row.Prior ? $"{++pinnedNumber}" : $"{++regularNumber}.";
        var boundary = visible.Any(row => !row.Prior) ? visible.LastOrDefault(row => row.Prior) : null;
        if (ReferenceEquals(_priorBoundary, boundary)) return;
        if (_priorBoundary != null) _priorBoundary.ShowPriorSeparator = false;
        if (boundary != null) boundary.ShowPriorSeparator = true;
        _priorBoundary = boundary;
    }

    /// <summary>切换当前账号的置顶状态，重载后保持现有排序和筛选。</summary>
    [RelayCommand]
    private async Task TogglePrior(AccountRecordsInventoryRow? row)
    {
        if (AccountId is not { } accountId || row == null) return;
        await RunDisplayAsync(() => _store.SetPriorAsync(accountId, row.Name, !row.Prior), AccountRecordsRefreshKind.Prior);
    }

    /// <summary>立即更新关键词筛选。</summary>
    partial void OnSearchTextChanged(string value) => Filter();

    /// <summary>分钟刷新剩余天数及阈值事件，不重建库存行或清除用户固定的提示。</summary>
    [RelayCommand]
    private async Task RefreshTimeWarnings()
    {
        if (IsLoading) return;
        try
        {
            if (AccountId is not { } accountId) return;
            await _store.MaintainAsync(accountId);
            if (AccountId != accountId) return;
            await ResumeAsync(accountId);
            foreach (var row in Rows) row.RefreshTimeAndStatus();
        }
        catch (Exception ex) { Status = AccountRecordsErrorMessages.Describe(ex); }
    }
    /// <summary>统一更新全选状态、漏斗颜色和过滤结果。</summary>
    private void CategoriesChanged()
    {
        if (_updatingCategories) return;
        OnPropertyChanged(nameof(HasCategoryFilter)); OnPropertyChanged(nameof(AllCategoriesSelected));
        Filter();
    }
    /// <summary>同步完整字典分类；原选中分类全部消失时恢复全选，主动取消全选则保持。</summary>
    private void UpdateCategories(System.Collections.Generic.IEnumerable<string> categories)
    {
        var names = categories.Select(value => string.IsNullOrEmpty(value) ? "未分类" : value).Append("未分类").Distinct().OrderBy(value => value, _catalog.TextComparer).ToArray();
        if (names.SequenceEqual(Categories.Select(item => item.Name))) return;
        var previous = Categories.ToDictionary(item => item.Name, item => item.IsSelected);
        var allSelected = AllCategoriesSelected;
        var lostSelection = previous.Any(item => item.Value) && !names.Any(name => previous.TryGetValue(name, out var selected) && selected);
        _updatingCategories = true;
        try
        {
            Categories.Clear();
            foreach (var name in names)
                Categories.Add(new AccountRecordsCategoryOption(name, CategoriesChanged)
                { IsSelected = allSelected || lostSelection || previous.TryGetValue(name, out var selected) && selected });
        }
        finally { _updatingCategories = false; }
        CategoriesChanged();
    }
    /// <summary>重置为全部类型，不清除搜索词。</summary>
    [RelayCommand] private void ResetCategories() => AllCategoriesSelected = true;
    /// <summary>刷新搜索与分类过滤，并通知空状态和可见项数。</summary>
    private void Filter() { Items.Refresh(); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowPlaceholder)); OnPropertyChanged(nameof(EmptyText)); OnPropertyChanged(nameof(ItemCountText)); }

    /// <summary>首次进入时恢复偏好，不要求已选中账号。</summary>
    public async Task LoadPreferencesAsync()
    {
        _workspace.Settings = await _store.GetSettingsAsync();
        OnPropertyChanged(nameof(ShowExpirationColumn));
        OnPropertyChanged(nameof(UseImageCache));
        OnPropertyChanged(nameof(ShowMissingIconRowNumbers));
        var categories = await Task.Run(() => _catalog.Items.Values.ToArray());
        UpdateCategories(categories);
        OnPropertyChanged(nameof(PreferReadableSource)); OnPropertyChanged(nameof(SnapshotsEnabled));
    }

    /// <summary>区分并发的局部刷新，丢弃较早返回的快照。</summary>
    private int _refreshVersion;

    /// <summary>统一通知快照变更影响的显示属性和命令。</summary>
    private void NotifyWorkspaceChanged()
    {
        foreach (var property in new[] { nameof(UseImageCache), nameof(ShowExpirationColumn), nameof(ShowMissingIconRowNumbers),
            nameof(PreferReadableSource), nameof(SnapshotsEnabled), nameof(HasCompletedEvents), nameof(ShowBatchArchive),
            nameof(IsEmpty), nameof(ShowPlaceholder), nameof(EmptyText), nameof(ItemCountText) })
            OnPropertyChanged(property);
        DeleteIconCommand.NotifyCanExecuteChanged();
    }

    /// <summary>原位更新已有行；排序键仅在明确要求重新排序时更新。</summary>
    private async Task RefreshRowsAsync(AccountRecordsRefreshKind refresh = AccountRecordsRefreshKind.Content)
    {
        var accountId = AccountId;
        if (accountId == null || IsLoading) return;
        var version = _loadVersion;
        var refreshVersion = ++_refreshVersion;
        var workspace = await _store.ReadAsync(accountId, includeHistory: false);
        if (AccountId != accountId || version != _loadVersion || refreshVersion != _refreshVersion || IsLoading) return;
        var next = await _rowFactory.BuildAsync(workspace);
        if (AccountId != accountId || version != _loadVersion || refreshVersion != _refreshVersion || IsLoading) return;
        var existing = Rows.ToDictionary(row => row.Name, StringComparer.Ordinal);
        var names = next.Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
        var filterChanged = false;
        _workspace = workspace;
        foreach (var row in next)
        {
            if (existing.TryGetValue(row.Name, out var current))
            {
                filterChanged |= current.Category != row.Category;
                current.ApplySnapshot(row, refresh == AccountRecordsRefreshKind.Icons);
            }
            else Rows.Add(row);
        }
        foreach (var row in existing.Values.Where(row => !names.Contains(row.Name))) Rows.Remove(row);
        if (refresh == AccountRecordsRefreshKind.Prior)
            foreach (var row in Rows) row.SortValues.UpdatePrior(row.Prior);
        UpdateCategories(workspace.Definitions.Values);
        if (filterChanged || refresh == AccountRecordsRefreshKind.Prior) Items.Refresh();
        if (_selectedNoticeRow != null && (!Rows.Contains(_selectedNoticeRow) || !_selectedNoticeRow.HasStatusLight))
            _selectedNoticeRow = null;
        if (NoticeRow != null)
        {
            if (!Rows.Contains(NoticeRow) || !NoticeRow.HasStatusLight) CloseNotice();
            else DisplayNotice(NoticeRow);
        }
        NotifyWorkspaceChanged();
        UpdatePriorSeparator();
    }

    /// <summary>返回页面只检查总表修改时间；未变化则直接复用，不维护、不读取整表、不通知行刷新。</summary>
    public async Task ResumeAsync(string? accountId)
    {
        if (IsLoading && accountId == AccountId) return;
        if (accountId != AccountId || !_hasSnapshot)
        {
            await SelectAccountAsync(accountId);
            return;
        }
        if (accountId == null) return;
        var version = _loadVersion;
        try
        {
            var updatedAt = await _store.GetInventoryUpdatedAtAsync(accountId);
            if (AccountId == accountId && version == _loadVersion && updatedAt != _workspace.UpdatedAt) await RefreshRowsAsync();
        }
        catch (Exception ex)
        {
            if (AccountId == accountId && version == _loadVersion) Status = $"库存检查失败：{AccountRecordsErrorMessages.Describe(ex)} 当前保留上次读取的内容。";
        }
    }

    /// <summary>切换账号或主动刷新时完整加载，并丢弃过期异步读取结果。</summary>
    public async Task SelectAccountAsync(string? accountId)
    {
        var changedAccount = AccountId != accountId;
        if (changedAccount) { Rows.Clear(); _workspace = new InventoryWorkspace { Settings = _workspace.Settings }; }
        AccountId = accountId; OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(HasCompletedEvents));
        OnPropertyChanged(nameof(ShowBatchArchive));
        var version = ++_loadVersion;
        _hasSnapshot = false;
        IsLoading = accountId != null;
        Status = "";
        NoticeRow = null; _noticeAccountId = null; _selectedNoticeRow = null;
        if (accountId == null) { Rows.Clear(); OnPropertyChanged(nameof(ShowPlaceholder)); OnPropertyChanged(nameof(EmptyText)); OnPropertyChanged(nameof(ItemCountText)); return; }
        try
        {
            // 先让绑定、布局和输入完成，占位说明先于磁盘读取和建表出现。
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (version != _loadVersion) return;
            await _store.MaintainAsync(accountId);
            if (version != _loadVersion) return;
            var workspace = await _store.ReadAsync(accountId, includeHistory: false);
            var rows = await _rowFactory.BuildAsync(workspace);
            if (version != _loadVersion) return;
            _workspace = workspace;
            UpdateCategories(workspace.Definitions.Values);
            // 表体暂时隐藏；分时添加让输入持续得到处理，避免长时间占用 UI 线程。
            Rows.Clear();
            var slice = Stopwatch.StartNew();
            foreach (var row in rows)
            {
                Rows.Add(row);
                if (slice.ElapsedMilliseconds < 4) continue;
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (version != _loadVersion) return;
                slice.Restart();
            }
            _hasSnapshot = true;
            NotifyWorkspaceChanged();
            var errors = Rows.Count(row => row.StateRank == 0);
            Status = errors > 0 ? $"{errors} 项库存异常待处理，请点击状态灯查看。" : "";
            if (workspace.WarningRuleError != null) Status = $"提醒规则无效：{workspace.WarningRuleError}";
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(PreferReadableSource)); OnPropertyChanged(nameof(SnapshotsEnabled));
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
                Status = $"库存读取失败：{AccountRecordsErrorMessages.Describe(ex)}" + (Rows.Count > 0 ? " 当前保留上次读取的内容。" : "");
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
                UpdatePriorSeparator();
                OnPropertyChanged(nameof(ItemCountText));
            }
        }
    }

    /// <summary>当前提示类型在账号内至少有两条未受阻的完成事件。</summary>
    public bool HasCompletedEvents => AccountId != null && NoticeRow?.CanBatchArchive == true;
    /// <summary>仅在绿色提示中展示批量归档，且至少有两个可归档事件。</summary>
    public bool ShowBatchArchive => NoticeRow?.StateRank == 3 && HasCompletedEvents;

    /// <summary>以右键物品或底部提示为类型依据，归档当前账号内未受阻的同类完成事件。</summary>
    [RelayCommand]
    private async Task ArchiveCompletedEvents(AccountRecordsInventoryRow? row)
    {
        row ??= NoticeRow;
        if (AccountId is not { } accountId || row?.CanBatchArchive != true || row.Event == null || !Rows.Contains(row)) return;
        var kind = row.Event.Kind;
        var ids = InventoryEventPolicy.GetCompletedArchiveCandidates(_workspace.Inventory, kind).Select(item => item.Id).ToArray();
        if (ids.Length < 2) return;
        await RunManualAsync(() => _store.ArchiveCompletedEventsAsync(accountId, kind, ids));
    }
    /// <summary>在只读窗口查看字典，补充字典与来源字典可显式开启外部编辑。</summary>
    [RelayCommand]
    private async Task ViewDictionary(string kind)
    {
        var path = kind switch
        {
            "items" => Global.Absolute(@"Assets\Model\ItemV2\item.csv"),
            "user" => _store.ItemOverridesPath,
            "sources" => _store.SourcesPath,
            _ => null
        };
        if (path == null) return;
        var title = kind switch { "items" => "物品字典", "user" => "补充字典", _ => "来源字典" };
        new AccountRecordsDictionaryDialog(new AccountRecordsDictionaryViewModel(title, path, kind != "items", _catalog,
            kind == "user", kind == "user" ? _store.RestorePresetCategoriesAsync : null))
        { Owner = WindowHelper.GetDialogOwner() }.ShowDialog();
        await SelectAccountAsync(AccountId);
    }
    /// <summary>手动刷新当前账号。</summary>
    [RelayCommand] private Task Refresh() => SelectAccountAsync(AccountId);

    /// <summary>显示导入摘要；切换账号、刷新或查看事件后不再覆盖当前提示。</summary>
    public async Task ShowImportSummaryAsync(string summary)
    {
        var version = _loadVersion;
        var previous = Status;
        Status = summary;
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (version == _loadVersion && NoticeRow == null && Status == summary) Status = previous;
    }

    /// <summary>点击固定提示目标，其他材料只临时覆盖显示。</summary>
    [RelayCommand]
    private void ShowStatus(AccountRecordsInventoryRow? row)
    {
        if (row == null || IsLoading || !Rows.Contains(row)) return;
        _selectedNoticeRow = row;
        DisplayNotice(row);
    }

    /// <summary>悬停展示当前材料，保留已点选的提示目标。</summary>
    [RelayCommand]
    private void PreviewStatus(AccountRecordsInventoryRow? row)
    {
        if (row != null) DisplayNotice(row);
    }

    /// <summary>移开时恢复点选材料；尚未点选则保留最后一次悬停提示。</summary>
    [RelayCommand]
    private void EndStatusPreview()
    {
        if (_selectedNoticeRow != null) DisplayNotice(_selectedNoticeRow);
    }

    /// <summary>同步底部文本、操作目标与行高亮。</summary>
    private void DisplayNotice(AccountRecordsInventoryRow row)
    {
        if (IsLoading || !Rows.Contains(row)) return;
        NoticeRow = row; _noticeAccountId = AccountId;
        Status = AccountRecordsErrorMessages.ForDisplay(row.Event?.Message ?? row.Error?.Message ?? "");
        RefreshNoticeCards();
    }

    /// <summary>打开事件集合，跳转本身不归档；窗口内可执行已完成事件批量归档。</summary>
    [RelayCommand]
    private async Task OpenEvents(string? scope)
    {
        var accountId = scope == "all" ? AccountId : _noticeAccountId ?? AccountId;
        if (accountId == null) return;
        // 读取前固定提示目标，避免异步期间悬停变化导致定位到其他物品。
        var notice = scope == "all" ? null : NoticeRow;
        await OpenEventRecordsAsync(accountId, notice?.Name, notice?.Event?.Id);
    }

    /// <summary>读取前固定账号、物品和定位事件，避免悬停变化串到另一张卡片。</summary>
    private async Task OpenEventRecordsAsync(string accountId, string? name, string? eventId)
    {
        try
        {
            var workspace = await _store.ReadAsync(accountId);
            new AccountRecordsEventsDialog(new AccountRecordsEventsViewModel(workspace.Inventory, eventId, async (kind, ids) =>
            {
                await _store.ArchiveCompletedEventsAsync(accountId, kind, ids);
                if (AccountId == accountId) await RefreshRowsAsync();
                return (await _store.ReadAsync(accountId)).Inventory;
            }, name))
            { Owner = WindowHelper.GetDialogOwner() }.ShowDialog();
        }
        catch (Exception ex) { Status = AccountRecordsErrorMessages.Describe(ex); }
    }

    /// <summary>关闭仅收起提示和高亮；归档由独立操作执行，不改变事件状态。</summary>
    [RelayCommand]
    private void CloseNotice()
    {
        Status = ""; NoticeRow = null; _noticeAccountId = null; _selectedNoticeRow = null;
    }

    /// <summary>人工写入经统一执行入口检查；展示刷新不继续持有人工操作锁。</summary>
    private Task RunManualAsync(Func<Task> action, AccountRecordsRefreshKind refresh = AccountRecordsRefreshKind.Content) =>
        RunDisplayAsync(() => AccountRecordsInteractionGate.Instance.ExecuteManualAsync(action), refresh);

    /// <summary>执行展示操作并刷新行，不隐含人工写入权限或重新排序。</summary>
    private async Task RunDisplayAsync(Func<Task> action, AccountRecordsRefreshKind refresh = AccountRecordsRefreshKind.Content)
    {
        var accountId = AccountId;
        var version = _loadVersion;
        try
        {
            await action();
            // 账号尚未加载成功时仍可保存公共偏好，但不重复读取失败的账号。
            if (AccountId == accountId && version == _loadVersion && _hasSnapshot) await RefreshRowsAsync(refresh);
            OnPropertyChanged(nameof(PreferReadableSource)); OnPropertyChanged(nameof(SnapshotsEnabled));
        }
        catch (Exception ex) { await ThemedMessageBox.ShowAsync(AccountRecordsErrorMessages.Describe(ex), I18nService.Instance.Translate("库存"), MessageBoxButton.OK, ThemedMessageBox.MessageBoxIcon.Error); }
    }

    /// <summary>打开数量编辑；已收录名称与内置非空分类只读，用户补充分类允许修订。</summary>
    [RelayCommand] private async Task Edit(AccountRecordsInventoryRow? row)
    {
        if (AccountId == null || row == null) return;
        var accountId = AccountId;
        var editor = new AccountRecordsInventoryEditViewModel(_store, _catalog, accountId, row, _workspace.Definitions);
        var dialog = new AccountRecordsInventoryEditDialog(editor) { Owner = WindowHelper.GetDialogOwner() };
        if (dialog.ShowDialog() == true && AccountId == accountId) await RefreshRowsAsync();
    }

    /// <summary>无上报数据时也可由用户显式新增，不创建演示数据。</summary>
    [RelayCommand] private async Task Add()
    {
        if (AccountId == null) return;
        var accountId = AccountId;
        var editor = new AccountRecordsInventoryEditViewModel(_store, _catalog, accountId, null, _workspace.Definitions);
        var dialog = new AccountRecordsInventoryEditDialog(editor) { Owner = WindowHelper.GetDialogOwner() };
        if (dialog.ShowDialog() == true && AccountId == accountId) await RefreshRowsAsync();
    }

    /// <summary>展示各来源最后一次上报，不解释为获得量历史。</summary>
    [RelayCommand]
    private void ShowRecent(AccountRecordsInventoryRow? row)
    {
        if (row == null) return;
        new AccountRecordsItemDetailsDialog(new AccountRecordsItemDetailsViewModel(row, _workspace.Sources, PreferReadableSource))
        { Owner = WindowHelper.GetDialogOwner() }.ShowDialog();
    }
    /// <summary>删除单项及其快照副本，防止日后恢复时重新出现。</summary>
    [RelayCommand] private async Task Delete(AccountRecordsInventoryRow? row)
    {
        if (AccountId == null || row == null) return;
        var accountId = AccountId;
        if (await ThemedMessageBox.ShowAsync(string.Format(I18nService.Instance.Translate("删除“{0}”的库存、异常和快照中的记录？"), row.Name), I18nService.Instance.Translate("删除库存记录"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            await RunManualAsync(() => _store.DeleteItemAsync(accountId, row.Name));
    }

    /// <summary>修改前读取最新公共设置，避免加载失败或旧页面快照覆盖其他设置及保留上限。</summary>
    private async Task UpdateSettingsAsync(Action<AccountRecordsSettings> update)
    {
        _workspace.Settings = await _store.UpdateSettingsAsync(update);
    }

    /// <summary>保存供各模块共用的来源显示偏好，当前仅库存分页消费该设置。</summary>
    [RelayCommand] private Task ToggleSourceNames() => RunDisplayAsync(async () =>
    {
        await UpdateSettingsAsync(settings => settings.PreferReadableSource = !settings.PreferReadableSource);
    });

    /// <summary>开关日期快照，不删除已有快照。</summary>
    [RelayCommand] private Task ToggleSnapshots() => RunManualAsync(async () =>
    {
        await UpdateSettingsAsync(settings => settings.SnapshotsEnabled = !settings.SnapshotsEnabled);
    });

    /// <summary>编辑有明确上限的保存数量。</summary>
    [RelayCommand] private async Task SetRetention(string kind)
    {
        var snapshots = kind == "snapshots";
        var events = kind == "events";
        int previous;
        try { previous = InventoryStore.GetRetentionLimit(await _store.GetSettingsAsync(), kind); }
        catch (Exception ex)
        {
            await ThemedMessageBox.ShowAsync(AccountRecordsErrorMessages.Describe(ex), I18nService.Instance.Translate("读取保存设置"), MessageBoxButton.OK);
            return;
        }
        var prompt = events ? "每个账号保留多少条事件？（1000～50000，默认 5000）超限清理最旧的已结束记录；未解决事件保留，实际数量可能超过上限。"
            : snapshots ? "保留最近几个有记录的日期？（1～30）" : "每个物品保留几个最近来源？（1～10，含当前记录）";
        var value = PromptDialog.Prompt(prompt, I18nService.Instance.Translate("保存设置"), previous.ToString(CultureInfo.InvariantCulture));
        if (string.IsNullOrEmpty(value)) return;
        if (!int.TryParse(value, out var count) || count < (events ? 1000 : 1) || count > (events ? 50000 : snapshots ? 30 : 10))
        { await ThemedMessageBox.ShowAsync(string.Format(I18nService.Instance.Translate("保留数量须为 {0} 范围内的整数，设置尚未保存。"), (events ? "1000～50000" : snapshots ? "1～30" : "1～10")), I18nService.Instance.Translate("保存设置"), MessageBoxButton.OK); return; }
        if (count < previous)
        {
            var records = events ? "已结束事件" : snapshots ? "日期快照" : "每个物品的来源记录";
            if (await ThemedMessageBox.ShowAsync(
                    string.Format(I18nService.Instance.Translate("将{0}保留数量从 {1} 调小至 {2}，会立即清理所有账号中超出上限的旧记录。\n调大数量不会恢复已清理的记录。请先备份运行目录下的 User/Pulonia 文件夹，再继续操作。\n\n是否继续？"), records, previous, count),
                    I18nService.Instance.Translate("减少保留数量"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Warning) != MessageBoxResult.Yes)
                return;
        }
        await RunManualAsync(async () =>
        {
            _workspace.Settings = await _store.SetRetentionAsync(kind, count, previous);
        });
    }

    /// <summary>清理公共派生图片，不影响任何账号的库存。</summary>
    [RelayCommand] private async Task ClearIconCache()
    {
        if (await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("清理所有账号共用的物品图标？删除后需重新采集或手动上传，当前尚未接入图标自动重建。库存和事件记录不受影响。"),
            I18nService.Instance.Translate("清理所有图像缓存"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            await RunManualAsync(() => Task.Run(_icons.Clear), AccountRecordsRefreshKind.Icons);
    }

    /// <summary>按实际缓存文件判断删除入口；关闭图像显示或缓存损坏不影响清理。</summary>
    private bool CanDeleteIcon(AccountRecordsInventoryRow? row) => row != null && _icons.Exists(row.Name);

    /// <summary>删除单个物品图标；缓存跨账号共用，不删除库存记录。</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteIcon))]
    private async Task DeleteIcon(AccountRecordsInventoryRow? row)
    {
        if (row == null || !CanDeleteIcon(row)) return;
        if (await ThemedMessageBox.ShowAsync(string.Format(I18nService.Instance.Translate("清理“{0}”的图标缓存？所有账号共用此图标，删除后需重新采集或手动上传，当前尚未接入图标自动重建。库存记录不受影响。"), row.Name),
            I18nService.Instance.Translate("清理物品图标缓存"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            await RunManualAsync(() => Task.Run(() => _icons.Delete(row.Name)), AccountRecordsRefreshKind.Icons);
    }

    /// <summary>选择本地图片替换共享缓存；后续采集可重新生成。</summary>
    [RelayCommand]
    private async Task UploadIcon(AccountRecordsInventoryRow? row)
    {
        if (row == null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = I18nService.Instance.Translate("选择物品图标（最多 4 MiB）"), Filter = "图片|*.png;*.jpg;*.jpeg;*.webp;*.bmp", CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        await RunManualAsync(() => Task.Run(() =>
        {
            using var stream = File.OpenRead(dialog.FileName);
            if (stream.Length is <= 0 or > 4 * 1024 * 1024) throw new InvalidDataException("选择的图片为空或超过 4 MiB，未保存。");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            _icons.Store(row.Name, bytes);
        }), AccountRecordsRefreshKind.Icons);
    }
}
