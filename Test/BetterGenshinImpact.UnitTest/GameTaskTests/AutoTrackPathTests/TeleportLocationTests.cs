using BetterGenshinImpact.GameTask.AutoTrackPath;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoTrackPathTests;

public class TeleportLocationTests
{
    [Theory]
    [InlineData("Teyvat", 1.1, 2.1, 3.1)]
    [InlineData("Teyvat", 3.2, 4.2, 2.2)]
    [InlineData("Teyvat", 4.4, 3.4, 2.4)]
    [InlineData("Teyvat", 6.0, 4.4, 3.4)]
    [InlineData("MoonCanon", 1.1, 2.1, 3.0)]
    [InlineData("MoonCanon", 3.0, 2.0, 1.0)]
    public void RetryUsesTwoDifferentVisibleZoomLevels(string mapName, double initial, double first, double second)
    {
        var retry = TpTask.GetTeleportRetryZoomLevel(initial, null, mapName);
        Assert.Equal(first, retry, 5);
        Assert.Equal(second, TpTask.GetTeleportRetryZoomLevel(retry, initial, mapName), 5);
    }

    [Theory]
    [InlineData(0, 16, 24, false)]
    [InlineData(0, 16, double.PositiveInfinity, false)]
    [InlineData(1, 10, 8.3, false)]
    [InlineData(1, 10, 10, true)]
    [InlineData(2, 7, 8, true)]
    [InlineData(2, double.NaN, 8, false)]
    public void ClickRequiresMatchedIconsAndAcceptableError(int pairs, double error, double allowed, bool reliable)
    {
        Assert.Equal(reliable, TpTask.IsTeleportLocationReliable(pairs, error, allowed));
    }

    [Theory]
    [InlineData(76.6, 63.7, false, false)]
    [InlineData(359, 429, false, false)]
    [InlineData(360, 429, true, false)]
    [InlineData(359, 430, true, false)]
    [InlineData(1682.5, 688, true, true)]
    [InlineData(1888.5, 747, false, false)]
    public void MapIconsAndClicksExcludeCoveredAreas(double x, double y, bool iconVisible, bool clickable)
    {
        Assert.Equal(iconVisible, TpTask.IsInMapContentArea(x, y, 1920, 1080, 1));
        Assert.Equal(clickable, TpTask.IsInMapContentArea(x, y, 1920, 1080, 1, 120));
    }

    [Theory]
    [InlineData(1884, 189.1, -924, 351)]
    [InlineData(46.2, 681.1, 914, -141)]
    [InlineData(960, 20, 0, 520)]
    [InlineData(960, 1040, 0, -500)]
    [InlineData(1880, 1050, -920, -510)]
    [InlineData(450, 220, 510, 320)]
    [InlineData(230, 530, 730, 10)]
    [InlineData(960, 540, 0, 0)]
    [InlineData(966, 534, 0, 0)]
    [InlineData(-488.8, 813.6, 0, 0)]
    [InlineData(double.NaN, 540, 0, 0)]
    public void ExtraDragAimsForCenterOnlyFromVisiblePosition(double x, double y, int dx, int dy)
    {
        var delta = TpTask.GetTeleportClickAreaDrag(x, y, 1920, 1080, 1);
        Assert.Equal((dx, dy), delta);
        Assert.Equal((0, 0), TpTask.GetTeleportClickAreaDrag(x + dx, y + dy, 1920, 1080, 1));
    }

    [Theory]
    [InlineData(76.6, 63.7, 1682.5, 688, -722, -148)]
    [InlineData(-530.8, 756.9, 1665.5, 677, -706, -137)]
    [InlineData(1870.9, 39.4, 1638.5, 679, -678, -139)]
    public void ExtraDragUsesVisibleIconWhenProjectionIsWrong(
        double x, double y, double iconX, double iconY, int dx, int dy)
    {
        Assert.Equal((dx, dy), TpTask.GetTeleportClickAreaDrag(x, y, 1920, 1080, 1, (iconX, iconY)));
    }

    [Fact]
    public void ExtraDragConvertsCapturePixelsTo1080pMouseUnits()
    {
        Assert.Equal((-915, -210), TpTask.GetTeleportClickAreaDrag(1250, 500, 1280, 720, 2d / 3));
    }
}
