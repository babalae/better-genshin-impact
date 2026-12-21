using BetterGenshinImpact.GameTask.AutoSkip;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

/// 验证阅读界面自动关闭的场景和时序限制。
public class WorldReadingTests
{
    /// 必须从大世界进入，且关闭后不能重复按键。
    [Fact]
    public void RequiresOverworldAndClosesOnce()
    {
        var detector = new WorldReadingDetector();
        detector.ObserveMain(100, true);
        Assert.False(detector.Confirm(300, true));
        Assert.False(detector.Confirm(500, true));
        detector.ObserveMain(600, false);
        Assert.False(detector.Confirm(800, true));
        Assert.True(detector.Confirm(1000, true));
        Assert.False(detector.Confirm(1200, true));
        Assert.False(detector.Confirm(1400, true));
    }

    /// 中断、超时或切换窗口均丢弃旧命中。
    [Fact]
    public void DropsStaleEvidence()
    {
        var detector = new WorldReadingDetector();
        detector.ObserveMain(100, false);
        Assert.False(detector.Confirm(300, true));
        Assert.False(detector.Confirm(500, false));
        Assert.False(detector.Confirm(700, true));
        Assert.False(detector.Confirm(1500, true));
        Assert.False(detector.Confirm(2100, true));
        detector.ObserveMain(2300, false);
        Assert.False(detector.Confirm(2500, true));
        detector.Reset();
        Assert.False(detector.Confirm(2700, true));
    }
}
