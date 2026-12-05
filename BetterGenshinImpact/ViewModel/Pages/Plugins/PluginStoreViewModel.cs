using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Service.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 插件页“商店”标签：商店源选择、搜索、分类筛选、加载与离线状态、商店卡片列表。见 Docs/design/plugin-store.md 第 2.1 节。
/// </summary>
public sealed partial class PluginStoreViewModel : ObservableObject
{
    /// <summary>
    /// 插件商店。
    /// </summary>
    private readonly PluginStoreService _store;

    /// <summary>
    /// 插件宿主。
    /// </summary>
    private readonly PluginManager _manager;

    /// <summary>
    /// 安装流程。
    /// </summary>
    private readonly PluginInstallFlow _installFlow;

    /// <summary>
    /// 远程图片服务。
    /// </summary>
    private readonly IRemoteImageService _images;

    /// <summary>
    /// 商店源管理对话框。
    /// </summary>
    private readonly IPluginStoreSourcesDialog _sourcesDialog;

    /// <summary>
    /// 当前索引中的全部插件卡片，按标识索引；刷新同一个源时复用，保留进行中的下载。
    /// </summary>
    private Dictionary<string, StorePluginItemViewModel> _items = new(StringComparer.Ordinal);

    /// <summary>
    /// 搜索文字。
    /// </summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>
    /// 选中的分类。
    /// </summary>
    [ObservableProperty]
    private StoreCategoryFilter? _selectedCategory;

    /// <summary>
    /// 是否有卡片正在下载或安装；期间不能切换商店源。
    /// </summary>
    [ObservableProperty]
    private bool _isAnyBusy;

    /// <summary>
    /// 创建商店标签。
    /// </summary>
    internal PluginStoreViewModel(PluginStoreService store, PluginManager manager, PluginInstallFlow installFlow,
        IRemoteImageService images, IPluginStoreSourcesDialog sourcesDialog)
    {
        _store = store;
        _manager = manager;
        _installFlow = installFlow;
        _images = images;
        _sourcesDialog = sourcesDialog;
        _store.PropertyChanged += OnStorePropertyChanged;
        _store.IndexChanged += (_, _) => Rebuild();
        Rebuild();
    }

    /// <summary>
    /// 卡片集合变化（切换源、刷新完成）。插件页据此重新关联已安装插件。
    /// </summary>
    public event EventHandler? ItemsChanged;

    /// <summary>
    /// 全部商店源。
    /// </summary>
    public ObservableCollection<PluginStoreSource> Sources => _store.Sources;

    /// <summary>
    /// 当前商店源；选择后切换并拉取索引。
    /// </summary>
    public PluginStoreSource SelectedSource
    {
        get => _store.CurrentSource;
        set
        {
            if (value is not null && !IsAnyBusy)
            {
                _store.SelectSource(value);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 分类筛选项，第一项为“全部”。
    /// </summary>
    public ObservableCollection<StoreCategoryFilter> Categories { get; } = [];

    /// <summary>
    /// 筛选后显示的卡片。
    /// </summary>
    public ObservableCollection<StorePluginItemViewModel> Items { get; } = [];

    /// <summary>
    /// 是否正在拉取索引。
    /// </summary>
    public bool IsLoading => _store.IsLoading;

    /// <summary>
    /// 是否显示首次加载的进度环：正在拉取且还没有任何内容。
    /// </summary>
    public bool ShowInitialLoading => _store.IsLoading && _store.Index is null;

    /// <summary>
    /// 是否显示错误：拉取失败。
    /// </summary>
    public bool HasError => !string.IsNullOrEmpty(_store.Error) && !_store.IsLoading;

    /// <summary>
    /// 错误说明；有离线数据时说明正在显示离线数据。
    /// </summary>
    public string ErrorText => _store.Index is null
        ? _store.Error ?? string.Empty
        : F("{0}\n当前显示的是上次获取的数据。", _store.Error);

    /// <summary>
    /// 当前源是否为第三方源，显示审核提示。
    /// </summary>
    public bool IsThirdParty => _store.IsThirdParty;

    /// <summary>
    /// 右上角的更新时间，如“更新于 12-04 10:20”“离线数据，更新于 …”。
    /// </summary>
    public string StatusText => _store.LastUpdated is not { } time
        ? string.Empty
        : _store.IsOffline
            ? F("离线数据，更新于 {0:MM-dd HH:mm}", time.LocalDateTime)
            : F("更新于 {0:MM-dd HH:mm}", time.LocalDateTime);

    /// <summary>
    /// 是否显示“没有匹配的插件”：已有索引但筛选后为空。
    /// </summary>
    public bool IsEmpty => _store.Index is not null && Items.Count == 0;

    /// <summary>
    /// 是否可以切换商店源：没有进行中的下载。
    /// </summary>
    public bool CanSwitchSource => !IsAnyBusy;

    /// <summary>
    /// 按标识查找当前索引中的卡片。
    /// </summary>
    public StorePluginItemViewModel? Find(string pluginId) => _items.GetValueOrDefault(pluginId);

    /// <summary>
    /// 按已安装插件刷新所有卡片的状态。
    /// </summary>
    public void RefreshStates()
    {
        foreach (var item in _items.Values)
        {
            item.Refresh();
        }
    }

    /// <summary>
    /// 重新拉取当前源的索引。
    /// </summary>
    [RelayCommand]
    private Task RefreshAsync() => _store.RefreshAsync(force: true);

    /// <summary>
    /// 打开商店源管理对话框。
    /// </summary>
    [RelayCommand]
    private void ManageSources()
    {
        _sourcesDialog.Show(new PluginStoreSourcesViewModel(_store, () => IsAnyBusy));
        OnPropertyChanged(nameof(SelectedSource));
    }

    /// <summary>
    /// 搜索文字变化时重新筛选。
    /// </summary>
    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <summary>
    /// 分类变化时重新筛选。
    /// </summary>
    partial void OnSelectedCategoryChanged(StoreCategoryFilter? value) => ApplyFilter();

    /// <summary>
    /// 是否有进行中的下载变化时通知源选择是否可用。
    /// </summary>
    partial void OnIsAnyBusyChanged(bool value) => OnPropertyChanged(nameof(CanSwitchSource));

    /// <summary>
    /// 按当前索引重建卡片和分类；同一标识的卡片复用。
    /// </summary>
    private void Rebuild()
    {
        // 1. 卡片
        var index = _store.Index;
        var items = new Dictionary<string, StorePluginItemViewModel>(StringComparer.Ordinal);
        foreach (var plugin in index?.Plugins ?? [])
        {
            if (_items.TryGetValue(plugin.Id, out var item))
            {
                item.Update(plugin, _store.CurrentSource);
            }
            else
            {
                item = new StorePluginItemViewModel(plugin, _store.CurrentSource, _manager, _installFlow, _images);
                item.PropertyChanged += OnItemPropertyChanged;
            }

            items[plugin.Id] = item;
        }

        // 下载中的卡片不在新索引中时保留跟踪，直到完成；其余停止跟踪
        foreach (var (id, old) in _items)
        {
            if (!items.ContainsKey(id) && !old.IsBusy)
            {
                old.PropertyChanged -= OnItemPropertyChanged;
            }
        }

        _items = items;

        // 2. 分类：保留原来选中的分类
        var selectedId = SelectedCategory?.Id;
        Categories.Clear();
        Categories.Add(new StoreCategoryFilter(string.Empty, T("全部")));
        foreach (var category in index?.Categories ?? [])
        {
            if ((index?.Plugins ?? []).Any(p => p.Categories.Contains(category.Id)))
            {
                Categories.Add(new StoreCategoryFilter(category.Id, category.Name));
            }
        }

        SelectedCategory = Categories.FirstOrDefault(c => c.Id == selectedId) ?? Categories[0];
        ApplyFilter();
        UpdateBusy();
        ItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 按搜索文字和分类筛选卡片，保持索引中的顺序。
    /// </summary>
    private void ApplyFilter()
    {
        var keyword = SearchText.Trim();
        var category = SelectedCategory?.Id;
        Items.Clear();
        foreach (var item in _items.Values)
        {
            var plugin = item.Plugin;
            if (!string.IsNullOrEmpty(category) && !plugin.Categories.Contains(category))
            {
                continue;
            }

            if (keyword.Length > 0
                && !plugin.Name.Contains(keyword, StringComparison.CurrentCultureIgnoreCase)
                && !plugin.Summary.Contains(keyword, StringComparison.CurrentCultureIgnoreCase)
                && !plugin.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                && !plugin.Authors.Any(a => a.Contains(keyword, StringComparison.CurrentCultureIgnoreCase)))
            {
                continue;
            }

            Items.Add(item);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>
    /// 卡片的进行状态变化时更新 <see cref="IsAnyBusy"/>。
    /// </summary>
    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StorePluginItemViewModel.IsBusy))
        {
            UpdateBusy();
            // 不在当前索引中的卡片完成后停止跟踪
            if (sender is StorePluginItemViewModel { IsBusy: false } item && !_items.ContainsValue(item))
            {
                item.PropertyChanged -= OnItemPropertyChanged;
            }
        }
    }

    /// <summary>
    /// 重新计算是否有进行中的下载。
    /// </summary>
    private void UpdateBusy() => IsAnyBusy = _items.Values.Any(i => i.IsBusy);

    /// <summary>
    /// 商店状态变化时通知依赖它的属性。
    /// </summary>
    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(SelectedSource));
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(ShowInitialLoading));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(IsThirdParty));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsEmpty));
    }
}

/// <summary>
/// 商店的分类筛选项。
/// </summary>
/// <param name="Id">分类标识，“全部”为空字符串。</param>
/// <param name="Name">显示名称。</param>
public sealed record StoreCategoryFilter(string Id, string Name);
