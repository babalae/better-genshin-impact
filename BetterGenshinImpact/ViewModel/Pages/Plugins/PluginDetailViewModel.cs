using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Controls.Markdown;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 插件详情页，商店和已安装共用：合并商店条目与已安装条目的信息。
/// 由 BetterGI 提供的“功能”（该插件相关的可插拔能力选择）与插件自己提供的“插件设置”分开显示，插件设置仍在弹窗中打开。
/// 见 Docs/design/plugin-store.md 第 2.3 节。
/// </summary>
public sealed partial class PluginDetailViewModel : ObservableObject
{
    /// <summary>
    /// 截图数量上限。
    /// </summary>
    private const int MaxScreenshots = 8;

    /// <summary>
    /// 插件商店，读取说明文档。
    /// </summary>
    private readonly PluginStoreService _store;

    /// <summary>
    /// 远程图片服务，加载截图。
    /// </summary>
    private readonly IRemoteImageService _images;

    /// <summary>
    /// 按可插拔能力标识取功能选择控件（与插件页共用同一个实例）。
    /// </summary>
    private readonly Func<string, PluggableItemViewModel?> _getPluggable;

    /// <summary>
    /// 详情关闭时取消加载。
    /// </summary>
    private readonly CancellationTokenSource _cts = new();

    /// <summary>
    /// 已安装的插件，没有安装时为 null。卸载后变为 null。
    /// </summary>
    [ObservableProperty]
    private InstalledPluginItemViewModel? _installed;

    /// <summary>
    /// 当前商店源中的插件，不在当前源中时为 null。
    /// </summary>
    [ObservableProperty]
    private StorePluginItemViewModel? _storeItem;

    /// <summary>
    /// 说明文档（Markdown），没有或尚未加载时为 null。
    /// </summary>
    [ObservableProperty]
    private string? _readme;

    /// <summary>
    /// 是否正在加载说明文档。
    /// </summary>
    [ObservableProperty]
    private bool _isReadmeLoading;

    /// <summary>
    /// 创建详情页。
    /// </summary>
    /// <param name="installed">已安装的插件，可为 null。</param>
    /// <param name="storeItem">当前商店源中的插件，可为 null。两者至少有一个。</param>
    /// <param name="store">插件商店。</param>
    /// <param name="images">远程图片服务。</param>
    /// <param name="getPluggable">按可插拔能力标识取功能选择控件。</param>
    internal PluginDetailViewModel(InstalledPluginItemViewModel? installed, StorePluginItemViewModel? storeItem,
        PluginStoreService store, IRemoteImageService images, Func<string, PluggableItemViewModel?> getPluggable)
    {
        _store = store;
        _images = images;
        _getPluggable = getPluggable;
        Id = installed?.Id ?? storeItem!.Id;
        _installed = installed;
        _storeItem = storeItem;
        if (installed is not null)
        {
            installed.PropertyChanged += OnInstalledPropertyChanged;
        }

        RebuildPluggables();
    }

    /// <summary>
    /// 插件标识。
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// 封面与图标：已安装时使用本地图片优先的那一份。
    /// </summary>
    public PluginArtwork Artwork => Installed?.Artwork ?? StoreItem!.Artwork;

    /// <summary>
    /// 名称。
    /// </summary>
    public string Name => StoreItem?.Name ?? Installed?.Name ?? Id;

    /// <summary>
    /// 名称下方的一行：作者 · 官方或第三方 · 分类。
    /// </summary>
    public string MetaText
    {
        get
        {
            var parts = new List<string>();
            var authors = StoreItem?.Plugin.Authors ?? Installed?.Entry.Manifest.Authors ?? [];
            if (authors.Count > 0)
            {
                parts.Add(string.Join("、", authors));
            }

            if (StoreItem is not null)
            {
                parts.Add(StoreItem.TrustText);
                var categories = StoreItem.Plugin.Categories
                    .Select(id => _store.Index?.Categories.FirstOrDefault(c => c.Id == id)?.Name)
                    .OfType<string>()
                    .ToList();
                if (categories.Count > 0)
                {
                    parts.Add(string.Join("、", categories));
                }
            }
            else
            {
                parts.Add(T("不在当前商店源中"));
            }

            if (IsPatch)
            {
                parts.Add(T("补丁插件"));
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// 右上角的安装状态，如“已安装 1.0.0”“未安装”。
    /// </summary>
    public string InstalledText => Installed is { } installed ? F("已安装 {0}", installed.Entry.Manifest.Version) : T("未安装");

    /// <summary>
    /// 说明：没有说明文档时显示的一段文字。
    /// </summary>
    public string Summary
    {
        get
        {
            var manifestDescription = Installed?.Description;
            return !string.IsNullOrWhiteSpace(manifestDescription) ? manifestDescription! : StoreItem?.Summary ?? string.Empty;
        }
    }

    /// <summary>
    /// 是否有说明文档。
    /// </summary>
    public bool HasReadme => !string.IsNullOrWhiteSpace(Readme);

    /// <summary>
    /// 截图。
    /// </summary>
    public ObservableCollection<ImageSource> Screenshots { get; } = [];

    /// <summary>
    /// 是否有截图。
    /// </summary>
    public bool HasScreenshots => Screenshots.Count > 0;

    /// <summary>
    /// 更新日志，按版本从高到低。
    /// </summary>
    public IReadOnlyList<PluginChangelogEntry> Changelogs => StoreItem?.Plugin.Versions
        .Where(v => !string.IsNullOrWhiteSpace(v.Changelog))
        .Select(v => new PluginChangelogEntry(v.Version, v.ReleasedAt, v.Changelog.Trim()))
        .ToList() ?? [];

    /// <summary>
    /// 是否有更新日志。
    /// </summary>
    public bool HasChangelogs => Changelogs.Count > 0;

    /// <summary>
    /// 信息栏：标识、版本、大小、兼容、提供的功能、来源。
    /// </summary>
    public IReadOnlyList<PluginDetailInfo> InfoRows
    {
        get
        {
            var rows = new List<PluginDetailInfo> { new(T("标识"), Id) };
            if (StoreItem is { } item)
            {
                var latest = item.InstallableVersion ?? item.Plugin.Versions.FirstOrDefault();
                if (latest is not null)
                {
                    rows.Add(new(T("最新版本"), string.IsNullOrWhiteSpace(latest.ReleasedAt)
                        ? latest.Version
                        : F("{0}（{1}）", latest.Version, latest.ReleasedAt)));
                    if (latest.Packages.FirstOrDefault() is { Size: > 0 } package)
                    {
                        rows.Add(new(T("大小"), F("{0:F1} MB", package.Size / 1024d / 1024d)));
                    }

                    rows.Add(new(T("兼容"), item.IncompatibleReason ?? (string.IsNullOrEmpty(latest.MaxHostVersion)
                        ? F("BetterGI {0} 及以上", latest.SdkVersion)
                        : F("BetterGI {0} ～ {1}", latest.SdkVersion, latest.MaxHostVersion))));
                    rows.Add(new(T("安装包"), string.Join(" → ", latest.Packages.Select(DescribePackage))));
                }
            }

            if (Installed is { } installed)
            {
                rows.Add(new(T("已安装版本"), installed.Entry.Manifest.Version));
                rows.Add(new(T("提供的功能"), installed.ImplementationsText));
            }

            rows.Add(new(T("来源"), StoreItem?.Source.Name ?? T("本地安装")));
            return rows;
        }
    }

    /// <summary>
    /// 是否有主页。
    /// </summary>
    public bool HasHomepage => GetHomepage() is not null;

    /// <summary>
    /// 主页地址，用于显示。
    /// </summary>
    public string HomepageText => GetHomepage()?.Host ?? string.Empty;

    /// <summary>
    /// 是否显示“功能”与“插件设置”：插件已安装。
    /// </summary>
    public bool ShowManagement => Installed is not null;

    /// <summary>
    /// 是否为补丁插件：已安装时以清单为准。
    /// </summary>
    public bool IsPatch => Installed?.IsPatch ?? StoreItem?.IsPatch ?? false;

    /// <summary>
    /// 补丁插件正在修改的方法。
    /// </summary>
    public IReadOnlyList<PatchedMethodItem> PatchedMethods => Installed?.Entry.PatchedMethods
        .Select(m => new PatchedMethodItem(m.Name, m.OtherPlugins.Count == 0
            ? string.Empty
            : F("也被 {0} 修改", string.Join("、", m.OtherPlugins))))
        .ToList() ?? [];

    /// <summary>
    /// 是否有正在修改的方法。
    /// </summary>
    public bool HasPatchedMethods => Installed?.Entry.PatchedMethods.Count > 0;

    /// <summary>
    /// 当前 BetterGI 比补丁插件开发时使用的版本新时的提示，没有时为空。
    /// </summary>
    public string UnverifiedText => IsPatch && Installed?.Entry.Manifest.SdkVersion is { } sdkVersion && PluginCompatibility.IsHostNewer(sdkVersion)
        ? F("基于 BetterGI {0} 开发，尚未在当前版本验证。", sdkVersion)
        : string.Empty;

    /// <summary>
    /// 是否显示尚未验证的提示。
    /// </summary>
    public bool HasUnverifiedText => UnverifiedText.Length > 0;

    /// <summary>
    /// 该插件提供实现的可插拔能力的选择控件。
    /// </summary>
    public ObservableCollection<PluggableItemViewModel> Pluggables { get; } = [];

    /// <summary>
    /// 是否有可选择的功能。
    /// </summary>
    public bool HasPluggables => Pluggables.Count > 0;

    /// <summary>
    /// 没有可选择的功能时的说明。
    /// </summary>
    public string NoPluggablesText => Installed switch
    {
        { IsLanguageOnly: true } => T("这个插件提供界面语言或游戏语言，请在 设置 › 通用设置 中选择。"),
        { IsProblem: true } => T("插件无法加载，修复后可以在这里选择它提供的功能。"),
        { Entry.State: PluginState.Enabled } => T("这个插件没有提供可选择的功能。"),
        _ => T("启用插件后，可以在这里选择它提供的功能。"),
    };

    /// <summary>
    /// 加载说明文档和截图。打开详情时调用。
    /// </summary>
    public async Task LoadAsync()
    {
        var ct = _cts.Token;
        if (StoreItem?.Plugin is not { } plugin)
        {
            return;
        }

        // 1. 说明文档
        if (!string.IsNullOrWhiteSpace(plugin.Readme))
        {
            IsReadmeLoading = true;
            try
            {
                var readme = await _store.GetReadmeAsync(plugin, ct);
                if (!ct.IsCancellationRequested)
                {
                    Readme = readme;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                IsReadmeLoading = false;
            }
        }

        // 2. 截图，按顺序加载，失败的跳过
        foreach (var url in plugin.Screenshots.Take(MaxScreenshots))
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (await _images.GetAsync(CachePartitions.PluginStore, url) is { } image && !ct.IsCancellationRequested)
            {
                Screenshots.Add(image);
                OnPropertyChanged(nameof(HasScreenshots));
            }
        }
    }

    /// <summary>
    /// 停止加载和跟踪。详情关闭时调用。
    /// </summary>
    public void Detach()
    {
        _cts.Cancel();
        _cts.Dispose();
        if (Installed is not null)
        {
            Installed.PropertyChanged -= OnInstalledPropertyChanged;
        }
    }

    /// <summary>
    /// 在浏览器中打开主页。
    /// </summary>
    [RelayCommand]
    private void OpenHomepage()
    {
        if (GetHomepage() is not { } uri)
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
    /// 打开说明文档中的链接。说明文档来自商店源，只打开 http、https 链接，不打开本地文件。
    /// </summary>
    [RelayCommand]
    private void OpenLink(MarkdownLinkRequest? request)
    {
        if (request?.Target is not { } uri || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e)
        {
            _ = ThemedMessageBox.ErrorAsync(F("无法打开链接：{0}", e.Message), T("插件"));
        }
    }

    /// <summary>
    /// 换了已安装条目（安装、卸载后）时改为跟踪新条目，并刷新全部显示。
    /// </summary>
    partial void OnInstalledChanged(InstalledPluginItemViewModel? oldValue, InstalledPluginItemViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnInstalledPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnInstalledPropertyChanged;
        }

        RebuildPluggables();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// 换了商店条目（刷新、切换源后）时刷新全部显示。
    /// </summary>
    partial void OnStoreItemChanged(StorePluginItemViewModel? value) => OnPropertyChanged(string.Empty);

    /// <summary>
    /// 说明文档变化时通知 <see cref="HasReadme"/>。
    /// </summary>
    partial void OnReadmeChanged(string? value) => OnPropertyChanged(nameof(HasReadme));

    /// <summary>
    /// 已安装插件的状态变化（启用、停用、实现变化）时刷新功能选择和信息栏。
    /// </summary>
    private void OnInstalledPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InstalledPluginItemViewModel.PluggableIds) or nameof(InstalledPluginItemViewModel.StatusText))
        {
            RebuildPluggables();
            OnPropertyChanged(nameof(NoPluggablesText));
            OnPropertyChanged(nameof(PatchedMethods));
            OnPropertyChanged(nameof(HasPatchedMethods));
            OnPropertyChanged(nameof(InfoRows));
            OnPropertyChanged(nameof(InstalledText));
        }
    }

    /// <summary>
    /// 按插件提供的实现重建功能选择列表。
    /// </summary>
    private void RebuildPluggables()
    {
        var ids = Installed?.PluggableIds ?? [];
        if (Pluggables.Select(p => p.Descriptor.Id).SequenceEqual(ids))
        {
            return;
        }

        Pluggables.Clear();
        foreach (var id in ids)
        {
            if (_getPluggable(id) is { } pluggable)
            {
                pluggable.Refresh();
                Pluggables.Add(pluggable);
            }
        }

        OnPropertyChanged(nameof(HasPluggables));
    }

    /// <summary>
    /// 主页：商店中的优先，其次是插件清单；只接受 http、https。
    /// </summary>
    private Uri? GetHomepage()
    {
        foreach (var candidate in new[] { StoreItem?.Plugin.Homepage, Installed?.Entry.Manifest.Homepage })
        {
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                return uri;
            }
        }

        return null;
    }

    /// <summary>
    /// 安装包来源的简短说明，如“cnb.cool”“NuGet”。
    /// </summary>
    private static string DescribePackage(StorePackageSource package)
        => package.Nuget is not null ? "NuGet"
            : Uri.TryCreate(package.Url, UriKind.Absolute, out var url) ? url.Host : string.Empty;
}

/// <summary>
/// 补丁插件修改的一个方法。
/// </summary>
/// <param name="Name">方法名。</param>
/// <param name="ConflictText">同样修改了它的其他插件，没有时为空。</param>
public sealed record PatchedMethodItem(string Name, string ConflictText)
{
    /// <summary>
    /// 是否与其他插件修改了同一个方法。
    /// </summary>
    public bool HasConflict => ConflictText.Length > 0;
}

/// <summary>
/// 一个版本的更新日志。
/// </summary>
/// <param name="Version">版本。</param>
/// <param name="Date">发布日期，可为空。</param>
/// <param name="Text">更新内容。</param>
public sealed record PluginChangelogEntry(string Version, string Date, string Text)
{
    /// <summary>
    /// 标题，如“1.2.0 · 2026-11-30”。
    /// </summary>
    public string Title => string.IsNullOrWhiteSpace(Date) ? Version : $"{Version} · {Date}";
}

/// <summary>
/// 信息栏中的一行。
/// </summary>
/// <param name="Label">名称。</param>
/// <param name="Value">值。</param>
public sealed record PluginDetailInfo(string Label, string Value);
