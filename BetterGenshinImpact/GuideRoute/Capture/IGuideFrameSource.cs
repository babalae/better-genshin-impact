using System;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 小窗视频的画面来源。所有成员和事件都在界面线程使用
/// </summary>
public interface IGuideFrameSource
{
    /// <summary>
    /// 是否需要画面。关闭时网页仍留存已缓冲的压缩数据，重新开启后可以立即识别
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
