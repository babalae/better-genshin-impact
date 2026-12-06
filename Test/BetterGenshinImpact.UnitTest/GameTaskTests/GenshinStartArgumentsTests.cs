using BetterGenshinImpact.GameTask;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

public class GenshinStartArgumentsTests
{
    [Theory]
    [InlineData("", GenshinDisplayMode.Default)]
    [InlineData("-popupwindow", GenshinDisplayMode.Borderless)]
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
    [InlineData("-popupwindow -screen-width 1920 -screen-height 1080")]
    [InlineData("-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -monitor 1")]
    [InlineData("-window-mode exclusive -screen-fullscreen 1 \"-custom arg\"")]
    public void Build_RoundTrips(string arguments)
    {
        Assert.Equal(arguments, GenshinStartArguments.Build(GenshinStartArguments.Parse(arguments)));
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
