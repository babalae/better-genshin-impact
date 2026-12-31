using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 小窗当前播放的 B 站视频，用来查找和保存路线文件
/// </summary>
/// <param name="VideoId">视频标识，与画面的标识对应，页面刷新后会变</param>
/// <param name="Bvid">BV 号</param>
/// <param name="Page">分 P，从 1 开始</param>
/// <param name="Cid">这一 P 的内容编号，UP 主替换视频后会变</param>
/// <param name="Title">标题</param>
/// <param name="Author">UP 主</param>
/// <param name="Duration">时长（秒）</param>
public sealed partial record GuideVideoInfo(string VideoId, string Bvid, int Page, long Cid, string Title, string Author, double Duration)
{
    /// <summary>标题和 UP 主名称的最大长度</summary>
    private const int MaxTextLength = 200;

    /// <summary>
    /// 解析页面消息。页面不可信，BV 号会用作文件名，必须严格检查；任何一项不合法时返回 null
    /// </summary>
    public static GuideVideoInfo? Parse(JObject message)
    {
        if (GuideFrameMessage.ReadVideoId(message) is not { } videoId
            || ReadText(message, "bvid") is not { } bvid || !BvidRegex().IsMatch(bvid)
            || GuideFrameMessage.ReadInt(message, "page") is not (> 0 and <= 10000 and var page)
            || message["cid"] is not { Type: JTokenType.Integer } cidToken || cidToken.Value<double>() is not (> 0 and < 1e15)
            || message["duration"] is not { Type: JTokenType.Integer or JTokenType.Float } durationToken
            || durationToken.Value<double>() is not (> 0 and < 1e7 and var duration))
        {
            return null;
        }

        return new GuideVideoInfo(videoId, bvid, page, cidToken.Value<long>(), ReadText(message, "title") ?? string.Empty,
            ReadText(message, "author") ?? string.Empty, duration);
    }

    /// <summary>
    /// 读取文字，过长时截断，类型不对时返回 null
    /// </summary>
    private static string? ReadText(JObject message, string name)
    {
        return message[name] is { Type: JTokenType.String } token && token.Value<string>() is { } text
            ? text.Length > MaxTextLength ? text[..MaxTextLength] : text
            : null;
    }

    /// <summary>
    /// BV 号的格式
    /// </summary>
    [GeneratedRegex(@"\ABV[0-9A-Za-z]{10}\z")]
    private static partial Regex BvidRegex();
}
