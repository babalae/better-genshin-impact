using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Infrastructure.Network;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.Cultivation;

/// <summary>
/// 提供养成资料：先使用内置资料，联网后用米游社观测枢更新，图标用养成计算器补充，新角色上线后不必等程序发版。
/// 每天最多更新一次；不知道资料用来做什么，快速运行和以后的培养目标共用。
/// </summary>
/// <param name="httpClientFactory">命名客户端工厂。</param>
/// <param name="cache">文件缓存。</param>
/// <param name="logger">日志。</param>
public sealed class CultivationCatalog(IHttpClientFactory httpClientFactory, IFileCache cache, ILogger<CultivationCatalog> logger)
{
    /// <summary>当前可用的资料；联网更新前为内置资料。</summary>
    public CultivationData Current { get; private set; } = CultivationData.BuiltIn;

    /// <summary>取得最新资料；网络不可用或数据无法解析时沿用已经取得的部分，不抛出异常。</summary>
    /// <param name="ct">取消等待。</param>
    /// <returns>当前可用的资料。</returns>
    public async Task<CultivationData> LoadAsync(CancellationToken ct = default)
    {
        var data = Current;
        try
        {
            // 1. 五个分类的列表：新增的词条和标签
            foreach (var section in Enum.GetValues<WikiSection>())
                data = data.Merge(section, await GetAsync(MihoyoWiki.GetListUrl(section), json => MihoyoWiki.ParseList(section, json), ct).ConfigureAwait(false));

            // 2. 内置资料中没有的角色、武器和首领材料再读取词条页，通常只有几个
            foreach (var (section, name, entry) in data.GetMissingDetails())
                data = data.Merge(section, await GetAsync(MihoyoWiki.GetDetailUrl(entry.Id),
                    json => new Dictionary<string, WikiEntry> { [name] = MihoyoWiki.ParseDetail(entry, json) }, ct).ConfigureAwait(false));

            // 3. 新角色、新武器和它们的材料还没有图标，从养成计算器补充；取不到时界面显示首字，下次更新再试
            foreach (var section in new[] { WikiSection.Characters, WikiSection.Weapons })
            {
                var names = data.GetNamesWithoutIcon(section);
                if (names.Count == 0) continue;
                var items = await GetAsync(MihoyoCalculator.GetListUrl(section), MihoyoCalculator.ParseList, ct, MihoyoCalculator.ListBody).ConfigureAwait(false);
                data = data.WithIcons(items.ToDictionary(item => item.Key, item => item.Value.Icon, StringComparer.Ordinal));
                foreach (var plans in names.Where(items.ContainsKey).Select(name => items[name].Plan).Chunk(MihoyoCalculator.BatchSize))
                    data = data.WithIcons(await GetAsync(MihoyoCalculator.ComputeUrl, MihoyoCalculator.ParseMaterials, ct,
                        MihoyoCalculator.GetComputeBody(plans)).ConfigureAwait(false));
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            logger.LogInformation("养成资料更新失败，使用已有资料：{Message}", e.Message);
        }

        return Current = data;
    }

    /// <summary>下载并解析一个地址，缓存的是解析后的内容；没有解析出内容时不写入缓存，避免把错误结果保留一天。</summary>
    /// <typeparam name="T">解析后的内容类型。</typeparam>
    /// <param name="url">接口地址。</param>
    /// <param name="parse">解析方法。</param>
    /// <param name="ct">取消等待。</param>
    /// <param name="calculatorBody">发给养成计算器的内容；读取观测枢时为 null。</param>
    /// <returns>以名称索引的内容。</returns>
    private async Task<Dictionary<string, T>> GetAsync<T>(string url, Func<string, Dictionary<string, T>> parse, CancellationToken ct, string? calculatorBody = null)
    {
        var bytes = await cache.GetOrAddBytesAsync(CachePartitions.Cultivation, url + calculatorBody, async token =>
        {
            using var request = new HttpRequestMessage(calculatorBody is null ? HttpMethod.Get : HttpMethod.Post, url);
            if (calculatorBody is not null)
            {
                request.Headers.Referrer = MihoyoCalculator.Referrer;
                request.Content = new StringContent(calculatorBody, Encoding.UTF8, "application/json");
            }

            using var response = await httpClientFactory.CreateClient(HttpClientNames.GameApi).SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var entries = parse(json);
            return entries.Count > 0 ? Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(entries)) : null;
        }, ct).ConfigureAwait(false);
        return bytes is null ? [] : JsonConvert.DeserializeObject<Dictionary<string, T>>(Encoding.UTF8.GetString(bytes)) ?? [];
    }
}
