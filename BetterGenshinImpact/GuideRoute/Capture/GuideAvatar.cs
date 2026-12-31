using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.GuideRoute.Capture;

/// <summary>
/// 视频 UP 主的头像，还不足以形成路线时用来标出位置
/// </summary>
/// <param name="VideoId">视频标识</param>
/// <param name="Image">头像图片，已冻结</param>
public sealed record GuideAvatar(string VideoId, ImageSource Image)
{
    /// <summary>头像边长（像素），与 guide-stream.js 的 AVATAR_SIZE 一致</summary>
    public const int Size = 64;

    /// <summary>每行字节数</summary>
    private const int Stride = Size * 4;

    /// <summary>
    /// 解析页面消息。内容为固定大小的 BGRA 像素，大小不符时返回 null
    /// </summary>
    public static GuideAvatar? Parse(JObject message)
    {
        var pixels = new byte[Stride * Size];
        if (GuideFrameMessage.ReadVideoId(message) is not { } videoId
            || message["pixels"] is not { Type: JTokenType.String } text
            || !Convert.TryFromBase64String(text.Value<string>()!, pixels, out var length) || length != pixels.Length)
        {
            return null;
        }

        var image = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Stride);
        image.Freeze();
        return new GuideAvatar(videoId, image);
    }
}
