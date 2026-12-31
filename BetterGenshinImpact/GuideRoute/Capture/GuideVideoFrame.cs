using System;
using OpenCvSharp;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 一帧视频画面。像素在与网页共享的内存中，用完必须释放，网页才能写入后面的画面
/// </summary>
/// <param name="videoId">视频标识，切换画质时不变，换视频时变化</param>
/// <param name="time">视频时间（秒）</param>
/// <param name="width">宽度</param>
/// <param name="height">高度</param>
/// <param name="data">像素地址，BGRA 四通道，行间没有空隙</param>
/// <param name="release">归还共享内存槽位，可在任意线程调用</param>
public sealed class GuideVideoFrame(string videoId, double time, int width, int height, nint data, Action release) : IDisposable
{
    /// <summary>
    /// 视频标识
    /// </summary>
    public string VideoId { get; } = videoId;

    /// <summary>
    /// 视频时间（秒）
    /// </summary>
    public double Time { get; } = time;

    /// <summary>
    /// 画面，BGRA 四通道。直接引用共享内存，只在本对象释放前有效
    /// </summary>
    public Mat AsMat() => Mat.FromPixelData(height, width, MatType.CV_8UC4, data);

    /// <summary>
    /// 归还槽位
    /// </summary>
    public void Dispose() => release();
}
