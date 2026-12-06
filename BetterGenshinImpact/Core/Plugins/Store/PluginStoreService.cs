using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Infrastructure.Network;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Semver;

namespace BetterGenshinImpact.Core.Plugins.Store;

/// <summary>
/// 插件商店：商店源（内置与自定义）、当前源的索引、可安装版本与可更新判断、安装包下载。
/// 设计见 Docs/design/plugin-store.md 第 4、5 节。
/// </summary>
/// <remarks>
/// 宿主内部类型，不承诺兼容，插件不要使用。除标明的方法外只在界面线程调用，属性变化在界面线程通知。
/// </remarks>
public sealed partial class PluginStoreService : ObservableObject
{
    /// <summary>
    /// 自动刷新的最短间隔：进入页面时距上次成功拉取不到这个时间就不再请求。
    /// </summary>
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// 说明文档的大小上限。
    /// </summary>
    private const int MaxReadmeBytes = 1024 * 1024;

    /// <summary>
    /// 插件配置：自定义源与选中的源。
    /// </summary>
    private readonly PluginConfig _config;

    /// <summary>
    /// 索引的拉取与离线缓存。
    /// </summary>
    private readonly PluginStoreClient _client;

    /// <summary>
    /// 安装包下载。
    /// </summary>
    private readonly PluginPackageDownloader _downloader;

    /// <summary>
    /// 文件缓存，用于说明文档。
    /// </summary>
    private readonly IFileCache _fileCache;

    /// <summary>
    /// 请求说明文档使用的客户端。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger<PluginStoreService> _logger;

    /// <summary>
    /// 进行中的刷新及其所属的源。
    /// </summary>
    private (PluginStoreSource Source, Task Task)? _refresh;

    /// <summary>
    /// 当前源。
    /// </summary>
    [ObservableProperty]
    private PluginStoreSource _currentSource;

    /// <summary>
    /// 当前源的索引；尚未加载或加载失败且没有缓存时为 null。
    /// </summary>
    [ObservableProperty]
    private PluginStoreIndex? _index;

    /// <summary>
    /// 是否正在拉取索引。
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// 当前显示的索引是否为离线缓存。
    /// </summary>
    [ObservableProperty]
    private bool _isOffline;

    /// <summary>
    /// 最近一次拉取失败的原因；成功时为 null。
    /// </summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>
    /// 当前索引的获取时间。
    /// </summary>
    [ObservableProperty]
    private DateTimeOffset? _lastUpdated;

    /// <summary>
    /// 创建插件商店服务。
    /// </summary>
    public PluginStoreService(AllConfig config, IHttpClientFactory httpClientFactory, IDownloadService downloads,
        IFileCache fileCache, ILogger<PluginStoreService> logger)
    {
        _config = config.PluginConfig;
        _fileCache = fileCache;
        _logger = logger;
        _http = httpClientFactory.CreateClient(HttpClientNames.Default);
        _client = new PluginStoreClient(_http, Path.Combine(AppPaths.Cache, "PluginStore"), logger);
        _downloader = new PluginPackageDownloader(downloads, new NuGetPackageResolver(_http), logger);

        // 内置源在前，自定义源按添加顺序在后；地址无效的自定义源跳过
        Sources = new ObservableCollection<PluginStoreSource>(PluginStoreSource.Builtin);
        foreach (var custom in _config.CustomStoreSources)
        {
            if (Uri.TryCreate(custom.Url, UriKind.Absolute, out var url) && PluginStoreSource.IsAllowedUrl(url))
            {
                Sources.Add(new PluginStoreSource(custom.Id, custom.Name, url, false));
            }
        }

        _currentSource = Sources.FirstOrDefault(s => s.Id == _config.SelectedStoreSourceId) ?? GetDefaultSource();
    }

    /// <summary>
    /// 全部商店源：内置源在前，自定义源在后。
    /// </summary>
    public ObservableCollection<PluginStoreSource> Sources { get; }

    /// <summary>
    /// 当前源是否为第三方（自定义）源。
    /// </summary>
    public bool IsThirdParty => !CurrentSource.IsBuiltin;

    /// <summary>
    /// 当前源的索引变化（切换源、刷新完成）。在界面线程触发。
    /// </summary>
    public event EventHandler? IndexChanged;

    /// <summary>
    /// 切换商店源并开始拉取它的索引。
    /// </summary>
    public void SelectSource(PluginStoreSource source)
    {
        if (source == CurrentSource || !Sources.Contains(source))
        {
            return;
        }

        CurrentSource = source;
        _config.SelectedStoreSourceId = source.Id;
        Apply(null);
        Error = null;
        _ = RefreshAsync(force: true);
    }

    /// <summary>
    /// 拉取当前源的索引。同一个源同一时间只拉取一次；不强制时，距上次成功拉取不到 1 小时则跳过。
    /// 没有索引时先显示离线缓存。失败不抛出异常，原因记录在 <see cref="Error"/>。
    /// </summary>
    public Task RefreshAsync(bool force)
    {
        var source = CurrentSource;
        if (_refresh is { } running && running.Source == source && !running.Task.IsCompleted)
        {
            return running.Task;
        }

        if (!force && Index is not null && !IsOffline && DateTimeOffset.Now - LastUpdated < AutoRefreshInterval)
        {
            return Task.CompletedTask;
        }

        var task = RefreshCoreAsync(source);
        _refresh = (source, task);
        return task;
    }

    /// <summary>
    /// 添加自定义源：先拉取一次索引校验格式，成功后保存并切换过去。
    /// </summary>
    /// <param name="name">显示名称；为空时使用索引中的名称或地址的主机名。</param>
    /// <param name="url">索引地址。</param>
    /// <param name="ct">取消。</param>
    /// <exception cref="PluginStoreException">地址不合法、已存在，或索引无法读取。</exception>
    public async Task<PluginStoreSource> AddCustomSourceAsync(string name, string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var indexUrl) || !PluginStoreSource.IsAllowedUrl(indexUrl))
        {
            throw new PluginStoreException("商店源地址必须是 https 地址。");
        }

        if (Sources.Any(s => s.IndexUrl == indexUrl))
        {
            throw new PluginStoreException("这个商店源已经添加过了。");
        }

        // 新源没有离线缓存，拉取失败会直接抛出异常
        var id = "custom_" + Guid.NewGuid().ToString("N")[..8];
        var probe = new PluginStoreSource(id, name, indexUrl, false);
        var result = await _client.LoadAsync(probe, ct);
        var displayName = !string.IsNullOrWhiteSpace(name) ? name.Trim()
            : !string.IsNullOrWhiteSpace(result.Index.Name) ? result.Index.Name.Trim()
            : indexUrl.Host;
        var source = probe with { Name = displayName };
        _config.CustomStoreSources.Add(new PluginStoreSourceConfig { Id = id, Name = displayName, Url = indexUrl.AbsoluteUri });
        Sources.Add(source);
        _logger.LogInformation("已添加插件商店源 {Name}：{Url}", displayName, indexUrl);
        return source;
    }

    /// <summary>
    /// 删除自定义源；当前正在使用时切换到默认源。内置源不能删除。
    /// </summary>
    public void RemoveCustomSource(PluginStoreSource source)
    {
        if (source.IsBuiltin || !Sources.Remove(source))
        {
            return;
        }

        foreach (var config in _config.CustomStoreSources.Where(c => c.Id == source.Id).ToList())
        {
            _config.CustomStoreSources.Remove(config);
        }

        _client.DeleteCache(source);
        if (source == CurrentSource)
        {
            SelectSource(GetDefaultSource());
        }
    }

    /// <summary>
    /// 在当前索引中按标识查找插件。
    /// </summary>
    public StorePlugin? Find(string pluginId) => Index?.Plugins.FirstOrDefault(p => p.Id == pluginId);

    /// <summary>
    /// 选出可安装版本：第一个（最高的）与当前 BetterGI 兼容的版本。
    /// 没有兼容版本时返回最高版本不兼容的原因。
    /// </summary>
    public static (StorePluginVersion? Version, string? IncompatibleReason) GetInstallable(StorePlugin plugin)
    {
        string? reason = null;
        foreach (var version in plugin.Versions)
        {
            var error = PluginCompatibility.CheckHostVersion(version.SdkVersion, version.MaxHostVersion, Global.Version);
            if (error is null)
            {
                return (version, null);
            }

            reason ??= error;
        }

        return (null, reason ?? "没有可安装的版本");
    }

    /// <summary>
    /// 已安装插件在当前源中的更新：可安装版本高于已安装版本（以及等待重启替换的版本）时返回它。
    /// </summary>
    /// <param name="installed">已安装插件的清单。</param>
    /// <param name="pendingVersion">等待下次启动替换的版本，没有时为 null。</param>
    public StorePluginVersion? GetUpdate(PluginManifest installed, string? pendingVersion)
    {
        if (Find(installed.Id) is not { } plugin || GetInstallable(plugin).Version is not { } latest)
        {
            return null;
        }

        return IsNewer(latest.Version, installed.Version) && (pendingVersion is null || IsNewer(latest.Version, pendingVersion))
            ? latest
            : null;
    }

    /// <summary>
    /// 下载安装包，失败时依次尝试下一个来源。可在任意线程调用。
    /// </summary>
    /// <exception cref="PluginStoreException">所有来源都失败。</exception>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    public Task<PluginDownloadResult> DownloadAsync(StorePlugin plugin, StorePluginVersion version,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
        => _downloader.DownloadAsync(plugin, version, progress, ct);

    /// <summary>
    /// 删除下载的安装包；失败只记日志。可在任意线程调用。
    /// </summary>
    public void DeleteDownloadedPackage(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(e, "删除插件安装包 {Path} 失败", path);
        }
    }

    /// <summary>
    /// 读取说明文档（Markdown），经文件缓存。失败时返回 null。可在任意线程调用。
    /// </summary>
    public async Task<string?> GetReadmeAsync(StorePlugin plugin, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(plugin.Readme, UriKind.Absolute, out var url))
        {
            return null;
        }

        try
        {
            var bytes = await _fileCache.GetOrAddBytesAsync(CachePartitions.PluginStore, url.AbsoluteUri,
                async token => Encoding.UTF8.GetBytes(
                    await PluginStoreClient.ReadLimitedStringAsync(_http, url, MaxReadmeBytes, token).ConfigureAwait(false)),
                ct).ConfigureAwait(false);
            return bytes is null ? null : Encoding.UTF8.GetString(bytes);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "读取插件 {Id} 的说明文档失败", plugin.Id);
            return null;
        }
    }

    /// <summary>
    /// 版本 a 是否高于版本 b；任一无法解析时返回 false。
    /// </summary>
    internal static bool IsNewer(string a, string b)
        => SemVersion.TryParse(a, SemVersionStyles.Strict, out var x)
           && SemVersion.TryParse(b, SemVersionStyles.Strict, out var y)
           && x.ComparePrecedenceTo(y) > 0;

    /// <summary>
    /// 拉取索引：没有索引时先显示离线缓存，再请求最新内容。期间切换了源则丢弃结果。
    /// </summary>
    private async Task RefreshCoreAsync(PluginStoreSource source)
    {
        IsLoading = true;
        try
        {
            if (Index is null && await Task.Run(() => _client.TryLoadCache(source)) is { } cached && source == CurrentSource)
            {
                Apply(cached);
            }

            var result = await _client.LoadAsync(source, CancellationToken.None);
            if (source != CurrentSource)
            {
                return;
            }

            Apply(result);
            Error = result.Error;
        }
        catch (PluginStoreException e)
        {
            if (source == CurrentSource)
            {
                Error = e.Message;
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "刷新插件商店 {Source} 失败", source.IndexUrl);
            if (source == CurrentSource)
            {
                Error = e.Message;
            }
        }
        finally
        {
            if (source == CurrentSource)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>
    /// 显示一次读取结果；null 表示清空。
    /// </summary>
    private void Apply(PluginStoreLoadResult? result)
    {
        Index = result?.Index;
        IsOffline = result?.IsOffline ?? false;
        LastUpdated = result?.FetchedAt;
        IndexChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 默认源：界面语言为中文时使用国内的 CNB 源，否则使用 GitHub 源。
    /// </summary>
    private static PluginStoreSource GetDefaultSource()
        => I18nService.Instance.CurrentLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? PluginStoreSource.OfficialCnb
            : PluginStoreSource.OfficialGitHub;

    /// <summary>
    /// 切换源后通知依赖它的属性。
    /// </summary>
    partial void OnCurrentSourceChanged(PluginStoreSource value) => OnPropertyChanged(nameof(IsThirdParty));
}
