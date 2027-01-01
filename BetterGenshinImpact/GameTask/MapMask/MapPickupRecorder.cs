using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.MapMask.Track;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 识别玩家拾取的神瞳和打开的宝箱，连同角色位置写入拾取记录。由地图遮罩触发器驱动：
/// 截图线程识别拾取，小地图后台线程提供角色位置
/// </summary>
/// <param name="config">配置根</param>
/// <param name="service">拾取记录</param>
/// <param name="logger">日志</param>
internal sealed class MapPickupRecorder(AllConfig config, MapPickupService service, ILogger logger)
{
    /// <summary>
    /// 神瞳提示的识别间隔。提示会停留数秒，不需要每帧识别
    /// </summary>
    private static readonly TimeSpan RewardInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 神瞳的提示晚于拾取出现，玩家可能已经飞过，因此回看这段时间内经过的位置
    /// </summary>
    private static readonly TimeSpan Lookback = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// 两次定位间隔超过它时，不再认为位置是连续的；也是宝箱可用的定位的最长时间
    /// </summary>
    private static readonly TimeSpan MaxLocationGap = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 保留的位置的最短间隔。小地图遮罩开启时每帧都会定位，不需要全部保存
    /// </summary>
    private static readonly TimeSpan MinLocationGap = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// 持续按下拾取键时，同一个宝箱在这段时间内只记录一次
    /// </summary>
    private static readonly TimeSpan ChestRepeat = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 同一条神瞳提示会被识别多次，在这段时间内只记录一次
    /// </summary>
    private static readonly TimeSpan OculusRepeat = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 最近经过的位置，由小地图后台线程写入、截图线程读取，访问时加锁
    /// </summary>
    private readonly List<MapTrackSample> _locations = [];

    /// <summary>
    /// 下一次识别神瞳提示的时间
    /// </summary>
    private TimeSpan _nextRewardTime;

    /// <summary>
    /// 最近一次记录的物品，以及最后一次看到它的时间
    /// </summary>
    private (MapPickupItem Item, TimeSpan Time)? _last;

    /// <summary>
    /// 上报一次成功的定位。切换地图、传送或定位中断后，丢弃之前的位置
    /// </summary>
    /// <param name="location">定位结果</param>
    public void ReportLocation(MapTrackSample location)
    {
        lock (_locations)
        {
            if (_locations.Count > 0)
            {
                var previous = _locations[^1];
                var gap = location.Time - previous.Time;
                if (gap < MinLocationGap)
                {
                    return;
                }

                if (gap > MaxLocationGap || !MapTrackSampler.CanConnect(previous, location))
                {
                    _locations.Clear();
                }
            }

            _locations.Add(location);
            _locations.RemoveAll(x => location.Time - x.Time > Lookback);
        }
    }

    /// <summary>
    /// 识别一帧截图中的拾取
    /// </summary>
    /// <param name="content">截图，包含自动拾取在本帧中操作的物品</param>
    /// <param name="now">截图时间</param>
    public void OnCapture(CaptureContent content, TimeSpan now)
    {
        var language = config.OtherConfig.GameCultureInfoName;

        // 宝箱：自动拾取的优先级更高，本帧的交互已经完成。按下交互键不代表宝箱已经打开，误记由用户手动取消
        if (content.AutoPickText is { } text && MapPickupItem.FromInteraction(text, language) is { } chest)
        {
            Record(chest, now);
        }

        // 神瞳：自动拾取识别不到，从左侧的获得列表识别
        var region = content.CaptureRectArea;
        if (now < _nextRewardTime || !Bv.IsInMainUi(region))
        {
            return;
        }

        _nextRewardTime = now + RewardInterval;
        using var reward = new Mat(region.SrcMat, GetRewardArea(region.Width, region.Height));
        if (RecognizeOculus(OcrFactory.Paddle, reward, language) is { } oculus)
        {
            Record(oculus, now);
        }
    }

    /// <summary>
    /// 记录一次拾取，跳过对同一次拾取的重复识别。没有可用的位置时不记录，下次识别到时再试
    /// </summary>
    /// <param name="item">拾取的物品</param>
    /// <param name="now">识别时间</param>
    internal void Record(MapPickupItem item, TimeSpan now)
    {
        if (_last is { } last && last.Item == item && now - last.Time < (item.IsChest ? ChestRepeat : OculusRepeat))
        {
            _last = (item, now);
            return;
        }

        MapTrackSample[] locations;
        lock (_locations)
        {
            locations = [.. _locations.Where(x => now - x.Time <= Lookback)];
        }

        if (locations.Length == 0 || now - locations[^1].Time > MaxLocationGap)
        {
            logger.LogDebug("识别到 {Item}，但没有可用的角色位置", item.Name);
            return;
        }

        // 打开宝箱时角色就在旁边，只取最近的位置
        var positions = (item.IsChest ? locations[^1..] : locations)
            .Select(x => new MapPickupPosition(Math.Round(x.X, 1), Math.Round(x.Y, 1)))
            .ToList();
        try
        {
            service.Add(config.Account, new MapPickupRecord(item.Name, locations[^1].MapType, positions, DateTimeOffset.Now));
            _last = (item, now);
            logger.LogInformation("地图遮罩：已记录 {Item}", item.Name);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "地图遮罩：记录 {Item} 失败", item.Name);
        }
    }

    /// <summary>
    /// 左侧获得列表的文字区域，以画面左侧的中线为基准，容纳向上滚动的多行文字
    /// </summary>
    /// <param name="width">截图宽度</param>
    /// <param name="height">截图高度</param>
    internal static Rect GetRewardArea(int width, int height)
    {
        var scale = Math.Min(width / 1920d, height / 1080d);
        return new Rect((int)(145 * scale), height / 2 - (int)(110 * scale), (int)(260 * scale), (int)(280 * scale));
    }

    /// <summary>
    /// 从获得列表中识别神瞳，忽略低置信度的文字和其他物品
    /// </summary>
    /// <param name="ocr">文字识别</param>
    /// <param name="reward">获得列表的截图</param>
    /// <param name="language">游戏语言</param>
    internal static MapPickupItem? RecognizeOculus(IOcrService ocr, Mat reward, string language) =>
        ocr.OcrResult(reward).Regions
            .Where(line => line.Score >= 0.8f)
            .Select(line => MapPickupItem.FromReward(line.Text, language))
            .FirstOrDefault(item => item != null);
}
