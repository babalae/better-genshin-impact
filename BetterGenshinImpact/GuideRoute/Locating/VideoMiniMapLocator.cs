using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.GuideRoute.Routes;
using OpenCvSharp;
using WindowsPoint = System.Windows.Point;

namespace BetterGenshinImpact.GuideRoute.Locating;

/// <summary>
/// 视频小地图定位：检测小地图位置、裁剪、SIFT 定位。只在识别线程上使用。
/// 不使用 NavigationInstance：它会把位置广播给地图查看器，视频的位置会和玩家自己的混在一起
/// </summary>
/// <param name="detector">小地图位置检测</param>
/// <param name="store">保存裁出的小地图，供屏幕指引直接匹配</param>
public sealed class VideoMiniMapLocator(IVideoMiniMapDetector detector, VideoMiniMapStore store)
{
    /// <summary>地图匹配方式。固定使用 SIFT，不跟随用户设置</summary>
    private const string MatchingMethod = "SIFT";

    /// <summary>每隔多少秒（视频时间）检测一次小地图位置</summary>
    private const double DetectInterval = 5;

    /// <summary>连续定位失败多少次后重新检测</summary>
    private const int RedetectFailures = 3;

    /// <summary>新旧框的重合度达到多少时沿用旧框，避免检测抖动传到坐标上</summary>
    private const double SameBoxIoU = 0.9;

    /// <summary>只有视频时间相差多少秒以内的结果能当作上一个点</summary>
    private const double MaxPreviousSeconds = 3;

    /// <summary>按视频时间保存的成功结果。来回拖动进度条时，也能找到时间上最近的点</summary>
    private readonly SortedList<double, MiniMapMatchResult> _matches = [];

    /// <summary>当前的小地图位置，画面中没有小地图时为 null</summary>
    private Rect? _box;

    /// <summary>上次检测的视频时间</summary>
    private double _detectedAt;

    /// <summary>检测后连续定位失败的次数</summary>
    private int _failures;

    /// <summary>
    /// 换视频时清空
    /// </summary>
    /// <param name="videoId">新的视频标识</param>
    public void Reset(string videoId)
    {
        store.Reset(videoId);
        _matches.Clear();
        _box = null;
        _failures = 0;
    }

    /// <summary>
    /// 定位一帧画面
    /// </summary>
    /// <param name="frame">整帧画面，BGR 三通道</param>
    /// <param name="time">视频时间（秒）</param>
    public RouteSample Locate(Mat frame, double time)
    {
        UpdateBox(frame, time);
        if (_box is not { } box)
        {
            return new RouteSample(time, null, false);
        }

        using var miniMap = Crop(frame, box);
        store.Add(time, miniMap);
        if (Match(miniMap, FindPrevious(time)) is not { } match)
        {
            _failures++;
            return new RouteSample(time, null);
        }

        _failures = 0;
        _matches[time] = match;
        return new RouteSample(time, new RoutePosition(match.MapType!.Value, new WindowsPoint(match.ImagePosition.X, match.ImagePosition.Y)));
    }

    /// <summary>
    /// 按需重新检测小地图位置。没有检测到（菜单、大地图、过场动画）时不再定位，之后每帧都重新检测，
    /// 比拿着没有小地图的画面反复匹配快得多
    /// </summary>
    private void UpdateBox(Mat frame, double time)
    {
        if (_box != null && Math.Abs(time - _detectedAt) < DetectInterval && _failures < RedetectFailures)
        {
            return;
        }

        _detectedAt = time;
        _failures = 0;
        var detected = detector.Detect(frame);
        if (_box is not { } current || detected is not { } box || YoloMiniMapDetector.GetIoU(current, box) < SameBoxIoU)
        {
            _box = detected;
        }
    }

    /// <summary>
    /// 时间上最近的成功结果
    /// </summary>
    private MiniMapMatchResult? FindPrevious(double time)
    {
        // 样本之间隔 0.5 秒，附近只有几个，从后往前找即可
        var nearest = _matches.Keys.Reverse()
            .SkipWhile(key => key > time + MaxPreviousSeconds)
            .TakeWhile(key => key >= time - MaxPreviousSeconds)
            .Cast<double?>()
            .MinBy(key => Math.Abs(key!.Value - time));
        return nearest is { } found ? _matches[found] : null;
    }

    /// <summary>
    /// 先在上一个点附近匹配，失败时按分类结果逐张地图匹配。不做耗时数秒的全图匹配
    /// </summary>
    private static MiniMapMatchResult? Match(Mat miniMap, MiniMapMatchResult? previous)
    {
        if (previous?.MapType is { } mapType && GetMap(mapType).LocateMiniMap(miniMap, previous) is { } nearby)
        {
            return nearby;
        }

        return MiniMapSceneLocator.GetCandidates(miniMap)
            .Select(candidate => GetMap(candidate).LocateMiniMap(miniMap, null, allowFullSearch: false))
            .FirstOrDefault(match => match != null);
    }

    /// <summary>
    /// 取得 SIFT 地图，首次使用某张地图时会加载特征
    /// </summary>
    private static SceneBaseMap GetMap(MapTypes mapType) => (SceneBaseMap)MapManager.GetMap(mapType, MatchingMethod);

    /// <summary>
    /// 裁出小地图并缩放到 1080P 游戏中的大小，画面外的部分填黑
    /// </summary>
    private static Mat Crop(Mat frame, Rect box)
    {
        var visible = box & new Rect(0, 0, frame.Width, frame.Height);
        using var source = new Mat(frame, visible);
        using var square = new Mat();
        Cv2.CopyMakeBorder(source, square, visible.Top - box.Top, box.Bottom - visible.Bottom,
            visible.Left - box.Left, box.Right - visible.Right, BorderTypes.Constant, Scalar.Black);
        var size = MapAssets.MimiMapRect1080P.Size;
        return square.Resize(size, interpolation: box.Width > size.Width ? InterpolationFlags.Area : InterpolationFlags.Linear);
    }
}
