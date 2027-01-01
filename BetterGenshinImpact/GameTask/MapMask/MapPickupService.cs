using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Model.MaskMap;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 神瞳与宝箱的拾取记录，按账号保存。只记录在哪里捡到了什么，显示时再匹配到附近的点位，
/// 因此记录时不需要联网，更换地图数据源或语言后仍然有效
/// </summary>
public sealed class MapPickupService
{
    /// <summary>
    /// 记录与点位的最大距离（游戏单位）。超出时不标记，避免数据源缺少该点位时标到远处的点位上。
    /// 点位由人工标注，米游社与空荧酒馆的同一点位约 99% 相差 20 以内，同类点位的间距大多在 70 以上
    /// </summary>
    private const double MaxDistance = 20;

    /// <summary>
    /// 记录变化后触发，可能在任意线程
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// 读取账号的全部记录。文件内容无效时抛出异常
    /// </summary>
    public IReadOnlyList<MapPickupRecord> Load(AccountConfig account) => Locked(account, Read);

    /// <summary>
    /// 新增一条记录
    /// </summary>
    public void Add(AccountConfig account, MapPickupRecord record) =>
        Update(account, records => [.. records, record]);

    /// <summary>
    /// 删除指定的记录
    /// </summary>
    public void Remove(AccountConfig account, IEnumerable<MapPickupRecord> removed) =>
        Update(account, records => [.. records.ExceptBy(removed.Select(GetKey), GetKey)]);

    /// <summary>
    /// 把账号的全部记录导出到文件，返回导出的条数
    /// </summary>
    public int Export(AccountConfig account, string destination)
    {
        var records = Load(account);
        AtomicFile.WriteAllText(destination, JsonConvert.SerializeObject(records, Formatting.Indented));
        return records.Count;
    }

    /// <summary>
    /// 把文件中的记录合并到账号，已有的记录不重复添加。返回新增的条数
    /// </summary>
    public int Import(AccountConfig account, string source)
    {
        var imported = Read(source);
        var added = 0;
        Update(account, records =>
        {
            List<MapPickupRecord> merged = [.. records.Concat(imported).DistinctBy(GetKey)];
            added = merged.Count - records.Count;
            return merged;
        });
        return added;
    }

    /// <summary>
    /// 为每条记录找到同一地图上最近的同类点位，返回点位编号及其对应的记录。
    /// 同一点位可以对应多条记录；只比较平面距离，上下重叠的同类点位可能标错，由用户手动更正
    /// </summary>
    internal static Dictionary<string, List<MapPickupRecord>> Match(IEnumerable<MapPickupRecord> records, MapTypes map,
        IEnumerable<MaskMapPoint> points)
    {
        var pointsByItem = points.Where(point => point.PickupItem != null).ToLookup(point => point.PickupItem);
        var matches = new Dictionary<string, List<MapPickupRecord>>();
        foreach (var record in records.Where(record => record.Map == map))
        {
            var nearest = pointsByItem[record.Item]
                .Select(point => (Point: point, Distance: record.Positions.Min(p => GetDistance(p, point))))
                .Where(x => x.Distance <= MaxDistance)
                .OrderBy(x => x.Distance)
                .FirstOrDefault().Point;
            if (nearest == null)
            {
                continue;
            }

            if (!matches.TryGetValue(nearest.Id, out var matched))
            {
                matches[nearest.Id] = matched = [];
            }

            matched.Add(record);
        }

        return matches;
    }

    /// <summary>
    /// 角色位置与点位的平面距离（游戏单位）
    /// </summary>
    private static double GetDistance(MapPickupPosition position, MaskMapPoint point) =>
        Math.Sqrt(Math.Pow(position.X - point.GameX, 2) + Math.Pow(position.Y - point.GameY, 2));

    /// <summary>
    /// 判断是否为同一条记录。坐标是列表，不能直接用记录的相等比较
    /// </summary>
    private static (string, MapTypes, DateTimeOffset) GetKey(MapPickupRecord record) => (record.Item, record.Map, record.Time);

    /// <summary>
    /// 在同一把锁内完成读取、修改和写入，然后通知变化
    /// </summary>
    private void Update(AccountConfig account, Func<List<MapPickupRecord>, List<MapPickupRecord>> update)
    {
        Locked(account, path =>
        {
            AtomicFile.WriteAllText(path, JsonConvert.SerializeObject(update(Read(path))));
            return true;
        });
        Changed?.Invoke();
    }

    /// <summary>
    /// 独占访问账号的记录文件。分身进程记录拾取时，主程序可能正在导入同一账号，因此使用跨进程的锁
    /// </summary>
    private static T Locked<T>(AccountConfig account, Func<string, T> action)
    {
        // 没有对应的账号只出现在测试和临时配置中，与随账号保存的名单文件一致，放在 User 目录
        var directory = account.DirectoryPath.Length == 0 ? Global.Absolute("User") : account.DirectoryPath;
        var path = Path.GetFullPath(Path.Combine(directory, "MapPickups.json"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var mutex = new Mutex(false, $@"Local\BetterGI.MapPickups.{hash}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
            {
                throw new IOException("拾取记录正在被其他进程使用");
            }
        }
        catch (AbandonedMutexException)
        {
            // 上一个进程异常退出，锁已由本线程取得。文件是整体替换的，内容仍然完整
        }

        try
        {
            return action(path);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// 读取记录文件。文件不存在时返回空列表；内容无效时抛出异常，避免之后的写入覆盖原文件
    /// </summary>
    private static List<MapPickupRecord> Read(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var records = JsonConvert.DeserializeObject<List<MapPickupRecord>>(File.ReadAllText(path));
        return records?.All(record => record is { Item.Length: > 0, Positions.Count: > 0 }) == true
            ? records
            : throw new InvalidDataException("不是有效的拾取记录文件");
    }
}

/// <summary>
/// 一条拾取记录
/// </summary>
/// <param name="Item">神瞳或宝箱的中文名，取自 <see cref="MapPickupItem.Name"/></param>
/// <param name="Map">所在地图</param>
/// <param name="Positions">拾取时的角色位置。神瞳的提示晚于拾取出现，因此保存提示出现前经过的多个位置</param>
/// <param name="Time">记录时间</param>
public sealed record MapPickupRecord(
    string Item,
    [property: JsonConverter(typeof(StringEnumConverter))] MapTypes Map,
    IReadOnlyList<MapPickupPosition> Positions,
    DateTimeOffset Time);

/// <summary>
/// 游戏坐标中的一个位置
/// </summary>
/// <param name="X">游戏坐标 X</param>
/// <param name="Y">游戏坐标 Y</param>
public readonly record struct MapPickupPosition(double X, double Y);
