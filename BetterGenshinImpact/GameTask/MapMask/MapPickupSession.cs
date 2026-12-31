using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>一段连续启用的拾取识别。截图线程投递交互，小地图线程提供同一时段的角色坐标。</summary>
internal sealed class MapPickupSession(MapPickupService service, IOcrService ocr, AccountConfig account, string source,
    string language, ILogger logger)
{
    /// <summary>交互可能落在两次小地图采样之间，按发生时间等待下一次定位。</summary>
    private readonly ConcurrentQueue<(TimeSpan At, MapPickupItem Item)> _chests = new();

    /// <summary>截图线程按交互名称去除按键连发。</summary>
    private (TimeSpan At, MapPickupItem? Item) _lastChest;

    /// <summary>下一次可采样获得列表的时间，仅在小地图线程使用。</summary>
    private TimeSpan _nextOcr;

    /// <summary>同一时间最多识别一个裁剪区域。</summary>
    private int _ocrRunning;

    /// <summary>滤除连续多帧显示的同一神瞳提示。</summary>
    private MapPickupItem? _lastOculus;

    /// <summary>最后一次看见该提示的截图时间。</summary>
    private TimeSpan _lastSeen;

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

    /// <summary>只在主界面成功定位后处理交互和获得列表，网络及 OCR 均在后台执行。</summary>
    public void OnLocated(Mat frame, MapTypes map, Point2f player, TimeSpan at, Func<bool> isCurrent)
    {
        while (_chests.TryPeek(out var chest) && chest.At <= at)
        {
            _chests.TryDequeue(out _);
            if (at - chest.At <= TimeSpan.FromSeconds(1))
            {
                var item = chest.Item;
                _ = Task.Run(() => service.RecordAsync(account, source, map, player, item, isCurrent));
            }
        }

        if (at < _nextOcr || Volatile.Read(ref _ocrRunning) != 0) return;
        _nextOcr = at + TimeSpan.FromMilliseconds(500);

        // 原始截图随定位任务释放，仅将左侧获得列表的小块副本交给 OCR。
        using var roi = new Mat(frame, RewardArea(frame.Width, frame.Height));
        var reward = roi.Clone();
        Interlocked.Exchange(ref _ocrRunning, 1);
        _ = Task.Run(() =>
        {
            using (reward)
            {
                try
                {
                    if (!isCurrent()) return;
                    var item = RecognizeOculus(ocr, reward, language);
                    if (item == null) return;

                    var repeated = item == _lastOculus && at - _lastSeen < TimeSpan.FromSeconds(3);
                    _lastOculus = item;
                    _lastSeen = at;
                    if (!repeated)
                    {
                        _ = service.RecordAsync(account, source, map, player, item, isCurrent);
                    }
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
        });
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
