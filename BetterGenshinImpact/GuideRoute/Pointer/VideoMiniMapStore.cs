using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 按视频时间保存视频中的小地图。画面比播放位置提前送来，且网页不会重复发送，直接匹配时需要从这里取。
/// 识别线程写入，匹配线程读取
/// </summary>
public sealed class VideoMiniMapStore
{
    /// <summary>最多保存多少张。每秒 2 张，约 30 分钟的视频；每张约 13 KB，共约 46 MB</summary>
    internal const int Capacity = 3600;

    /// <summary>JPEG 质量</summary>
    private const int Quality = 90;

    /// <summary>取画面时，视频时间最多相差多少秒</summary>
    private const double MaxDifference = 1;

    /// <summary>保护下面的字段</summary>
    private readonly object _lock = new();

    /// <summary>编码后的小地图，按视频时间排列</summary>
    private readonly SortedList<double, byte[]> _images = [];

    /// <summary>当前保存的是哪个视频</summary>
    private string? _videoId;

    /// <summary>
    /// 换视频时清空
    /// </summary>
    /// <param name="videoId">新的视频标识</param>
    public void Reset(string videoId)
    {
        lock (_lock)
        {
            _videoId = videoId;
            _images.Clear();
        }
    }

    /// <summary>
    /// 保存一张小地图
    /// </summary>
    /// <param name="time">视频时间（秒）</param>
    /// <param name="miniMap">小地图，BGR 三通道</param>
    public void Add(double time, Mat miniMap)
    {
        using var gray = miniMap.CvtColor(ColorConversionCodes.BGR2GRAY);
        var image = gray.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, Quality));
        lock (_lock)
        {
            _images[time] = image;
            if (_images.Count > Capacity)
            {
                // 新画面总在播放位置附近，丢弃离它最远的
                _images.RemoveAt(time - _images.Keys[0] > _images.Keys[^1] - time ? 0 : _images.Count - 1);
            }
        }
    }

    /// <summary>
    /// 取视频时间最接近的小地图（灰度图），附近没有时返回 null
    /// </summary>
    /// <param name="videoId">视频标识，与保存的不是同一个视频时返回 null</param>
    /// <param name="time">视频时间（秒）</param>
    public Mat? Get(string videoId, double time)
    {
        byte[] image;
        lock (_lock)
        {
            if (videoId != _videoId || _images.Count == 0)
            {
                return null;
            }

            var nearest = _images.MinBy(pair => Math.Abs(pair.Key - time));
            if (Math.Abs(nearest.Key - time) > MaxDifference)
            {
                return null;
            }

            image = nearest.Value;
        }

        return Cv2.ImDecode(image, ImreadModes.Grayscale);
    }
}
