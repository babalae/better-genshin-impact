using System;
using OpenCvSharp;
using Vector = System.Windows.Vector;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 用玩家的小地图与视频当前画面的小地图直接匹配，并确认结果可信。每次只能处理一张
/// </summary>
/// <param name="store">视频小地图</param>
public sealed class MiniMapPairLocator(VideoMiniMapStore store) : IDisposable
{
    /// <summary>相邻两次结果相差多少像素以内算一致</summary>
    private const double SameOffset = 10;

    /// <summary>上一次结果多少毫秒以内有效</summary>
    private const long PreviousLifetime = 2000;

    /// <summary>匹配</summary>
    private readonly MiniMapPairMatcher _matcher = new();

    /// <summary>上一次的匹配结果</summary>
    private Vector _previous;

    /// <summary>上一次匹配成功的时刻（毫秒），没有时为 null</summary>
    private long? _previousAt;

    /// <summary>
    /// 求视频人物相对玩家的位移（小地图像素），匹配不上或还没有确认时返回 null。
    /// 相距很远的两张图偶尔也会匹配成功，但结果不会稳定，因此连续两次一致才采用
    /// </summary>
    /// <param name="player">玩家的小地图，灰度图</param>
    /// <param name="videoId">视频标识</param>
    /// <param name="time">播放位置（视频秒数）</param>
    /// <param name="now">当前时刻（毫秒）</param>
    public Vector? Locate(Mat player, string videoId, double time, long now)
    {
        using var video = store.Get(videoId, time);
        if (video == null || _matcher.Match(player, video) is not { } offset)
        {
            return null;
        }

        var isConfirmed = _previousAt is { } at && now - at <= PreviousLifetime && (offset - _previous).Length <= SameOffset;
        _previous = offset;
        _previousAt = now;
        return isConfirmed ? offset : null;
    }

    /// <summary>
    /// 释放匹配器
    /// </summary>
    public void Dispose() => _matcher.Dispose();
}
