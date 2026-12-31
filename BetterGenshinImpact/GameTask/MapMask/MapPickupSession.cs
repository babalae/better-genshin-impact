using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask.Track;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>一段连续启用的拾取识别。截图线程投递交互，小地图线程提供同一时段的角色坐标。</summary>
internal sealed class MapPickupSession(MapPickupService service, IOcrService ocr, AccountConfig account, string source,
    string language, ILogger logger, MapInferenceWorkers workers)
{
    /// <summary>交互可能落在两次小地图采样之间，按发生时间等待下一次定位。</summary>
    private readonly ConcurrentQueue<(TimeSpan At, MapPickupItem Item)> _chests = new();

    /// <summary>截图线程按交互名称去除按键连发。</summary>
    private (TimeSpan At, MapPickupItem? Item) _lastChest;

    /// <summary>获得文字晚于实际拾取，短暂保留同地图上连续的定位，不依赖轨迹文件开关。</summary>
    private readonly List<MapTrackSample> _oculusLocations = [];

    /// <summary>只回看提示出现前的短时间，避免匹配到较早经过的神瞳。</summary>
    private static readonly TimeSpan OculusLookback = TimeSpan.FromSeconds(2.5);

    /// <summary>下一次可采样获得列表的时间，仅在小地图线程使用。</summary>
    private TimeSpan _nextOcr;

    /// <summary>同一时间最多识别一个裁剪区域。</summary>
    private int _ocrRunning;

    /// <summary>待处理项沿用会话固定的账号及来源，补记时仍使用原始地图、坐标和有效性检查。</summary>
    private sealed record PendingPickup(MapTypes Map, Point2f[] Positions, MapPickupItem Item, TimeSpan At, Func<bool> IsCurrent)
    {
        /// <summary>最近见到同一提示的截图时间。</summary>
        internal TimeSpan LastSeen { get; set; } = At;

        /// <summary>已停止主动查询，等待下一次同类点位结果。</summary>
        internal bool Waiting { get; set; }
    }

    /// <summary>只在锁内更新队列和去重时间，查询与落盘在锁外完成。</summary>
    private readonly List<PendingPickup> _pending = [];

    /// <summary>仅保存确认为已记录的神瞳提示。</summary>
    private PendingPickup? _lastOculus;

    /// <summary>账号、游戏语言或地图来源发生变化时，丢弃旧会话的待处理结果。</summary>
    public bool Matches(AllConfig config) => account == config.Account
        && source == account.MapMaskConfig.GetDataSourceKey()
        && language == config.OtherConfig.GameCultureInfoName;

    /// <summary>在定位节流判断之前保留本帧交互，过期的交互不能套用传送后的坐标。</summary>
    public void OnCapture(string? interaction, TimeSpan now)
    {
        if (interaction != null && MapPickupItem.FromInteraction(interaction, language) is { } chest)
        {
            if (chest != _lastChest.Item || now - _lastChest.At >= TimeSpan.FromMilliseconds(500))
            {
                _chests.Enqueue((now, chest));
            }

            _lastChest = (now, chest);
        }
    }

    /// <summary>只由定位线程维护。切图、定位中断或位置跳变时禁止回看上一个地点。</summary>
    internal void AddLocation(MapTypes map, Point2f player, TimeSpan at)
    {
        var sample = new MapTrackSample(at, map, player.X, player.Y, MapTrackMotion.Normal);
        if (_oculusLocations.Count > 0)
        {
            var previous = _oculusLocations[^1];
            var gap = at - previous.Time;
            if (gap <= TimeSpan.Zero || gap > TimeSpan.FromSeconds(1) || !MapTrackSampler.CanConnect(previous, sample))
            {
                _oculusLocations.Clear();
            }
        }

        _oculusLocations.Add(sample);
        while (at - _oculusLocations[0].Time > OculusLookback)
        {
            _oculusLocations.RemoveAt(0);
        }
    }

    /// <summary>与裁剪图同时固定坐标，后台 OCR 及网络重试均不能读取后续位置。</summary>
    internal Point2f[] SnapshotLocations() =>
        _oculusLocations.Select(p => new Point2f((float)p.X, (float)p.Y)).ToArray();

    /// <summary>只在主界面成功定位后处理交互和获得列表，网络及 OCR 均在后台执行。</summary>
    public void OnLocated(Mat frame, MapTypes map, Point2f player, TimeSpan at, Func<bool> isCurrent)
    {
        // 即使本帧跳过 OCR，也要留下飞行经过神瞳时的坐标。宝箱只使用交互后的定位。
        AddLocation(map, player, at);
        while (_chests.TryPeek(out var chest) && chest.At <= at)
        {
            _chests.TryDequeue(out _);
            if (at - chest.At <= TimeSpan.FromSeconds(1))
            {
                _ = RecordAsync(map, [player], chest.Item, chest.At, isCurrent);
            }
        }

        if (at < _nextOcr || Volatile.Read(ref _ocrRunning) != 0) return;
        _nextOcr = at + TimeSpan.FromMilliseconds(500);

        // 原始截图随定位任务释放，仅将左侧获得列表的小块副本交给 OCR。
        using var roi = new Mat(frame, RewardArea(frame.Width, frame.Height));
        var positions = SnapshotLocations();
        var reward = roi.Clone();
        Interlocked.Exchange(ref _ocrRunning, 1);
        if (!workers.TryRun(Recognize))
        {
            // 退出与投递并发时，后台没有接管裁剪图。
            reward.Dispose();
            Volatile.Write(ref _ocrRunning, 0);
        }

        // 关停等待覆盖推理和裁剪图释放，无需等待网络。
        void Recognize()
        {
            using (reward)
            {
                try
                {
                    if (!isCurrent()) return;
                    var item = RecognizeOculus(ocr, reward, language);
                    if (item != null) _ = RecordAsync(map, positions, item, at, isCurrent);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "识别神瞳获得列表失败");
                }
                finally
                {
                    Volatile.Write(ref _ocrRunning, 0);
                }
            }
        }
    }

    /// <summary>先登记原始事件，再异步查询。查询中的连续提示合并到同一项，成功记录才提交去重。</summary>
    internal Task RecordAsync(MapTypes map, Point2f[] positions, MapPickupItem item, TimeSpan at, Func<bool> isCurrent)
    {
        if (!isCurrent()) return Task.CompletedTask;
        var pickup = new PendingPickup(map, positions, item, at, isCurrent);
        lock (_pending)
        {
            if (!item.IsChest)
            {
                var previous = _pending.LastOrDefault(p => p.Map == map && p.Item == item) ?? _lastOculus;
                if (previous != null && previous.Map == map && previous.Item == item && at - previous.LastSeen < TimeSpan.FromSeconds(3))
                {
                    previous.LastSeen = at;
                    return Task.CompletedTask;
                }
            }

            _pending.Add(pickup);
        }

        // 即使命中内存缓存，文件写入也不占用定位或 OCR 工作线程。
        return Task.Run(() => ResolveAsync(pickup));
    }

    /// <summary>同地图同类型的成功查询可顺带补记此前失败的拾取，无需为旧事件反复请求接口。</summary>
    private async Task ResolveAsync(PendingPickup pickup)
    {
        var candidates = await service.QueryAsync(account, pickup.Map, pickup.Item, pickup.IsCurrent).ConfigureAwait(false);
        if (!pickup.IsCurrent()) return;

        List<PendingPickup> batch;
        lock (_pending)
        {
            if (candidates == null)
            {
                pickup.Waiting = true;
                return;
            }

            // 领取待补记项，防止两个同时返回的查询重复处理。
            batch = _pending.Where(p => p.Waiting && p.Map == pickup.Map && p.Item == pickup.Item).ToList();
            foreach (var earlier in batch) earlier.Waiting = false;
            batch.Add(pickup);
        }

        foreach (var entry in batch)
        {
            if (!entry.IsCurrent()) continue;
            var result = service.Record(account, source, entry.Map, entry.Positions, entry.Item, entry.IsCurrent, candidates);
            lock (_pending)
            {
                if (result == MapPickupResult.Pending)
                {
                    entry.Waiting = true;
                    continue;
                }

                _pending.Remove(entry);
                if (result == MapPickupResult.Recorded && !entry.Item.IsChest
                    && (_lastOculus == null || entry.LastSeen > _lastOculus.LastSeen))
                {
                    _lastOculus = entry;
                }
            }
        }
    }

    /// <summary>以画面左侧中线为锚点。1080p 下文字从 x≈161 开始，容纳多行上滚和数量。</summary>
    internal static Rect RewardArea(int width, int height)
    {
        var scale = Math.Min(width / 1920d, height / 1080d);
        return new Rect((int)(145 * scale), height / 2 - (int)(110 * scale),
            (int)(260 * scale), (int)(280 * scale));
    }

    /// <summary>逐行匹配完整神瞳名称，忽略低置信度的文字和其他奖励。</summary>
    internal static MapPickupItem? RecognizeOculus(IOcrService ocr, Mat reward, string language)
    {
        foreach (var line in ocr.OcrResult(reward).Regions)
        {
            if (line.Score >= 0.8f && MapPickupItem.FromReward(line.Text, language) is { } item)
            {
                return item;
            }
        }

        return null;
    }
}
