using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 云原神网页版的截图方式，与本地原神的截图模式无关
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CloudWebCaptureMode>))]
public enum CloudWebCaptureMode
{
    /// <summary>直接读取页面收到的视频流，不含网页悬浮球等元素</summary>
    VideoStream,

    /// <summary>对网页窗口使用 Windows Graphics Capture 截图</summary>
    WindowsGraphicsCapture,
}
