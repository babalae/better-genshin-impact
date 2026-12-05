using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Core.Plugins.Store;

/// <summary>
/// 把商店索引中的 NuGet 来源解析为 nupkg 下载地址：读取服务索引的 PackageBaseAddress/3.0.0 资源，
/// 按 {地址}/{包标识小写}/{版本小写}/{包标识小写}.{版本小写}.nupkg 拼出地址。所有 v3 源都支持，不需要搜索服务。
/// 同一服务索引在本次运行中只成功请求一次。见 Docs/design/plugin-store.md 第 3.1 节。
/// </summary>
internal sealed class NuGetPackageResolver
{
    /// <summary>
    /// 服务索引的大小上限。
    /// </summary>
    private const int MaxServiceIndexBytes = 1024 * 1024;

    /// <summary>
    /// 需要的资源类型。
    /// </summary>
    private const string PackageBaseAddressType = "PackageBaseAddress/3.0.0";

    /// <summary>
    /// 请求服务索引使用的客户端。
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// 服务索引地址到包下载基址的缓存；失败的请求不缓存。
    /// </summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<Uri>>> _baseAddresses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 创建解析器。
    /// </summary>
    /// <param name="http">请求服务索引使用的客户端。</param>
    public NuGetPackageResolver(HttpClient http) => _http = http;

    /// <summary>
    /// 解析 nupkg 下载地址。
    /// </summary>
    /// <param name="serviceIndex">NuGet v3 服务索引地址。</param>
    /// <param name="packageId">包标识。</param>
    /// <param name="version">包版本。</param>
    /// <param name="ct">取消。</param>
    /// <exception cref="PluginStoreException">服务索引无法读取，或没有 PackageBaseAddress 资源。</exception>
    public async Task<Uri> ResolveAsync(string serviceIndex, string packageId, string version, CancellationToken ct)
    {
        var baseAddress = await GetBaseAddressAsync(serviceIndex, ct).ConfigureAwait(false);
        return BuildPackageUrl(baseAddress, packageId, version);
    }

    /// <summary>
    /// 按 PackageBaseAddress 拼出 nupkg 地址：包标识和版本都用小写，版本去掉构建元数据。
    /// </summary>
    internal static Uri BuildPackageUrl(Uri baseAddress, string packageId, string version)
    {
        var id = Uri.EscapeDataString(packageId.Trim().ToLowerInvariant());
        var plus = version.IndexOf('+');
        var normalized = Uri.EscapeDataString((plus >= 0 ? version[..plus] : version).Trim().ToLowerInvariant());
        var root = baseAddress.AbsoluteUri.EndsWith('/') ? baseAddress : new Uri(baseAddress.AbsoluteUri + "/");
        return new Uri(root, $"{id}/{normalized}/{id}.{normalized}.nupkg");
    }

    /// <summary>
    /// 取包下载基址，同一服务索引的并发请求只发一次；失败时移除记录，下次重新请求。
    /// </summary>
    private async Task<Uri> GetBaseAddressAsync(string serviceIndex, CancellationToken ct)
    {
        var lazy = _baseAddresses.GetOrAdd(serviceIndex,
            key => new Lazy<Task<Uri>>(() => LoadBaseAddressAsync(key)));
        try
        {
            return await lazy.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (lazy.Value.IsFaulted)
        {
            _baseAddresses.TryRemove(new(serviceIndex, lazy));
            throw;
        }
    }

    /// <summary>
    /// 请求服务索引并取出 PackageBaseAddress/3.0.0 资源地址。不随单次调用取消，结果供后续调用复用。
    /// </summary>
    private async Task<Uri> LoadBaseAddressAsync(string serviceIndex)
    {
        string json;
        try
        {
            using var response = await _http.GetAsync(serviceIndex, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxServiceIndexBytes)
            {
                throw new PluginStoreException($"NuGet 服务索引过大：{serviceIndex}");
            }

            json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new PluginStoreException($"无法读取 NuGet 服务索引 {serviceIndex}：{e.Message}", e);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("resources", out var resources) && resources.ValueKind == JsonValueKind.Array)
            {
                foreach (var resource in resources.EnumerateArray())
                {
                    if (resource.ValueKind == JsonValueKind.Object
                        && resource.TryGetProperty("@type", out var type)
                        && type.ValueKind == JsonValueKind.String
                        && type.GetString() == PackageBaseAddressType
                        && resource.TryGetProperty("@id", out var id)
                        && Uri.TryCreate(id.GetString(), UriKind.Absolute, out var address)
                        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
                    {
                        return address;
                    }
                }
            }
        }
        catch (JsonException e)
        {
            throw new PluginStoreException($"NuGet 服务索引格式错误 {serviceIndex}：{e.Message}", e);
        }

        throw new PluginStoreException($"NuGet 源 {serviceIndex} 不支持按包标识下载（缺少 {PackageBaseAddressType}）。");
    }
}
