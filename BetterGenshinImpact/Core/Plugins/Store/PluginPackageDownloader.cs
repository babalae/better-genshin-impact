using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Infrastructure.Network.Download;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Store;

/// <summary>
/// 下载商店插件的安装包：按版本条目中 packages 的顺序尝试，一个来源失败（解析失败、网络错误、校验不一致）就换下一个。
/// 每个来源都校验大小和哈希。见 Docs/design/plugin-store.md 第 5.3 节。
/// </summary>
internal sealed class PluginPackageDownloader
{
    /// <summary>
    /// 单个安装包的大小上限，与安装器的解压上限一致。
    /// </summary>
    private const long MaxPackageBytes = 1L << 30;

    /// <summary>
    /// 下载服务。
    /// </summary>
    private readonly IDownloadService _downloads;

    /// <summary>
    /// NuGet 来源的地址解析。
    /// </summary>
    private readonly NuGetPackageResolver _nuget;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建下载器。
    /// </summary>
    public PluginPackageDownloader(IDownloadService downloads, NuGetPackageResolver nuget, ILogger logger)
    {
        _downloads = downloads;
        _nuget = nuget;
        _logger = logger;
    }

    /// <summary>
    /// 下载安装包。
    /// </summary>
    /// <param name="plugin">商店插件。</param>
    /// <param name="version">要安装的版本。</param>
    /// <param name="progress">下载进度，在后台线程报告，可为空。</param>
    /// <param name="ct">取消下载。</param>
    /// <returns>下载到的文件和实际使用的来源。</returns>
    /// <exception cref="PluginStoreException">所有来源都失败，消息中列出每个来源的原因。</exception>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    public async Task<PluginDownloadResult> DownloadAsync(StorePlugin plugin, StorePluginVersion version,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var errors = new List<string>();
        foreach (var source in version.Packages)
        {
            ct.ThrowIfCancellationRequested();
            var label = Describe(source);
            try
            {
                // 1. 得到下载地址：NuGet 来源先经服务索引解析
                Uri url;
                IReadOnlyList<Uri> mirrors;
                if (source.Nuget is { } nuget)
                {
                    url = await _nuget.ResolveAsync(nuget.Source!, nuget.Id, version.Version, ct).ConfigureAwait(false);
                    mirrors = [];
                }
                else
                {
                    url = new Uri(source.Url!);
                    mirrors = source.Mirrors.Select(m => new Uri(m)).ToList();
                }

                // 2. 下载并校验；进度转给调用方
                var request = new DownloadRequest(url, $"{plugin.Name} {version.Version}", DownloadCategories.Plugins)
                {
                    ExpectedSize = source.Size,
                    ExpectedHash = string.IsNullOrWhiteSpace(source.Sha256)
                        ? new DownloadHash("SHA512", source.Sha512!.Trim())
                        : new DownloadHash("SHA256", source.Sha256.Trim()),
                    Mirrors = mirrors,
                    MaxBytes = MaxPackageBytes,
                    Origin = "插件商店",
                };
                var task = _downloads.Start(request, ct);
                EventHandler<DownloadProgress> onProgress = (_, p) => progress?.Report(p);
                task.ProgressChanged += onProgress;
                try
                {
                    var path = await task.Completion.ConfigureAwait(false);
                    return new PluginDownloadResult(path, source);
                }
                finally
                {
                    task.ProgressChanged -= onProgress;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // 3. 换下一个来源
                _logger.LogWarning(e, "从 {Source} 下载插件 {Id} {Version} 失败", label, plugin.Id, version.Version);
                errors.Add($"{label}：{e.GetBaseException().Message}");
            }
        }

        throw new PluginStoreException($"所有安装包来源都下载失败：\n{string.Join("\n", errors)}");
    }

    /// <summary>
    /// 来源的简短说明，用于日志和错误信息。
    /// </summary>
    private static string Describe(StorePackageSource source)
        => source.Nuget is { } nuget
            ? $"NuGet {nuget.Id}（{(Uri.TryCreate(nuget.Source, UriKind.Absolute, out var s) ? s.Host : nuget.Source)}）"
            : Uri.TryCreate(source.Url, UriKind.Absolute, out var url) ? url.Host : source.Url ?? string.Empty;
}

/// <summary>
/// 下载结果。
/// </summary>
/// <param name="FilePath">下载到的安装包。安装后由调用方删除。</param>
/// <param name="Source">实际使用的来源。</param>
public sealed record PluginDownloadResult(string FilePath, StorePackageSource Source);
