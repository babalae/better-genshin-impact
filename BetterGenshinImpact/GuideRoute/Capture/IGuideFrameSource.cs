using System;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 小窗视频的画面来源。所有成员和事件都在界面线程使用
/// </summary>
public interface IGuideFrameSource
{
    /// <summary>
    /// 是否需要播放位置。已有路线文件时不用识别画面，但仍然需要播放位置
    /// </summary>
    bool IsTracking { get; set; }

    /// <summary>
    /// 是否需要提前识别播放位置附近的画面。关闭时网页仍留存已缓冲的压缩数据，重新开启后可以立即识别
    /// </summary>
    bool IsCapturing { get; set; }

    /// <summary>
    /// 收到一帧画面。画面比播放位置超前，订阅方负责释放
    /// </summary>
    event Action<GuideVideoFrame>? FrameArrived;

    /// <summary>
    /// 播放位置变化：每秒一次，拖动、暂停、倍速变化时立即上报
    /// </summary>
    event Action<GuidePlayhead>? PlayheadChanged;

    /// <summary>
    /// 收到 UP 主头像，每个视频最多一次；读不到时不触发
    /// </summary>
    event Action<GuideAvatar>? AvatarReceived;

    /// <summary>
    /// 当前视频无法提前识别（编码不支持、页面结构变化等），参数为原因
    /// </summary>
    event Action<string>? Failed;

    /// <summary>
    /// 当前视频的信息。还没读到，或不是带 BV 号的普通视频时为 null
    /// </summary>
    GuideVideoInfo? Video { get; }

    /// <summary>
    /// <see cref="Video"/> 变化：换视频、切集、页面刷新
    /// </summary>
    event Action? VideoChanged;

    /// <summary>
    /// 开始离线生成：由页面请求整个视频，画面同样通过 <see cref="FrameArrived"/> 送出。
    /// 停止后再次开始会接着上次的进度
    /// </summary>
    /// <param name="videoId">视频标识，页面已经切换到其他视频时报告失败</param>
    void StartGenerating(string videoId);

    /// <summary>
    /// 停止离线生成，之后不再报告进度
    /// </summary>
    void StopGenerating();

    /// <summary>
    /// 离线生成的进度和结果
    /// </summary>
    event Action<GuideGenerateProgress>? GenerateProgressed;
}

/// <summary>
/// 视频的播放位置
/// </summary>
/// <param name="VideoId">视频标识，与画面的标识对应；还不能确定时为 null</param>
/// <param name="Time">视频时间（秒）</param>
/// <param name="Paused">是否暂停</param>
/// <param name="Rate">播放倍速</param>
/// <param name="ReceivedAt">收到的时刻（TickCount64）</param>
public sealed record GuidePlayhead(string? VideoId, double Time, bool Paused, double Rate, long ReceivedAt)
{
    /// <summary>
    /// 推算某个时刻的播放位置。上报间隔约 1 秒，最多往后推算 2 秒
    /// </summary>
    public double TimeAt(long now) => Paused ? Time : Time + Math.Clamp(now - ReceivedAt, 0, 2000) / 1000d * Rate;
}
