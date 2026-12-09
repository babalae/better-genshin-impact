using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.LogParse.Core;
using BetterGenshinImpact.Helpers;

namespace BetterGenshinImpact.GameTask.LogParse;

public class TravelsDiaryDetailManager
{
    // 防止不同看板同时更新同一月的读改写过程。
    private static readonly SemaphoreSlim SyncGate = new(1, 1);
    public static string basePath = Global.Absolute(@"log\logparse");

    public static List<(int year, int month)> GetInvolvedMonths(List<LogParse.ConfigGroupEntity> configGroups, int delaySeconds = 0)
    {
        var months = new HashSet<(int year, int month)>();
        long offset = delaySeconds * TimeSpan.TicksPerSecond;
        foreach (var group in configGroups)
        {
            if ((group.StartDate ?? group.EndDate) is not { } from) continue;
            DateTime to = group.EndDate ?? from;
            var start = new DateTime(Math.Clamp(from.Ticks + offset, 0, DateTime.MaxValue.Ticks));
            var end = new DateTime(Math.Clamp(to.Ticks + offset, 0, DateTime.MaxValue.Ticks));
            var month = new DateTime(start.Year, start.Month, 1);
            while (month <= end)
            {
                months.Add((month.Year, month.Month));
                if (month.Year == end.Year && month.Month == end.Month) break;
                month = month.AddMonths(1);
            }
        }
        return months.OrderBy(m => m.year).ThenBy(m => m.month).ToList();
    }

    // UID 来自接口或用户可编辑的旧配置，必须是单段数字路径。
    private static string DiaryDirectory(GameInfo gameInfo)
    {
        string uid = gameInfo.GameUid;
        if (string.IsNullOrEmpty(uid) || !uid.All(char.IsAsciiDigit))
            throw new InvalidDataException("无效的原神角色 UID");
        return Path.Combine(basePath, uid, "travelsdiarydetail");
    }

    // 保留旧版响应的 JSON 结构，将同步元数据与成功取得的数据原子写入同一文件。
    private sealed class MonthCache : ApiResponse<ActionItem>
    {
        // 旧缓存没有请求起点，下次同步时补全。
        public DateTimeOffset? RequestStartedAt { get; set; }
    }

    // 月末之前开始的请求即使在次月完成，也要在下次同步时再检查一次。
    internal static bool IsMonthComplete(DateTimeOffset? requestStartedAt, int year, int month, TimeSpan serverOffset)
        => requestStartedAt >= new DateTimeOffset(year, month, 1, 0, 0, 0, serverOffset).AddMonths(1);

    // 兼容既有本地 JSON；损坏的月份在下一次同步时重新下载。
    private static MonthCache? ReadMonth(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var cached = JsonSerializer.Deserialize<MonthCache>(stream);
            return cached?.Retcode == 0 && cached.Data?.List != null ? cached : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    public static List<ActionItem> loadAllActionItems(GameInfo gameInfo, List<LogParse.ConfigGroupEntity> configGroups)
        => loadAllActionItems(gameInfo, GetInvolvedMonths(configGroups));

    public static List<ActionItem> loadAllActionItems(GameInfo gameInfo, List<(int year, int month)> ms)
    {
        string dir = DiaryDirectory(gameInfo);
        return ms.Distinct().SelectMany(m => ReadMonth(Path.Combine(dir, $"{m.year}_{m.month}.json"))?.Data.List ?? [])
            .Where(item => item != null && item.ActionId is 37 or 28 or 39 && MoraRangeMatcher.TryParseTimestamp(item.Time, out _))
            .OrderBy(item => item.Time, StringComparer.Ordinal).ToList();
    }

    /// <summary>同步最近三个月，失败时由调用方显示错误，完整获取的月份才替换磁盘文件。</summary>
    public static async Task<GameInfo> UpdateTravelsDiaryDetailManager(string cookie, CancellationToken cancellationToken = default)
    {
        await SyncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var ys = new YsClient();
            var roles = await ys.GetGenshinGameRolesAsync(cookie, cancellationToken).ConfigureAwait(false);
            var gameInfo = roles.Data.List?.FirstOrDefault() ?? throw new InvalidOperationException("未查询到绑定的原神角色");
            string dir = DiaryDirectory(gameInfo);
            // 目录由多进程共享，独占句柄跨 await 仍生效，进程退出时系统释放。
            Directory.CreateDirectory(dir);
            using var accountLock = new FileStream(Path.Combine(dir, ".sync.lock"), FileMode.OpenOrCreate,
                FileAccess.Write, FileShare.None);
            foreach (var (year, month) in GetCurrentAndPreviousTwoMonths())
            {
                string path = Path.Combine(dir, $"{year}_{month}.json");
                var cached = ReadMonth(path);
                // 只有在该月结束后成功同步过的历史月份才可跳过。
                if (IsMonthComplete(cached?.RequestStartedAt, year, month, ServerTimeHelper.GetServerTimeOffset())) continue;
                // 缺少新版同步元数据的旧缓存先全量拉取一次，避免沿用旧版同秒漏数边界后被永久标记为完整。
                bool hasSyncMetadata = cached?.RequestStartedAt is not null;
                var boundary = hasSyncMetadata ? cached!.Data.List.FirstOrDefault() : null;
                long threshold = 0;
                bool incremental = hasSyncMetadata && MoraRangeMatcher.TryParseTimestamp(boundary?.Time, out threshold);
                var requestStartedAt = DateTimeOffset.UtcNow;
                var response = await ys.GetTravelsDiaryDetailAsync(gameInfo, cookie, month, 2,
                    cancellationToken: cancellationToken, lastActionItem: boundary).ConfigureAwait(false);
                if (incremental)
                    response.Data.List.AddRange(cached!.Data.List.Where(item => item != null &&
                        MoraRangeMatcher.TryParseTimestamp(item.Time, out long ticks) && ticks < threshold));
                cancellationToken.ThrowIfCancellationRequested();
                var updated = new MonthCache { Retcode = response.Retcode, Message = response.Message,
                    Data = response.Data, RequestStartedAt = requestStartedAt };
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(updated));
            }
            return gameInfo;
        }
        finally
        {
            SyncGate.Release();
        }
    }

    static List<(int year, int month)> GetCurrentAndPreviousTwoMonths()
    {
        List<(int year, int month)> months = new List<(int year, int month)>();
        DateTimeOffset now = ServerTimeHelper.GetServerTimeNow();

        for (int i = 0; i < 3; i++)
        {
            int year = now.Year;
            int month = now.Month - i;

            // 如果月份小于 1，则向前推一年并调整月份
            if (month < 1)
            {
                month += 12;
                year -= 1;
            }

            months.Add((year, month));
        }

        return months;
    }

    public static string generHtmlMessage()
    {
        string htmlContent = @"
                        <!DOCTYPE html>
                        <html lang='zh'>
                        <head>
                            <meta charset='UTF-8'>
                            <meta name='viewport' content='width=device-width, initial-scale=1.0'>
                            <title>锄地统计说明</title>
                            <style>
                                body { font-family: Arial, sans-serif; margin: 20px; }
                                .content { padding: 20px; border-radius: 8px; box-shadow: 0 2px 8px rgba(0, 0, 0, 0.1); }
                                h1 { font-size: 24px; color: #333; }
                                p { font-size: 16px; color: #555; line-height: 1.6; }
                                a { color: #007bff; text-decoration: none; }
                                a:hover { text-decoration: underline; }
                                .cookie-input { margin-top: 15px; padding: 8px; width: 100%; max-width: 300px; border: 1px solid #ccc; border-radius: 4px; }
                            </style>
                        </head>
                        <body>
                            <div class='content'>
                                <h1>锄地统计说明</h1>
                                <p>锄地统计基于米游社旅行札记（不实时，有误差但不大），需要包含 <code>cookie_token_v2</code> 与 <code>ltoken_v2</code>（HttpOnly）的完整米游社 Cookie。</p>
                                <p><b>推荐方式：</b>直接在「日志分析」看板顶部点击 <b>「一键登录米游社」</b>，扫码登录后将自动提取完整 Cookie，无需手动按 F12。</p>
                                <p>首次获取最近 3 个月的全部数据，耗时较长。以后可点击看板顶部的「同步札记」获取新增记录。</p>
                            </div>
                        </body>
                        </html>";
        return htmlContent;
    }
}