using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Store;

/// <summary>
/// 拉取并解析一个商店源的索引。成功后把原始内容保存到 Data/Cache/PluginStore/&lt;源标识&gt;.json；
/// 拉取失败时返回最近一次成功的结果并标记为离线数据。见 Docs/design/plugin-store.md 第 5.1 节。
/// </summary>
internal sealed class PluginStoreClient
{
    /// <summary>
    /// 索引的大小上限。
    /// </summary>
    internal const int MaxIndexBytes = 5 * 1024 * 1024;

    /// <summary>
    /// 请求索引使用的客户端，跟随“网络与代理”设置。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 离线缓存目录。
    /// </summary>
    private readonly string _cacheDirectory;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建客户端。
    /// </summary>
    /// <param name="http">请求索引使用的客户端。</param>
    /// <param name="cacheDirectory">离线缓存目录，不存在时在保存时创建。</param>
    /// <param name="logger">日志。</param>
    public PluginStoreClient(HttpClient http, string cacheDirectory, ILogger logger)
    {
        _http = http;
        _cacheDirectory = cacheDirectory;
        _logger = logger;
    }

    /// <summary>
    /// 拉取索引；失败时返回离线缓存。
    /// </summary>
    /// <exception cref="PluginStoreException">拉取失败且没有缓存。</exception>
    /// <exception cref="OperationCanceledException">已取消。</exception>
    public async Task<PluginStoreLoadResult> LoadAsync(PluginStoreSource source, CancellationToken ct)
    {
        try
        {
            var json = await ReadLimitedStringAsync(_http, source.IndexUrl, MaxIndexBytes, ct).ConfigureAwait(false);
            var index = PluginStoreIndexParser.Parse(json, source.IndexUrl, _logger);
            SaveCache(source, json);
            _logger.LogInformation("已读取插件商店 {Source}：{Count} 个插件", source.IndexUrl, index.Plugins.Count);
            return new PluginStoreLoadResult(index, DateTimeOffset.Now, false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or PluginStoreException or IOException)
        {
            var error = e is PluginStoreException ? e.Message : $"无法连接商店源：{e.GetBaseException().Message}";
            _logger.LogWarning(e, "读取插件商店 {Source} 失败", source.IndexUrl);
            if (TryLoadCache(source) is { } cached)
            {
                return cached with { Error = error };
            }

            throw new PluginStoreException(error, e);
        }
    }

    /// <summary>
    /// 读取离线缓存；没有缓存或缓存无法解析时返回 null。结果标记为离线数据。
    /// </summary>
    public PluginStoreLoadResult? TryLoadCache(PluginStoreSource source)
    {
        var path = GetCachePath(source);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var index = PluginStoreIndexParser.Parse(File.ReadAllText(path, Encoding.UTF8), source.IndexUrl, _logger);
            return new PluginStoreLoadResult(index, new DateTimeOffset(File.GetLastWriteTime(path)), true, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PluginStoreException)
        {
            _logger.LogDebug(e, "插件商店缓存 {Path} 不可用", path);
            return null;
        }
    }

    /// <summary>
    /// 删除一个源的离线缓存。
    /// </summary>
    public void DeleteCache(PluginStoreSource source) => StorageFileOperations.DeletePath(GetCachePath(source));

    /// <summary>
    /// 读取文本，超过上限时中止。
    /// </summary>
    /// <exception cref="PluginStoreException">内容超过上限。</exception>
    internal static async Task<string> ReadLimitedStringAsync(HttpClient http, Uri url, int maxBytes, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new PluginStoreException($"内容超过 {maxBytes / 1024 / 1024} MB：{url}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new PluginStoreException($"内容超过 {maxBytes / 1024 / 1024} MB：{url}");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>
    /// 保存索引原文。失败只记日志，不影响本次结果。
    /// </summary>
    private void SaveCache(PluginStoreSource source, string json)
    {
        var path = GetCachePath(source);
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var temp = $"{path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(e, "保存插件商店缓存 {Path} 失败", path);
        }
    }

    /// <summary>
    /// 源的缓存文件路径。源标识只含字母、数字、下划线，其他字符替换为下划线。
    /// </summary>
    private string GetCachePath(PluginStoreSource source)
    {
        var name = new StringBuilder(source.Id.Length);
        foreach (var c in source.Id)
        {
            name.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
        }

        return Path.Combine(_cacheDirectory, name + ".json");
    }
}

/// <summary>
/// 一次读取索引的结果。
/// </summary>
/// <param name="Index">索引。</param>
/// <param name="FetchedAt">索引的获取时间；离线数据为缓存的保存时间。</param>
/// <param name="IsOffline">是否为离线缓存。</param>
/// <param name="Error">拉取失败的原因；成功时为 null。</param>
public sealed record PluginStoreLoadResult(PluginStoreIndex Index, DateTimeOffset FetchedAt, bool IsOffline, string? Error);
