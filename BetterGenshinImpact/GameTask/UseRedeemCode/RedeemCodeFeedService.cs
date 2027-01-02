using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;
using BetterGenshinImpact.Infrastructure.Network;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.UseRedeemCode;

/// <summary>
/// 下载 BetterGI 维护的兑换码动态，并按服务器和有效期筛选。
/// </summary>
/// <param name="httpClientFactory">HTTP 客户端工厂。</param>
public sealed class RedeemCodeFeedService(IHttpClientFactory httpClientFactory)
{
    /// <summary>
    /// 兑换码动态的下载地址。
    /// </summary>
    private const string CodesJsonUrl = "https://cnb.cool/bettergi/genshin-redeem-code/-/git/raw/main/codes.json";

    /// <summary>
    /// 国际服动态的标题前缀。
    /// </summary>
    private const string GlobalServerTitlePrefix = "[国际服]";

    /// <summary>
    /// 下载全部兑换码动态。网络或格式错误直接抛出，由调用方处理。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>兑换码动态。</returns>
    public async Task<List<FeedItem>> GetFeedsAsync(CancellationToken ct = default)
    {
        using var client = httpClientFactory.CreateClient(HttpClientNames.Default);
        using var response = await client.GetAsync(CodesJsonUrl, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonConvert.DeserializeObject<List<FeedItem>>(json) ?? [];
    }

    /// <summary>
    /// 取出适用于指定服务器且未过期的兑换码。没有写有效期或格式无法识别时视为未过期，由游戏判断。
    /// </summary>
    /// <param name="feeds">兑换码动态。</param>
    /// <param name="server">账号所在的服务器。</param>
    /// <param name="today">今天的日期；有效期当天仍算有效。</param>
    /// <returns>去重后的兑换码，保持动态中的顺序。</returns>
    public static List<string> GetValidCodes(IEnumerable<FeedItem?> feeds, RedeemCodeServerType server, DateTime today)
    {
        return GetValidFeeds(feeds, today)
            .Where(feed => GetServerType(feed) == server)
            .SelectMany(feed => feed.Codes ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 取出当前仍可用于兑换的条目：有效期未过且至少有一个非空兑换码。
    /// </summary>
    /// <param name="feeds">兑换码动态。</param>
    /// <param name="today">今天的日期；有效期当天仍算有效。</param>
    /// <returns>有效期内的条目，保持原顺序。</returns>
    public static List<FeedItem> GetValidFeeds(IEnumerable<FeedItem?> feeds, DateTime today)
    {
        return feeds
            .OfType<FeedItem>()
            .Where(feed => IsWithinValidDate(feed, today)
                           && feed.Codes?.Any(code => !string.IsNullOrWhiteSpace(code)) == true)
            .ToList();
    }

    /// <summary>
    /// 判断条目的有效期是否未过；没有写有效期或格式无法识别时视为未过期，由游戏判断。
    /// </summary>
    /// <param name="feed">兑换码动态。</param>
    /// <param name="today">今天的日期；有效期当天仍算有效。</param>
    /// <returns>仍在有效期内时为 true。</returns>
    private static bool IsWithinValidDate(FeedItem feed, DateTime today)
    {
        return !DateTime.TryParse(feed.Valid, CultureInfo.InvariantCulture, DateTimeStyles.None, out var valid)
               || valid.Date >= today.Date;
    }

    /// <summary>
    /// 按 UID 判断账号所在的服务器：从右数第 9 位为 6～9 的是国际服，其余是国服。
    /// </summary>
    /// <param name="uid">9 或 10 位 UID。</param>
    /// <returns>服务器类型。</returns>
    public static RedeemCodeServerType GetServerTypeByUid(int uid)
        => uid / 100_000_000 % 10 >= 6 ? RedeemCodeServerType.Global : RedeemCodeServerType.Cn;

    /// <summary>
    /// 按服务器拆分兑换码动态，并补充是否带标签的显示状态。
    /// </summary>
    public static (List<FeedItem> CnFeeds, List<FeedItem> GlobalFeeds) SplitByServer(IEnumerable<FeedItem?> items)
    {
        var cnFeeds = new List<FeedItem>();
        var globalFeeds = new List<FeedItem>();

        foreach (var feed in items)
        {
            if (feed is null)
            {
                continue;
            }

            feed.HasTag = !string.IsNullOrWhiteSpace(feed.Tag);

            if (GetServerType(feed) == RedeemCodeServerType.Global)
            {
                globalFeeds.Add(feed);
            }
            else
            {
                cnFeeds.Add(feed);
            }
        }

        return (cnFeeds, globalFeeds);
    }

    /// <summary>
    /// 按标题前缀判断一条动态适用的服务器。
    /// </summary>
    public static RedeemCodeServerType GetServerType(FeedItem feed)
    {
        return feed.Title?.StartsWith(GlobalServerTitlePrefix, StringComparison.OrdinalIgnoreCase) == true
            ? RedeemCodeServerType.Global
            : RedeemCodeServerType.Cn;
    }

    /// <summary>
    /// 取最新一条动态的时间作为版本，用于判断是否有更新。
    /// </summary>
    public static string GetFeedVersion(IEnumerable<FeedItem> items)
    {
        return items
            .Select(item => item.Time?.Trim())
            .OfType<string>()
            .Where(time => !string.IsNullOrEmpty(time))
            .OrderByDescending(time => time, StringComparer.Ordinal)
            .FirstOrDefault() ?? string.Empty;
    }

    /// <summary>
    /// 判断有效动态的版本是否比已读版本更新，避免有效条目过期后版本回退被当成更新。
    /// </summary>
    /// <param name="version">当前有效动态的最新时间。</param>
    /// <param name="lastReadVersion">上次查看时记录的已读版本。</param>
    /// <returns>版本比已读版本更新时为 true。</returns>
    public static bool IsNewerFeedVersion(string? version, string? lastReadVersion)
    {
        return !string.IsNullOrEmpty(version)
               && string.CompareOrdinal(version, lastReadVersion ?? string.Empty) > 0;
    }
}
