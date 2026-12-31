using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 页面发来的画面通知。页面不可信，解析时检查所有数值，避免读到共享内存之外
/// </summary>
/// <param name="BufferId">共享内存编号</param>
/// <param name="Slot">槽位</param>
/// <param name="VideoId">视频标识</param>
/// <param name="Time">视频时间（秒）</param>
/// <param name="Width">宽度</param>
/// <param name="Height">高度</param>
public sealed record GuideFrameMessage(int BufferId, int Slot, string VideoId, double Time, int Width, int Height)
{
    /// <summary>共享内存的槽位数。没有空闲槽位时网页停止解码，自然限速</summary>
    public const int SlotCount = 4;

    /// <summary>每帧的最大字节数：4K 画面，每像素 4 字节</summary>
    public const int MaxFrameBytes = 3840 * 2160 * 4;

    /// <summary>视频标识的最大长度</summary>
    private const int MaxVideoIdLength = 64;

    /// <summary>
    /// 解析画面通知，任何一项不合法时返回 null
    /// </summary>
    /// <param name="message">消息</param>
    /// <param name="slotBytes">当前共享内存每个槽位的字节数</param>
    public static GuideFrameMessage? Parse(JObject message, int slotBytes)
    {
        if (ReadVideoId(message) is not { } videoId || ReadInt(message, "buffer") is not { } bufferId
                                                    || ReadInt(message, "slot") is not (>= 0 and < SlotCount and var slot)
                                                    || ReadInt(message, "width") is not (> 0 and var width)
                                                    || ReadInt(message, "height") is not (> 0 and var height)
                                                    || ReadTime(message) is not { } time)
        {
            return null;
        }

        return (long)width * height * 4 <= slotBytes ? new GuideFrameMessage(bufferId, slot, videoId, time, width, height) : null;
    }

    /// <summary>
    /// 读取视频标识，为空或过长时返回 null
    /// </summary>
    public static string? ReadVideoId(JObject message)
    {
        return message["videoId"] is { Type: JTokenType.String } token && token.Value<string>() is { Length: > 0 and <= MaxVideoIdLength } id
            ? id
            : null;
    }

    /// <summary>
    /// 读取视频时间
    /// </summary>
    public static double? ReadTime(JObject message)
    {
        return message["time"] is { Type: JTokenType.Integer or JTokenType.Float } token
               && token.Value<double>() is >= 0 and < 1e7 and var time
            ? time
            : null;
    }

    /// <summary>
    /// 读取整数，类型不对或超出范围时返回 null
    /// </summary>
    public static int? ReadInt(JObject message, string name)
    {
        return message[name] is { Type: JTokenType.Integer } token && token.Value<double>() is >= 0 and <= int.MaxValue and var value
            ? (int)value
            : null;
    }
}
