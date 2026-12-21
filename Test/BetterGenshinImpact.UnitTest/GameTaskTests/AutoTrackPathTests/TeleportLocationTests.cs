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
}
