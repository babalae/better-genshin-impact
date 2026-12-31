using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Model.MaskMap;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>按当前地图与物品类别查找拾取点，按账号保存记录，供遮罩和导出命令读取。</summary>
public sealed class MapPickupService(IMaskMapPointService points, IOcrService ocr, ILogger<MapPickupService> logger)
{
    /// <summary>限制二维匹配距离，避免缺失点位或定位漂移时标到远处。</summary>
    private const double MaxDistance = 12;

    /// <summary>串行化同一进程中的读取、去重与原子替换。</summary>
    private readonly object _gate = new();

    /// <summary>记录写入成功后通知遮罩刷新。可能在后台线程触发。</summary>
    public event Action? Changed;

    /// <summary>使用当前账号与全局 OCR 代理创建会话，配置切换时重建。</summary>
    internal MapPickupSession CreateSession(AllConfig config)
    {
        var account = config.Account;
        return new MapPickupSession(this, ocr, account, account.MapMaskConfig.GetDataSourceKey(),
            config.OtherConfig.GameCultureInfoName, logger);
    }

    /// <summary>仅查询本次识别出的类型，无需事先在遮罩中勾选。</summary>
    internal async Task RecordAsync(AccountConfig account, string source, MapTypes map, Point2f player,
        MapPickupItem item, Func<bool> isCurrent)
    {
        try
        {
            // 数据源及运行账号都可能在请求期间变化，每次查询和写盘前校验本次截图所属会话。
            if (!isCurrent()) return;
            var provider = account.MapMaskConfig.MapPointApiProvider;
            var categories = await points.GetLabelCategoriesAsync().ConfigureAwait(false);
            var labels = categories.SelectMany(category => category.Children)
                .Where(label => item.Matches(label, provider)).ToList();
            if (!isCurrent() || labels.Count == 0) return;

            var result = await points.GetPointsAsync(map, labels).ConfigureAwait(false);
            var nearest = FindNearest(result.Points, player);
            if (nearest == null)
            {
                logger.LogDebug("未在 {Map} 当前位置附近找到 {Item} 点位", map, item.Name);
                return;
            }

            var record = new MapPickupRecord(source, map.ToString(), nearest.Id, nearest.LabelId,
                item.Name, item.IsChest, nearest.GameX, nearest.GameY, DateTimeOffset.Now);
            lock (_gate)
            {
                if (!isCurrent()) return;
                var path = GetPath(account);
                var records = Read(path);
                // 先找最近点再去重，防止同一提示的下一帧误标旁边另一只宝箱。
                if (records.Any(r => r.Source == source && r.Map == record.Map && r.PointId == nearest.Id))
                {
                    return;
                }

                records.Add(record);
                AtomicFile.WriteAllText(path, JsonConvert.SerializeObject(records));
            }

            logger.LogInformation("地图遮罩已记录 {Item}，点位 {PointId}", item.Name, nearest.Id);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "地图遮罩记录 {Item} 失败", item.Name);
        }
    }

    /// <summary>在同类型点位中比较游戏平面坐标，排除无标识或超出距离限制的点位。</summary>
    internal static MaskMapPoint? FindNearest(IReadOnlyList<MaskMapPoint> candidates, Point2f player)
    {
        MaskMapPoint? nearest = null;
        var best = MaxDistance * MaxDistance;
        foreach (var point in candidates)
        {
            var dx = player.X - point.GameX;
            var dy = player.Y - point.GameY;
            var distance = dx * dx + dy * dy;
            if (distance <= best && !string.IsNullOrWhiteSpace(point.Id))
            {
                nearest = point;
                best = distance;
            }
        }

        return nearest;
    }

    /// <summary>取得当前地图的已记录点位。文件损坏时仍允许正常查看地图。</summary>
    internal Dictionary<string, MapPickupRecord> GetRecords(AccountConfig account, MapTypes map)
    {
        try
        {
            var source = account.MapMaskConfig.GetDataSourceKey();
            var mapName = map.ToString();
            lock (_gate)
            {
                return Read(GetPath(account)).Where(r => r.Source == source && r.Map == mapName)
                    .ToDictionary(r => r.PointId, StringComparer.Ordinal);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "读取地图拾取记录失败");
            return [];
        }
    }

    /// <summary>导出当前账号所有地图和数据源的神瞳与宝箱记录。</summary>
    public int Export(AccountConfig account, string destination)
    {
        lock (_gate)
        {
            var records = Read(GetPath(account));
            AtomicFile.WriteAllText(destination, JsonConvert.SerializeObject(records, Formatting.Indented));
            return records.Count;
        }
    }

    /// <summary>拾取进度随账号存放，独立于手动隐藏和筛选状态。</summary>
    private static string GetPath(AccountConfig account) =>
        Path.Combine(account.DirectoryPath.Length == 0 ? Global.Absolute("User") : account.DirectoryPath, "MapPickups.json");

    /// <summary>只有首次使用才返回空列表，已有文件解析失败时禁止覆盖。</summary>
    private static List<MapPickupRecord> Read(string path)
    {
        if (!File.Exists(path)) return [];
        return JsonConvert.DeserializeObject<List<MapPickupRecord>>(File.ReadAllText(path))
            ?? throw new InvalidDataException("地图拾取记录无效");
    }
}

/// <summary>一条本地拾取记录。坐标为地图点位的游戏坐标，时间包含时区。</summary>
/// <param name="Source">地图数据源。</param>
/// <param name="Map">地图名称。</param>
/// <param name="PointId">数据源内的点位编号。</param>
/// <param name="LabelId">点位的实际标签编号。</param>
/// <param name="Item">神瞳或宝箱名称。</param>
/// <param name="IsChest">是否为宝箱。</param>
/// <param name="GameX">游戏坐标 X。</param>
/// <param name="GameY">游戏坐标 Y。</param>
/// <param name="RecordedAt">记录时间。</param>
internal sealed record MapPickupRecord(string Source, string Map, string PointId, string LabelId,
    string Item, bool IsChest, double GameX, double GameY, DateTimeOffset RecordedAt);
