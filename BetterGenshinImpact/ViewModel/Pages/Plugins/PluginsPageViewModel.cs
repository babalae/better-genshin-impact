using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Pluggables;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 插件页：“已安装”和“商店”两个标签，以及两者共用的插件详情页。
/// 功能选择不再单独列出，放在插件详情页中，只列该插件提供的能力。
/// 设计见 Docs/design/plugin-store.md 第 2 节，插件宿主见 Docs/design/plugin-system.md 第 13 节。
/// </summary>
public sealed partial class PluginsPageViewModel : ViewModel
{
    /// <summary>
    /// “已安装”标签的序号。
    /// </summary>
    private const int InstalledTabIndex = 0;

    /// <summary>
    /// “商店”标签的序号。
    /// </summary>
    private const int StoreTabIndex = 1;

    /// <summary>
    /// 插件宿主。
    /// </summary>
    private readonly PluginManager _manager;

    /// <summary>
    /// 可插拔能力注册表。
    /// </summary>
    private readonly PluggableRegistry _registry;

    /// <summary>
    /// 插件商店。
    /// </summary>
    private readonly PluginStoreService _store;

    /// <summary>
    /// 插件配置：权限提示是否已关闭。
    /// </summary>
    private readonly PluginConfig _config;

    /// <summary>
    /// 远程图片服务。
    /// </summary>
    private readonly IRemoteImageService _images;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger<PluginsPageViewModel> _logger;

    /// <summary>
    /// 插件设置弹窗，交给每个插件项使用。
    /// </summary>
    private readonly IPluginSettingsDialogs _settingsDialogs;

    /// <summary>
    /// 安装流程。
    /// </summary>
    private readonly PluginInstallFlow _installFlow;

    /// <summary>
    /// 按插件条目复用插件项，避免重复订阅条目的变化。
    /// </summary>
    private readonly Dictionary<PluginEntry, InstalledPluginItemViewModel> _items = [];

    /// <summary>
    /// 是否已经进入过插件页，第一次进入时按是否有插件选择默认标签。
    /// </summary>
    private bool _visited;

    /// <summary>
    /// 是否没有任何插件。
    /// </summary>
    [ObservableProperty]
    private bool _hasNoPlugins;

    /// <summary>
    /// 是否正在从文件安装或卸载。
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// 选中的标签：0 为已安装，1 为商店。
    /// </summary>
    [ObservableProperty]
    private int _selectedTabIndex;

    /// <summary>
    /// 打开的详情页，没有时为 null。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen))]
    private PluginDetailViewModel? _detail;

    /// <summary>
    /// 有更新的已安装插件数量。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdates), nameof(UpdateSummaryText))]
    private int _updateCount;

    /// <summary>
    /// 创建插件页 ViewModel。
    /// </summary>
    public PluginsPageViewModel(PluginManager manager, PluggableRegistry registry, PluginStoreService store, AllConfig config,
        IPluginSettingsDialogs settingsDialogs, IPluginStoreSourcesDialog sourcesDialog, PatchPluginsViewModel patches,
        IRemoteImageService images, ILogger<PluginsPageViewModel> logger)
    {
        Patches = patches;
        _manager = manager;
        _registry = registry;
        _store = store;
        _config = config.PluginConfig;
        _settingsDialogs = settingsDialogs;
        _images = images;
        _logger = logger;
        _installFlow = new PluginInstallFlow(manager, registry, store, patches, logger);

        // 每项可插拔能力一个选择控件，自己订阅注册表的变化；详情页按插件提供的能力取用
        Pluggables = new ObservableCollection<PluggableItemViewModel>(
            registry.All.Select(descriptor => new PluggableItemViewModel(registry, descriptor)));
        Store = new PluginStoreViewModel(store, manager, _installFlow, images, sourcesDialog);
        Store.ItemsChanged += (_, _) => LinkStoreItems();

        // 实现增减、选择变化时刷新“用于 …”；事件可能来自任意线程。插件页是单例，订阅随进程结束
        _registry.Changed += (_, _) => _ = Application.Current?.Dispatcher.InvokeAsync(RefreshUsage);
        _manager.Plugins.CollectionChanged += (_, _) => RebuildPlugins();
        RebuildPlugins();
    }

    /// <summary>
    /// 每项可插拔能力的选择控件，详情页的“功能”按插件提供的能力从中取用。
    /// </summary>
    public ObservableCollection<PluggableItemViewModel> Pluggables { get; }

    /// <summary>
    /// 已安装的插件。
    /// </summary>
    public ObservableCollection<InstalledPluginItemViewModel> Plugins { get; } = [];

    /// <summary>
    /// “商店”标签。
    /// </summary>
    public PluginStoreViewModel Store { get; }

    /// <summary>
    /// 补丁插件的安全模式提示和处理。
    /// </summary>
    public PatchPluginsViewModel Patches { get; }

    /// <summary>
    /// 是否可以安装、卸载插件，以及使用商店（只有主实例可以）。
    /// </summary>
    public bool CanManagePackages => _manager.CanManagePackages;

    /// <summary>
    /// 是否打开了详情页。
    /// </summary>
    public bool IsDetailOpen => Detail is not null;

    /// <summary>
    /// 是否显示权限提示条。
    /// </summary>
    public bool ShowPermissionTip
    {
        get => !_config.PermissionTipDismissed;
        set
        {
            _config.PermissionTipDismissed = !value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 是否有已安装插件可以更新。
    /// </summary>
    public bool HasUpdates => UpdateCount > 0;

    /// <summary>
    /// 可更新数量的说明。
    /// </summary>
    public string UpdateSummaryText => F("{0} 个插件可更新", UpdateCount);

    /// <summary>
    /// 进入插件页时重新扫描插件目录，并在后台检查商店（距上次超过 1 小时才请求）。第一次进入时，没有插件则打开商店。
    /// </summary>
    public override void OnNavigatedTo()
    {
        Refresh();
        if (!_visited)
        {
            _visited = true;
            SelectedTabIndex = HasNoPlugins && CanManagePackages ? StoreTabIndex : InstalledTabIndex;
        }

        if (CanManagePackages)
        {
            _ = _store.RefreshAsync(force: false);
        }
    }

    /// <summary>
    /// 重新扫描插件目录，并刷新功能选择。
    /// </summary>
    [RelayCommand]
    private void Refresh()
    {
        _manager.Refresh();
        foreach (var pluggable in Pluggables)
        {
            pluggable.Refresh();
        }

        RefreshUsage();
    }

    /// <summary>
    /// 重新拉取商店索引，检查已安装插件的更新。
    /// </summary>
    [RelayCommand]
    private Task CheckUpdatesAsync() => _store.RefreshAsync(force: true);

    /// <summary>
    /// 打开插件目录，不存在时创建。
    /// </summary>
    [RelayCommand]
    private void OpenPluginsDirectory()
    {
        try
        {
            Directory.CreateDirectory(_manager.PluginsDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_manager.PluginsDirectory}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e)
        {
            _ = ThemedMessageBox.ErrorAsync(F("无法打开插件目录：{0}", e.Message), T("插件"));
        }
    }

    /// <summary>
    /// 从本地 zip 或 nupkg 安装插件。
    /// </summary>
    [RelayCommand]
    private async Task InstallFromFileAsync()
    {
        IsBusy = true;
        try
        {
            if (await _installFlow.InstallFromFileAsync())
            {
                SelectedTabIndex = InstalledTabIndex;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 打开插件详情：参数为已安装插件或商店插件，两边的信息合并显示。
    /// </summary>
    [RelayCommand]
    private void OpenDetail(object? parameter)
    {
        var id = parameter switch
        {
            InstalledPluginItemViewModel installed => installed.Id,
            StorePluginItemViewModel storeItem => storeItem.Id,
            _ => null,
        };
        if (id is null)
        {
            return;
        }

        Detail?.Detach();
        Detail = new PluginDetailViewModel(FindInstalled(id), Store.Find(id), _store, _images,
            pluggableId => Pluggables.FirstOrDefault(p => p.Descriptor.Id == pluggableId));
        _ = Detail.LoadAsync();
    }

    /// <summary>
    /// 关闭详情，回到列表。
    /// </summary>
    [RelayCommand]
    private void CloseDetail()
    {
        Detail?.Detach();
        Detail = null;
    }

    /// <summary>
    /// 卸载插件：确认后停用并删除，已加载的插件在下次启动时删除文件。插件数据保留。
    /// </summary>
    private async Task UninstallAsync(InstalledPluginItemViewModel item)
    {
        var dataDirectory = Global.Absolute(Path.Combine("User", "PluginData", item.Id));
        if (await ThemedMessageBox.QuestionAsync(
                F("确定卸载插件“{0}”吗？\n\n插件的数据保留在 {1}，重新安装后恢复。", item.Name, dataDirectory),
                T("卸载插件")) != MessageBoxResult.Yes)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (await _manager.UninstallAsync(item.Entry))
            {
                await ThemedMessageBox.InformationAsync(T("插件已停用，文件将在下次启动 BetterGI 时删除。"), T("卸载插件"));
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "卸载插件 {Id} 失败", item.Id);
            await ThemedMessageBox.ErrorAsync(F("卸载插件失败：{0}", e.Message), T("卸载插件"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 按插件宿主的列表同步插件项：复用已有项，移除的项停止跟踪。然后关联商店条目、刷新商店卡片状态和详情页。
    /// </summary>
    private void RebuildPlugins()
    {
        foreach (var removed in _items.Keys.Except(_manager.Plugins).ToList())
        {
            _items[removed].PropertyChanged -= OnPluginItemPropertyChanged;
            _items[removed].Detach();
            _items.Remove(removed);
        }

        Plugins.Clear();
        foreach (var entry in _manager.Plugins)
        {
            if (!_items.TryGetValue(entry, out var item))
            {
                item = new InstalledPluginItemViewModel(entry, _manager, _registry, _installFlow, _settingsDialogs, Patches, _images,
                    UninstallAsync);
                item.PropertyChanged += OnPluginItemPropertyChanged;
                _items[entry] = item;
            }

            Plugins.Add(item);
        }

        HasNoPlugins = Plugins.Count == 0;
        LinkStoreItems();
    }

    /// <summary>
    /// 为每个已安装插件关联当前商店源中的同一插件（用于更新和封面），刷新商店卡片状态、可更新数量和详情页。
    /// </summary>
    private void LinkStoreItems()
    {
        foreach (var item in Plugins)
        {
            item.StoreItem = Store.Find(item.Id);
        }

        Store.RefreshStates();
        UpdateCount = Plugins.Count(p => p.HasUpdate);
        if (Detail is { } detail)
        {
            detail.Installed = FindInstalled(detail.Id);
            detail.StoreItem = Store.Find(detail.Id);
            // 插件已卸载且不在当前商店源中，详情已没有内容可显示
            if (detail.Installed is null && detail.StoreItem is null)
            {
                CloseDetail();
            }
        }
    }

    /// <summary>
    /// 已安装插件的状态、版本或更新状态变化时，刷新商店卡片状态和可更新数量。
    /// </summary>
    private void OnPluginItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InstalledPluginItemViewModel.StatusText) or nameof(InstalledPluginItemViewModel.VersionText))
        {
            Store.Find(((InstalledPluginItemViewModel)sender!).Id)?.Refresh();
        }

        if (e.PropertyName is nameof(InstalledPluginItemViewModel.HasUpdate))
        {
            UpdateCount = Plugins.Count(p => p.HasUpdate);
        }
    }

    /// <summary>
    /// 刷新每个已安装插件是否正被使用。
    /// </summary>
    private void RefreshUsage()
    {
        foreach (var item in Plugins)
        {
            item.RefreshUsage();
        }
    }

    /// <summary>
    /// 按标识查找已安装插件项（不含已卸载的）。
    /// </summary>
    private InstalledPluginItemViewModel? FindInstalled(string id)
        => Plugins.FirstOrDefault(p => p.Id == id && p.Entry.State != PluginState.Uninstalled);
}
