using BetterGenshinImpact.GuideRoute.Capture;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>页面消息的校验：不合法的内容必须拒绝，不能读到共享内存之外。</summary>
public sealed class GuideFrameMessageTests
{
    /// <summary>1080P 画面每个槽位的字节数。</summary>
    private const int SlotBytes = 1920 * 1080 * 4;

    /// <summary>合法的画面通知，可替换其中一项。</summary>
    private static JObject Create(string? name = null, JToken? value = null)
    {
        var message = JObject.Parse("""{"type":"routeFrame","buffer":1,"slot":3,"videoId":"a:1","time":12.5,"width":1920,"height":1080}""");
        if (name != null)
        {
            message[name] = value;
        }

        return message;
    }

    [Fact]
    public void Parse_ValidMessage()
    {
        Assert.Equal(new GuideFrameMessage(1, 3, "a:1", 12.5, 1920, 1080), GuideFrameMessage.Parse(Create(), SlotBytes));
        // 较小的画面可以沿用较大的槽位
        Assert.NotNull(GuideFrameMessage.Parse(Create("width", 852), SlotBytes));
    }

    [Theory]
    [InlineData("slot", 4)]
    [InlineData("slot", -1)]
    [InlineData("slot", 1.5)]
    [InlineData("slot", "0")]
    [InlineData("buffer", null)]
    [InlineData("width", 0)]
    [InlineData("width", 1921)]
    [InlineData("height", -1080)]
    [InlineData("height", 4294967296L)]
    [InlineData("width", 2147483647)]
    [InlineData("time", -1)]
    [InlineData("time", "NaN")]
    [InlineData("time", 1e300)]
    [InlineData("videoId", "")]
    [InlineData("videoId", 5)]
    public void Parse_InvalidField_ReturnsNull(string name, object? value)
    {
        Assert.Null(GuideFrameMessage.Parse(Create(name, value == null ? JValue.CreateNull() : JToken.FromObject(value)), SlotBytes));
    }

    [Fact]
    public void Avatar_RequiresExactPixelCount()
    {
        static JObject Avatar(int bytes) => new() { ["videoId"] = "a:1", ["pixels"] = Convert.ToBase64String(new byte[bytes]) };
        const int expected = GuideAvatar.Size * GuideAvatar.Size * 4;
        var avatar = GuideAvatar.Parse(Avatar(expected));
        Assert.Equal("a:1", avatar?.VideoId);
        Assert.Equal(GuideAvatar.Size, avatar!.Image.Width);
        Assert.Null(GuideAvatar.Parse(Avatar(expected - 4)));
        Assert.Null(GuideAvatar.Parse(Avatar(expected + 4)));
        Assert.Null(GuideAvatar.Parse(new JObject { ["videoId"] = "a:1", ["pixels"] = "不是 base64" }));
        Assert.Null(GuideAvatar.Parse(new JObject { ["pixels"] = Avatar(expected)["pixels"] }));
    }

    [Fact]
    public void Playhead_IsExtrapolatedOnlyWhilePlaying()
    {
        Assert.Equal(12, new GuidePlayhead("v", 10, false, 2, 1000).TimeAt(2000));
        Assert.Equal(10, new GuidePlayhead("v", 10, true, 2, 1000).TimeAt(2000));
        // 长时间没有上报时不再往后推算
        Assert.Equal(12, new GuidePlayhead("v", 10, false, 1, 1000).TimeAt(60000));
    }
}
