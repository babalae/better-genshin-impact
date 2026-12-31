using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Pluggables;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 已安装插件卡片的状态类别，决定状态圆点和文字的颜色。
/// </summary>
public enum PluginStatusKind
{
    /// <summary>
    /// 未启用，或已启用但没有被使用。
    /// </summary>
    Neutral,

    /// <summary>
    /// 已启用且正在被使用。
    /// </summary>
    Active,

    /// <summary>
    /// 不兼容、加载失败、标识重复。
    /// </summary>
    Warning,
}

/// <summary>
/// 插件页“已安装”中的一项：显示插件信息与状态（含是否正被使用），启用开关直接启用或停用插件；
/// 当前商店源中有更新时经 <see cref="StoreItem"/> 更新。
/// </summary>
public sealed partial class InstalledPluginItemViewModel : ObservableObject
{
    /// <summary>
    /// 插件宿主。
    /// </summary>
    private readonly PluginManager _manager;

    /// <summary>
    /// 可插拔能力注册表，用于显示插件提供的功能和是否正被使用。
    /// </summary>
    private readonly PluggableRegistry _registry;

    /// <summary>
    /// 安装流程，启用后询问是否使用插件提供的实现。
    /// </summary>
    private readonly PluginInstallFlow _installFlow;

    /// <summary>
    /// 远程图片服务，没有本地封面时使用商店封面。
    /// </summary>
    private readonly IRemoteImageService _images;

    /// <summary>
    /// 卸载插件，由插件页执行（确认、提示）。
    /// </summary>
    private readonly Func<InstalledPluginItemViewModel, Task> _uninstall;

    /// <summary>
    /// 正在按插件状态刷新开关，期间的开关变化不触发启用或停用。
    /// </summary>
    private bool _syncing;

    /// <summary>
    /// 启用开关。
    /// </summary>
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>
    /// 是否正在启用或停用。
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// 当前商店源中的同一插件，没有时为 null。由插件页在索引变化时设置。
    /// </summary>
    [ObservableProperty]
    private StorePluginItemViewModel? _storeItem;

    /// <summary>
    /// 正在使用该插件实现的可插拔能力名称，用“、”连接；没有时为空。
    /// </summary>
    [ObservableProperty]
    private string _usageText = string.Empty;

    /// <summary>
    /// 插件设置弹窗。
    /// </summary>
    private readonly IPluginSettingsDialogs _settingsDialogs;

    /// <summary>
    /// 补丁插件启用、停用后询问是否重启。
    /// </summary>
    private readonly PatchPluginsViewModel _patches;

    /// <summary>
    /// 创建插件项。
    /// </summary>
    /// <param name="entry">插件条目。</param>
    /// <param name="manager">插件宿主。</param>
    /// <param name="registry">可插拔能力注册表。</param>
    /// <param name="installFlow">安装流程。</param>
    /// <param name="settingsDialogs">插件设置弹窗。</param>
    /// <param name="patches">补丁插件的重启与安全模式。</param>
    /// <param name="images">远程图片服务。</param>
    /// <param name="uninstall">卸载插件。</param>
    public InstalledPluginItemViewModel(PluginEntry entry, PluginManager manager, PluggableRegistry registry,
        PluginInstallFlow installFlow, IPluginSettingsDialogs settingsDialogs, PatchPluginsViewModel patches,
        IRemoteImageService images, Func<InstalledPluginItemViewModel, Task> uninstall)
    {
        Entry = entry;
        _manager = manager;
        _registry = registry;
        _installFlow = installFlow;
        _settingsDialogs = settingsDialogs;
        _patches = patches;
        _images = images;
        _uninstall = uninstall;
        Artwork = new PluginArtwork(entry.Manifest.Id, entry.Manifest.Name);
        Entry.PropertyChanged += OnEntryPropertyChanged;
        SyncFromEntry();
        _ = LoadArtworkAsync();
    }

    /// <summary>
    /// 插件条目。
    /// </summary>
    public PluginEntry Entry { get; }

    /// <summary>
    /// 封面与图标。
    /// </summary>
    public PluginArtwork Artwork { get; }

    /// <summary>
    /// 插件名称。
    /// </summary>
    public string Name => Entry.Manifest.Name;

    /// <summary>
    /// 插件标识。
    /// </summary>
    public string Id => Entry.Manifest.Id;

    /// <summary>
    /// 版本与作者。
    /// </summary>
    public string VersionText => Entry.Manifest.Authors.Count == 0
        ? Entry.Manifest.Version
        : $"{Entry.Manifest.Version} · {string.Join("、", Entry.Manifest.Authors)}";

    /// <summary>
    /// 插件说明。
    /// </summary>
    public string Description => Entry.Manifest.Description;

    /// <summary>
    /// 是否为补丁插件，卡片上显示“补丁”标记。
    /// </summary>
    public bool IsPatch => Entry.Manifest.Patch;

    /// <summary>
    /// 状态文字。已启用时说明是否正被使用；补丁插件刚启用或停用时说明重启后生效。
    /// </summary>
    public string StatusText
    {
        get
        {
            var text = Entry.State switch
            {
                PluginState.Enabled when UsageText.Length > 0 => F("已启用 · 用于 {0}", UsageText),
                PluginState.Enabled when Entry.Implementations.Count > 0 => T("已启用 · 未被使用"),
                PluginState.Enabled => T("已启用"),
                PluginState.Disabling => T("正在停用，等待进行中的调用结束"),
                PluginState.Incompatible => F("不兼容：{0}", Entry.Error),
                PluginState.LoadFailed => F("加载失败：{0}", Entry.Error),
                PluginState.Duplicate => F("标识重复：{0}", Entry.Error),
                PluginState.Suspended => T("安全模式，本次没有加载"),
                PluginState.Uninstalled => T("已卸载，文件将在下次启动时删除"),
                _ when IsPatch && Entry.IsEnabledInConfig => T("重启后启用"),
                _ => T("未启用"),
            };
            if (IsPatch && Entry is { State: PluginState.Enabled, IsEnabledInConfig: false })
            {
                text = F("{0} · 重启后停用", text);
            }

            return Entry.PendingVersion is { } pending ? F("{0} · 重启后更新到 {1}", text, pending) : text;
        }
    }

    /// <summary>
    /// 状态类别，决定颜色。
    /// </summary>
    public PluginStatusKind StatusKind => IsProblem || Entry.State == PluginState.Suspended ? PluginStatusKind.Warning
        : Entry.State == PluginState.Enabled && UsageText.Length > 0 ? PluginStatusKind.Active
        : PluginStatusKind.Neutral;

    /// <summary>
    /// 状态是否表示有问题，界面用醒目颜色显示。
    /// </summary>
    public bool IsProblem => Entry.State is PluginState.Incompatible or PluginState.LoadFailed or PluginState.Duplicate;

    /// <summary>
    /// 开关是否可用。
    /// </summary>
    public bool CanToggle => !IsBusy && Entry.State is PluginState.Disabled or PluginState.Enabled or PluginState.LoadFailed
        or PluginState.Suspended;

    /// <summary>
    /// 是否可以卸载。
    /// </summary>
    public bool CanUninstall => _manager.CanManagePackages && !IsBusy && Entry.State is not (PluginState.Disabling or PluginState.Uninstalled);

    /// <summary>
    /// 插件提供实现的可插拔能力标识，按首次出现的顺序排列。插件启用过才知道。
    /// </summary>
    public IReadOnlyList<string> PluggableIds => Entry.Implementations.Select(i => i.PluggableId).Distinct().ToList();

    /// <summary>
    /// 插件是否只提供界面语言或游戏语言：语言在设置页选择。
    /// </summary>
    public bool IsLanguageOnly => Entry.Implementations.Count == 0 && (Entry.UiLanguages.Count > 0 || Entry.GameLanguages.Count > 0);

    /// <summary>
    /// 插件提供的功能，按可插拔能力列出实现名称，界面语言、游戏语言各单独列为一项。
    /// </summary>
    public string ImplementationsText
    {
        get
        {
            var parts = Entry.Implementations
                .GroupBy(i => i.PluggableId)
                .Select(g => $"{GetPluggableName(g.Key)}（{string.Join("、", g.Select(i => i.DisplayName))}）")
                .ToList();
            if (Entry.UiLanguages.Count > 0)
            {
                parts.Add(F("界面语言（{0}）", string.Join("、", Entry.UiLanguages.Select(l => l.DisplayName))));
            }

            if (Entry.GameLanguages.Count > 0)
            {
                parts.Add(F("游戏语言（{0}）", string.Join("、", Entry.GameLanguages.Select(l => l.DisplayName))));
            }

            // 补丁插件可以只修改主程序代码，不提供任何实现
            return parts.Count > 0 ? string.Join("；", parts)
                : IsPatch ? T("修改 BetterGI 的内部代码")
                : T("启用后显示");
        }
    }

    /// <summary>
    /// 是否有可打开的主页。
    /// </summary>
    public bool HasHomepage => TryGetHomepage(out _);

    /// <summary>
    /// 是否显示“设置”按钮：插件声明了设置界面且未被卸载。插件程序集加载（第一次启用）之后才能知道有没有设置界面。
    /// </summary>
    public bool HasSettings => Entry.Runtime?.SettingsViewModelType is not null && Entry.State != PluginState.Uninstalled;

    /// <summary>
    /// 当前商店源中是否有更新。
    /// </summary>
    public bool HasUpdate => StoreItem is { State: StorePluginState.Update };

    /// <summary>
    /// 封面右上角的角标，如“可更新 1.2.0”；没有更新时为空。
    /// </summary>
    public string UpdateBadgeText => HasUpdate ? F("可更新 {0}", StoreItem!.InstallableVersion?.Version) : string.Empty;

    /// <summary>
    /// 是否可以从这里更新：有更新、主实例、没有在更新中。
    /// </summary>
    public bool CanUpdate => HasUpdate && StoreItem!.CanInstall;

    /// <summary>
    /// 是否正在更新（下载或安装）。
    /// </summary>
    public bool IsUpdating => StoreItem is { IsBusy: true };

    /// <summary>
    /// 停止跟踪插件条目的变化。插件项被移除时调用。
    /// </summary>
    public void Detach()
    {
        Entry.PropertyChanged -= OnEntryPropertyChanged;
        StoreItem = null;
    }

    /// <summary>
    /// 按注册表重新计算插件是否正被使用。注册表变化时由插件页在界面线程调用。
    /// </summary>
    public void RefreshUsage()
    {
        UsageText = Entry.State != PluginState.Enabled
            ? string.Empty
            : string.Join("、", PluggableIds
                .Where(id => _registry.GetSelection(id).Effective.PluginId == Id)
                .Select(GetPluggableName));
    }

    /// <summary>
    /// 加载封面和图标：插件目录内的文件优先，其次是当前商店源中的图片。
    /// </summary>
    public Task LoadArtworkAsync()
        => Artwork.LoadAsync(_images, Entry.Directory, Entry.Manifest.Cover, Entry.Manifest.Icon,
            StoreItem?.Plugin.Cover, StoreItem?.Plugin.Icon);

    /// <summary>
    /// 打开插件目录。
    /// </summary>
    [RelayCommand]
    private void OpenDirectory()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Entry.Directory}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e)
        {
            _ = ThemedMessageBox.ErrorAsync(F("无法打开目录：{0}", e.Message), T("插件"));
        }
    }

    /// <summary>
    /// 在弹窗中打开插件设置。每次打开用插件服务容器新建设置 VM（构造函数可以注入插件上下文），读到的是已保存的设置；
    /// 窗口关闭后释放实现了 IDisposable 的 VM。
    /// </summary>
    [RelayCommand]
    private void OpenSettings()
    {
        if (!HasSettings || Entry.Runtime is not { SettingsViewModelType: { } vmType } runtime)
        {
            return;
        }

        object settingsViewModel;
        try
        {
            settingsViewModel = ActivatorUtilities.CreateInstance(runtime.Services, vmType);
        }
        catch (Exception e)
        {
            _ = ThemedMessageBox.ErrorAsync(F("无法打开插件“{0}”的设置：{1}", Name, e.GetBaseException().Message), T("插件设置"));
            return;
        }

        try
        {
            _settingsDialogs.Show(Name, settingsViewModel);
        }
        finally
        {
            (settingsViewModel as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// 在浏览器中打开插件主页。
    /// </summary>
    [RelayCommand]
    private void OpenHomepage()
    {
        if (!TryGetHomepage(out var uri))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e)
        {
            _ = ThemedMessageBox.ErrorAsync(F("无法打开主页：{0}", e.Message), T("插件"));
        }
    }

    /// <summary>
    /// 卸载插件，确认和提示由插件页处理。
    /// </summary>
    [RelayCommand]
    private Task UninstallAsync() => CanUninstall ? _uninstall(this) : Task.CompletedTask;

    /// <summary>
    /// 更新到当前商店源中的可安装版本，进度显示在商店卡片和这里。
    /// </summary>
    [RelayCommand]
    private Task UpdateAsync() => CanUpdate ? StoreItem!.InstallCommand.ExecuteAsync(null) : Task.CompletedTask;

    /// <summary>
    /// 开关被用户切换时启用或停用插件。
    /// </summary>
    partial void OnIsEnabledChanged(bool value)
    {
        if (!_syncing)
        {
            _ = ApplyEnabledAsync(value);
        }
    }

    /// <summary>
    /// 是否正在启用或停用变化时，刷新依赖它的按钮状态。
    /// </summary>
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanToggle));
        OnPropertyChanged(nameof(CanUninstall));
    }

    /// <summary>
    /// 使用情况变化时刷新状态文字。
    /// </summary>
    partial void OnUsageTextChanged(string value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
    }

    /// <summary>
    /// 换了商店条目时改为跟踪新条目的状态，并重新加载图片（本地没有封面时使用商店封面）。
    /// </summary>
    partial void OnStoreItemChanged(StorePluginItemViewModel? oldValue, StorePluginItemViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnStoreItemPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnStoreItemPropertyChanged;
        }

        NotifyUpdateState();
        _ = LoadArtworkAsync();
    }

    /// <summary>
    /// 商店条目的状态或进行状态变化时刷新更新相关的显示。
    /// </summary>
    private void OnStoreItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StorePluginItemViewModel.State) or nameof(StorePluginItemViewModel.IsBusy)
            or nameof(StorePluginItemViewModel.CanInstall) or "")
        {
            NotifyUpdateState();
        }
    }

    /// <summary>
    /// 通知更新相关的属性。
    /// </summary>
    private void NotifyUpdateState()
    {
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateBadgeText));
        OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(IsUpdating));
    }

    /// <summary>
    /// 启用或停用插件；失败时提示原因，开关恢复为插件的实际状态。启用成功后询问是否使用插件提供的实现；
    /// 补丁插件启用、停用后都询问是否重启。
    /// </summary>
    private async Task ApplyEnabledAsync(bool enable)
    {
        IsBusy = true;
        var enabled = false;
        try
        {
            if (enable)
            {
                enabled = _manager.Enable(Entry);
                if (!enabled)
                {
                    await ThemedMessageBox.ErrorAsync(F("启用插件“{0}”失败：{1}", Name, Entry.Error), T("启用插件"));
                }
            }
            else
            {
                await _manager.DisableAsync(Entry);
            }
        }
        finally
        {
            IsBusy = false;
            SyncFromEntry();
        }

        if (IsPatch)
        {
            await _patches.OfferRestartAsync(Entry);
        }
        else if (enabled)
        {
            await _installFlow.OfferToUseAsync(Entry);
        }
    }

    /// <summary>
    /// 插件条目变化时刷新显示。
    /// </summary>
    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SyncFromEntry();
        // 刷新时未加载的插件可能换了清单（例如手动替换了文件），图片随之重新加载
        if (e.PropertyName == nameof(PluginEntry.Manifest))
        {
            _ = LoadArtworkAsync();
        }
    }

    /// <summary>
    /// 按插件状态刷新开关和全部显示属性。
    /// </summary>
    private void SyncFromEntry()
    {
        _syncing = true;
        try
        {
            // 补丁插件重启后才生效，开关显示用户的选择，实际状态由状态文字说明
            IsEnabled = IsPatch ? Entry.IsEnabledInConfig : Entry.State is PluginState.Enabled or PluginState.Disabling;
        }
        finally
        {
            _syncing = false;
        }

        RefreshUsage();
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Id));
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(IsPatch));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(IsProblem));
        OnPropertyChanged(nameof(CanToggle));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(PluggableIds));
        OnPropertyChanged(nameof(IsLanguageOnly));
        OnPropertyChanged(nameof(ImplementationsText));
        OnPropertyChanged(nameof(HasHomepage));
        OnPropertyChanged(nameof(HasSettings));
    }

    /// <summary>
    /// 按可插拔能力标识取显示名称。
    /// </summary>
    private string GetPluggableName(string pluggableId)
        => _registry.All.FirstOrDefault(d => d.Id == pluggableId)?.DisplayName ?? pluggableId;

    /// <summary>
    /// 只接受 http、https 主页。
    /// </summary>
    private bool TryGetHomepage(out Uri uri)
    {
        if (Uri.TryCreate(Entry.Manifest.Homepage, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }
}
