using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Service.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 商店卡片中的状态。
/// </summary>
public enum StorePluginState
{
    /// <summary>
    /// 未安装，可以安装。
    /// </summary>
    Install,

    /// <summary>
    /// 已安装旧版本，可以更新。
    /// </summary>
    Update,

    /// <summary>
    /// 已安装最新的可安装版本，或新版本等待重启生效。
    /// </summary>
    Installed,

    /// <summary>
    /// 没有与当前 BetterGI 兼容的版本。
    /// </summary>
    Incompatible,
}

/// <summary>
/// 商店中的一个插件：卡片显示的信息、可安装版本、安装与更新（含下载进度和取消）。
/// 同一个插件在“已安装”卡片和详情页中的更新也经由它执行，进度在各处同步显示。
/// </summary>
public sealed partial class StorePluginItemViewModel : ObservableObject
{
    /// <summary>
    /// 插件宿主，用于判断是否已安装。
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
    /// 是否可以安装（只有主实例可以）。
    /// </summary>
    private readonly bool _canManagePackages;

    /// <summary>
    /// 取消进行中的下载。
    /// </summary>
    private CancellationTokenSource? _cts;

    /// <summary>
    /// 卡片状态。
    /// </summary>
    [ObservableProperty]
    private StorePluginState _state;

    /// <summary>
    /// 是否正在下载或安装。
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// 下载进度（0～100），总大小未知时为 0。
    /// </summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>
    /// 下载进度文字，如“42%”“正在校验”。
    /// </summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>
    /// 创建商店卡片。
    /// </summary>
    /// <param name="plugin">商店插件。</param>
    /// <param name="source">插件所在的商店源。</param>
    /// <param name="manager">插件宿主。</param>
    /// <param name="installFlow">安装流程。</param>
    /// <param name="images">远程图片服务。</param>
    internal StorePluginItemViewModel(StorePlugin plugin, PluginStoreSource source, PluginManager manager,
        PluginInstallFlow installFlow, IRemoteImageService images)
    {
        _manager = manager;
        _installFlow = installFlow;
        _images = images;
        _canManagePackages = manager.CanManagePackages;
        Plugin = plugin;
        Source = source;
        Artwork = new PluginArtwork(plugin.Id, plugin.Name);
        Update(plugin, source);
    }

    /// <summary>
    /// 商店插件。
    /// </summary>
    public StorePlugin Plugin { get; private set; }

    /// <summary>
    /// 插件所在的商店源。
    /// </summary>
    public PluginStoreSource Source { get; private set; }

    /// <summary>
    /// 可安装版本：第一个与当前 BetterGI 兼容的版本。
    /// </summary>
    public StorePluginVersion? InstallableVersion { get; private set; }

    /// <summary>
    /// 没有兼容版本时的原因。
    /// </summary>
    public string? IncompatibleReason { get; private set; }

    /// <summary>
    /// 封面与图标。
    /// </summary>
    public PluginArtwork Artwork { get; }

    /// <summary>
    /// 插件标识。
    /// </summary>
    public string Id => Plugin.Id;

    /// <summary>
    /// 名称。
    /// </summary>
    public string Name => Plugin.Name;

    /// <summary>
    /// 一句话说明。
    /// </summary>
    public string Summary => Plugin.Summary;

    /// <summary>
    /// 作者与版本，如“BetterGI · 1.2.0”。
    /// </summary>
    public string SubtitleText
    {
        get
        {
            var version = InstallableVersion?.Version ?? Plugin.Versions.FirstOrDefault()?.Version ?? string.Empty;
            return Plugin.Authors.Count == 0 ? version : $"{string.Join("、", Plugin.Authors)} · {version}";
        }
    }

    /// <summary>
    /// 来源标记：内置源为“官方”，自定义源为“第三方”。
    /// </summary>
    public string TrustText => Source.IsBuiltin ? T("官方") : T("第三方");

    /// <summary>
    /// 是否为补丁插件，按可安装版本判断；卡片上显示“补丁”标记。
    /// </summary>
    public bool IsPatch => (InstallableVersion ?? Plugin.Versions.FirstOrDefault())?.Patch == true;

    /// <summary>
    /// 封面右上角的角标：已安装、可更新；没有时为空。
    /// </summary>
    public string CornerText => State switch
    {
        StorePluginState.Update => T("可更新"),
        StorePluginState.Installed => T("已安装"),
        _ => string.Empty,
    };

    /// <summary>
    /// 是否显示角标。
    /// </summary>
    public bool HasCorner => State is StorePluginState.Update or StorePluginState.Installed;

    /// <summary>
    /// 主按钮的文字：“安装”或“更新到 x.y.z”。
    /// </summary>
    public string ActionText => State == StorePluginState.Update
        ? F("更新到 {0}", InstallableVersion?.Version)
        : T("安装");

    /// <summary>
    /// 是否显示主按钮：可安装或可更新、未在进行中，且是主实例。
    /// </summary>
    public bool CanInstall => _canManagePackages && !IsBusy && State is StorePluginState.Install or StorePluginState.Update;

    /// <summary>
    /// 是否显示“已安装”文字。
    /// </summary>
    public bool IsInstalled => !IsBusy && State == StorePluginState.Installed;

    /// <summary>
    /// 是否显示不兼容原因。
    /// </summary>
    public bool IsIncompatible => !IsBusy && State == StorePluginState.Incompatible;

    /// <summary>
    /// 本地已安装的同标识插件，没有时为 null。
    /// </summary>
    public PluginEntry? InstalledEntry => _manager.Find(Plugin.Id) is { State: not PluginState.Uninstalled } entry ? entry : null;

    /// <summary>
    /// 换成刷新后的索引中的同一插件，重新计算状态和图片。
    /// </summary>
    internal void Update(StorePlugin plugin, PluginStoreSource source)
    {
        Plugin = plugin;
        Source = source;
        (InstallableVersion, IncompatibleReason) = PluginStoreService.GetInstallable(plugin);
        OnPropertyChanged(string.Empty);
        Refresh();
        _ = Artwork.LoadAsync(_images, null, null, null, plugin.Cover, plugin.Icon);
    }

    /// <summary>
    /// 按已安装插件重新计算状态。插件安装、卸载、更新后调用。
    /// </summary>
    public void Refresh()
    {
        var installed = InstalledEntry;
        if (installed is not null)
        {
            var installedVersion = installed.PendingVersion ?? installed.Manifest.Version;
            State = InstallableVersion is { } latest && PluginStoreService.IsNewer(latest.Version, installedVersion)
                ? StorePluginState.Update
                : StorePluginState.Installed;
        }
        else
        {
            State = InstallableVersion is null ? StorePluginState.Incompatible : StorePluginState.Install;
        }
    }

    /// <summary>
    /// 安装或更新到可安装版本。
    /// </summary>
    [RelayCommand]
    private async Task InstallAsync()
    {
        if (!CanInstall || InstallableVersion is not { } version)
        {
            return;
        }

        IsBusy = true;
        Progress = 0;
        ProgressText = T("准备下载");
        _cts = new CancellationTokenSource();
        try
        {
            // 进度在后台线程报告，切回界面线程更新
            var progress = new Progress<DownloadProgress>(OnProgress);
            await _installFlow.InstallFromStoreAsync(Plugin, version, Source, progress, _cts.Token);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
            Refresh();
        }
    }

    /// <summary>
    /// 取消进行中的下载。已下载的部分保留，下次继续。
    /// </summary>
    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>
    /// 显示下载进度。
    /// </summary>
    private void OnProgress(DownloadProgress progress)
    {
        Progress = progress.Percentage ?? 0;
        ProgressText = progress.State switch
        {
            DownloadState.Queued => T("排队中"),
            DownloadState.Verifying => T("正在校验"),
            DownloadState.Completed => T("正在安装"),
            _ => progress.Percentage is { } percentage ? $"{percentage:F0}%" : T("下载中"),
        };
    }

    /// <summary>
    /// 状态变化时通知依赖它的属性。
    /// </summary>
    partial void OnStateChanged(StorePluginState value) => NotifyActionState();

    /// <summary>
    /// 进行状态变化时通知依赖它的属性。
    /// </summary>
    partial void OnIsBusyChanged(bool value) => NotifyActionState();

    /// <summary>
    /// 通知按钮、角标相关的属性。
    /// </summary>
    private void NotifyActionState()
    {
        OnPropertyChanged(nameof(CornerText));
        OnPropertyChanged(nameof(HasCorner));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsIncompatible));
        OnPropertyChanged(nameof(SubtitleText));
    }
}
