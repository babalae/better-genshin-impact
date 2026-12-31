using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 离线生成的阶段
/// </summary>
public enum GuideGenerateState
{
    /// <summary>正在下载和解码</summary>
    Running,

    /// <summary>整个视频的画面都已送出</summary>
    Completed,

    /// <summary>出错，已经结束</summary>
    Failed,
}

/// <summary>
/// 页面报告的离线生成进度
/// </summary>
/// <param name="VideoId">视频标识</param>
/// <param name="State">阶段</param>
/// <param name="Finished">已处理的分片数</param>
/// <param name="Total">分片总数</param>
/// <param name="Height">视频高度（像素），还不知道时为 0</param>
/// <param name="IsLowQuality">画质低于 1080P，识别效果较差</param>
/// <param name="Reason">出错的原因</param>
public sealed record GuideGenerateProgress(
    string VideoId, GuideGenerateState State, int Finished, int Total, int Height, bool IsLowQuality, string Reason)
{
    /// <summary>
    /// 完成的百分比
    /// </summary>
    public int Percent => Total > 0 ? (int)(100L * Finished / Total) : 0;

    /// <summary>
    /// 解析页面消息，内容不合法时返回 null
    /// </summary>
    public static GuideGenerateProgress? Parse(JObject message)
    {
        GuideGenerateState? state = message["state"]?.ToString() switch
        {
            "running" => GuideGenerateState.Running,
            "completed" => GuideGenerateState.Completed,
            "failed" => GuideGenerateState.Failed,
            _ => null,
        };
        if (state == null || GuideFrameMessage.ReadVideoId(message) is not { } videoId)
        {
            return null;
        }

        var total = GuideFrameMessage.ReadInt(message, "total") ?? 0;
        var finished = GuideFrameMessage.ReadInt(message, "finished") ?? 0;
        var reason = message["reason"]?.ToString() ?? string.Empty;
        return new GuideGenerateProgress(videoId, state.Value, finished > total ? total : finished, total,
            GuideFrameMessage.ReadInt(message, "height") ?? 0,
            message["lowQuality"] is { Type: JTokenType.Boolean } low && low.Value<bool>(),
            reason.Length > 300 ? reason[..300] : reason);
    }
}
