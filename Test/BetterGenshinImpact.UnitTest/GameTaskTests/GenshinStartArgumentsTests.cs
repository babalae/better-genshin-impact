using BetterGenshinImpact.GameTask;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

public class GenshinStartArgumentsTests
{
    [Theory]
    [InlineData("", GenshinDisplayMode.Default)]
    [InlineData("-popupwindow", GenshinDisplayMode.Borderless)]
    [InlineData("-popupwindow -screen-fullscreen 0", GenshinDisplayMode.Borderless)]
    [InlineData("-screen-fullscreen 0", GenshinDisplayMode.Windowed)]
    [InlineData("-screen-fullscreen 1", GenshinDisplayMode.Fullscreen)]
    [InlineData("-window-mode exclusive -screen-fullscreen 1", GenshinDisplayMode.ExclusiveFullscreen)]
    public void Parse_DisplayMode(string arguments, GenshinDisplayMode expected)
    {
        var options = GenshinStartArguments.Parse(arguments);

        Assert.Equal(expected, options.DisplayMode);
        Assert.Equal(string.Empty, options.ExtraArguments);
    }

    [Fact]
    public void Parse_ResolutionMonitorAndExtras()
    {
        var options = GenshinStartArguments.Parse("-popupwindow -screen-width 2560 -screen-height=1440 -monitor 2 -platform_type CLOUD_THIRD_PARTY_MOBILE");

        Assert.Equal(GenshinDisplayMode.Borderless, options.DisplayMode);
        Assert.Equal(2560, options.Width);
        Assert.Equal(1440, options.Height);
        Assert.Equal(2, options.Monitor);
        Assert.Equal("-platform_type CLOUD_THIRD_PARTY_MOBILE", options.ExtraArguments);
    }

    [Fact]
    public void Parse_UnknownDisplayCombination_KeepsTokensInExtras()
    {
        var options = GenshinStartArguments.Parse("-popupwindow -screen-fullscreen 1 -screen-width 1920");

        Assert.Equal(GenshinDisplayMode.Default, options.DisplayMode);
        Assert.Equal(1920, options.Width);
        Assert.Equal("-popupwindow -screen-fullscreen 1", options.ExtraArguments);
    }

    [Fact]
    public void Parse_InvalidValues_KeepsTokensInExtras()
    {
        var options = GenshinStartArguments.Parse("-screen-fullscreen 2 -screen-width abc");

        Assert.Equal(GenshinDisplayMode.Default, options.DisplayMode);
        Assert.Null(options.Width);
        Assert.Equal("-screen-fullscreen 2 -screen-width abc", options.ExtraArguments);
    }

    [Theory]
    [InlineData("-popupwindow -screen-fullscreen 0 -screen-width 1920 -screen-height 1080")]
    [InlineData("-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -monitor 1")]
    [InlineData("-window-mode exclusive -screen-fullscreen 1 \"-custom arg\"")]
    public void Build_RoundTrips(string arguments)
    {
        Assert.Equal(arguments, GenshinStartArguments.Build(GenshinStartArguments.Parse(arguments)));
    }

    /// <summary>
    /// 实际启动时，无边框窗口必须带非全屏参数；用户明确写的其他组合不改动
    /// </summary>
    [Theory]
    [InlineData("-popupwindow", "-popupwindow -screen-fullscreen 0")]
    [InlineData("-popupwindow -screen-width 1920 -custom", "-popupwindow -screen-fullscreen 0 -screen-width 1920 -custom")]
    [InlineData("-popupwindow -screen-fullscreen 0", "-popupwindow -screen-fullscreen 0")]
    [InlineData("-popupwindow -screen-fullscreen 1", "-popupwindow -screen-fullscreen 1")]
    [InlineData("-screen-fullscreen 1", "-screen-fullscreen 1")]
    [InlineData("", "")]
    public void BuildGenshinStartArguments_BorderlessIsNotFullscreen(string configured, string expected)
    {
        Assert.Equal(expected, SystemControl.BuildGenshinStartArguments(configured, false));
    }

    /// <summary>
    /// 子会话强制使用 1080P 无边框窗口，配置里冲突的显示参数会被去掉
    /// </summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("-window-mode exclusive -screen-fullscreen 1", "")]
    [InlineData("-popupwindow -screen-fullscreen=0 -screen-width 2560 -screen-height 1440", "")]
    [InlineData("-screen-fullscreen 1 -custom", "-custom ")]
    public void BuildGenshinStartArguments_ChildSessionForcesBorderless(string configured, string expectedPrefix)
    {
        Assert.Equal(expectedPrefix + "-popupwindow -screen-fullscreen 0 -screen-width 1920 -screen-height 1080",
            SystemControl.BuildGenshinStartArguments(configured, true));
    }

    [Theory]
    [InlineData("-screen-width 1920", true)]
    [InlineData("-POPUPWINDOW", true)]
    [InlineData("-monitor=2", true)]
    [InlineData("-platform_type CLOUD_THIRD_PARTY_MOBILE", false)]
    [InlineData("", false)]
    public void ContainsDisplayArguments(string arguments, bool expected)
    {
        Assert.Equal(expected, GenshinStartArguments.ContainsDisplayArguments(arguments));
    }
}
