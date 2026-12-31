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
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GameTask.ResinPlan.Calendar;

/// <summary>
/// 提供体力活动日历：先使用内置数据，联网后用原神 WIKI（BWIKI）的活动数据补充移涌活动时间。
/// wiki 页面带语义属性（系列、开始时间、结束时间），可直接查询，不需要解析网页；结果缓存一天。
/// 米哈游公告接口只收录大型活动，不包含移涌活动，因此不使用。
/// </summary>
/// <param name="httpClientFactory">命名客户端工厂。</param>
/// <param name="cache">文件缓存。</param>
/// <param name="logger">日志。</param>
public sealed class ResinEventCalendarService(IHttpClientFactory httpClientFactory, IFileCache cache,
    ILogger<ResinEventCalendarService> logger)
{
    /// <summary>查询最近的移涌活动；服务端按开始时间倒序，20 条约覆盖两年。</summary>
    private static readonly string QueryUrl = "https://wiki.biligame.com/ys/api.php?action=ask&format=json&query="
        + Uri.EscapeDataString("[[分类:活动]][[系列::地脉移涌||盛材移涌||祝圣移涌]]|?系列|?开始时间|?结束时间|sort=开始时间|order=desc|limit=20");

    /// <summary>当前可用的日历；联网更新前为内置数据。</summary>
    public ResinEventCalendar Current { get; private set; } = ResinEventCalendar.BuiltIn;

    /// <summary>是否已经取得 wiki 数据。</summary>
    public bool IsUpdated { get; private set; }

    /// <summary>取得最新日历；网络不可用或数据无法解析时沿用已有日历，不抛出异常。</summary>
    /// <param name="ct">取消等待。</param>
    /// <returns>当前可用的日历。</returns>
    public async Task<ResinEventCalendar> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            var bytes = await cache.GetOrAddBytesAsync(CachePartitions.EventCalendar, QueryUrl, DownloadAsync, ct);
            if (bytes is not null)
            {
                Current = ResinEventCalendar.BuiltIn.Merge(Parse(Encoding.UTF8.GetString(bytes)));
                IsUpdated = true;
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            logger.LogInformation("活动日历更新失败，使用内置数据：{Message}", e.Message);
        }

        return Current;
    }

    /// <summary>解析 wiki 的语义查询结果；缺少字段或不认识的系列忽略。</summary>
    /// <param name="json">查询结果。</param>
    /// <returns>移涌活动的开放时间。</returns>
    /// <exception cref="JsonException">内容不是 JSON 对象。</exception>
    internal static IReadOnlyList<ResinEventWindow> Parse(string json)
    {
        // 没有结果时 results 是空数组，有结果时是“页面名 → 属性”的对象
        if (JObject.Parse(json).SelectToken("query.results") is not JObject results)
        {
            return [];
        }

        var windows = new List<ResinEventWindow>();
        foreach (var printouts in results.PropertyValues().Select(page => page["printouts"]).OfType<JObject>())
        {
            ResinCalendarEvent? kind = printouts["系列"]?.FirstOrDefault()?.ToString() switch
            {
                "地脉移涌" => ResinCalendarEvent.LeyLineOverflow,
                "盛材移涌" => ResinCalendarEvent.MaterialOverflow,
                "祝圣移涌" => ResinCalendarEvent.BlessingOverflow,
                _ => null
            };
            if (kind is { } value && ReadTime(printouts["开始时间"]) is { } start && ReadTime(printouts["结束时间"]) is { } end && start < end)
            {
                windows.Add(new ResinEventWindow(value, start, end));
            }
        }

        return windows;
    }

    /// <summary>下载查询结果；没有解析出活动时返回 null，不写入缓存，避免把错误页面保留一天。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>查询结果。</returns>
    private async Task<byte[]?> DownloadAsync(CancellationToken ct)
    {
        using var response = await httpClientFactory.CreateClient(HttpClientNames.GameApi).GetAsync(QueryUrl, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return Parse(Encoding.UTF8.GetString(bytes)).Count > 0 ? bytes : null;
    }

    /// <summary>读取日期属性。wiki 把填写的服务器时间当作 UTC 计算时间戳，按 UTC 还原即为服务器时间。</summary>
    /// <param name="property">日期属性的值列表。</param>
    /// <returns>服务器时间；没有填写时为 null。</returns>
    private static DateTime? ReadTime(JToken? property)
        => long.TryParse(property?.FirstOrDefault()?["timestamp"]?.ToString(), out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).DateTime
            : null;
}
