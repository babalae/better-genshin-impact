using System.Collections.Generic;
using System.Windows.Threading;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 从云原神页面的视频流截图。画面取自网页的视频轨道，不含网页悬浮球等元素，也不受窗口遮挡影响
/// </summary>
/// <param name="bridge">页面取帧桥</param>
/// <param name="uiDispatcher">UI 线程，首页预览在其中取帧</param>
/// <param name="captureSize">画面区域的尺寸，视频分辨率不同时缩放到这个尺寸</param>
/// <param name="logger">日志</param>
public sealed class WebPageVideoCapture(WebPageVideoBridge bridge, Dispatcher uiDispatcher, Size captureSize, ILogger logger) : IGameCapture
{
    /// <summary>识图时允许的画面年龄：约一帧，更早就等待下一帧</summary>
    private const int MaxAgeMs = 16;

    /// <summary>UI 线程允许的画面年龄。首页预览持续取帧，直接使用已有画面，不阻塞界面</summary>
    private const int UiMaxAgeMs = 100;

    /// <summary>上一次的视频分辨率，变化时记录日志</summary>
    private Size _videoSize;

    /// <summary>
    /// 是否正在截图。宿主窗口关闭后为 false
    /// </summary>
    public bool IsCapturing => bridge.Frames.IsAttached;

    /// <summary>
    /// 是否已经收到画面
    /// </summary>
    public bool HasFrame => bridge.Frames.HasFrame;

    /// <summary>
    /// 开始取帧，在 UI 线程上调用
    /// </summary>
    /// <param name="hWnd">不使用，画面来自页面而不是窗口</param>
    /// <param name="settings">不使用</param>
    public void Start(nint hWnd, Dictionary<string, object>? settings = null) => bridge.Open();

    /// <summary>
    /// 取最新画面，可在任意线程调用
    /// </summary>
    public GameCaptureFrame? Capture()
    {
        var frame = bridge.Frames.Read(uiDispatcher.CheckAccess() ? UiMaxAgeMs : MaxAgeMs);
        if (frame == null)
        {
            return null;
        }

        var size = frame.Size();
        if (size != _videoSize)
        {
            _videoSize = size;
            logger.LogInformation("云原神视频流分辨率：{Width}×{Height}", size.Width, size.Height);
        }

        if (size == captureSize)
        {
            return new GameCaptureFrame(frame);
        }

        using (frame)
        {
            var scaled = new Mat();
            Cv2.Resize(frame, scaled, captureSize, 0, 0, size.Width > captureSize.Width ? InterpolationFlags.Area : InterpolationFlags.Linear);
            return new GameCaptureFrame(scaled);
        }
    }

    /// <summary>
    /// 停止取帧，在 UI 线程上调用
    /// </summary>
    public void Stop() => bridge.Close();

    /// <summary>
    /// 停止取帧。桥由宿主窗口持有，这里不释放
    /// </summary>
    public void Dispose() => Stop();
}
