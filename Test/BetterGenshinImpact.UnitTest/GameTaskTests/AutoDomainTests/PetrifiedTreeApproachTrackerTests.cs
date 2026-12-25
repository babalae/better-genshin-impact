using BetterGenshinImpact.GameTask.AutoDomain;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoDomainTests;

/// <summary>
/// <see cref="PetrifiedTreeApproachTracker"/> 核心逻辑回归测试，不依赖 Assets 或运行环境。
/// </summary>
public class PetrifiedTreeApproachTrackerTests
{
    private const int FrameWidth = 1920;

    /// <summary>
    /// 验证偏移死区迟滞：0.08 触发、0.05 保持、0.03 退出，且左右方向映射正确。
    /// </summary>
    [Fact]
    public void Update_OffsetHysteresisAndSign_WorkCorrectly()
    {
        var tracker = new PetrifiedTreeApproachTracker();

        Assert.Equal(-1, tracker.Update(0, BoxAtRatio(-0.12, 200), FrameWidth).Strafe);
        Assert.Equal(0, tracker.Update(250, BoxAtRatio(0.0, 200), FrameWidth).Strafe);
        Assert.Equal(1, tracker.Update(500, BoxAtRatio(0.08, 200), FrameWidth).Strafe);
        Assert.Equal(1, tracker.Update(750, BoxAtRatio(0.05, 200), FrameWidth).Strafe);
        Assert.Equal(0, tracker.Update(1000, BoxAtRatio(0.03, 200), FrameWidth).Strafe);
    }

    /// <summary>
    /// 验证仅底边贴边（横向未裁切）停滞 4s 仍触发绕障，恰好增长 5% 时刷新基线不触发。
    /// </summary>
    [Fact]
    public void Update_BottomClippedOnly_UsesWidthProgressForStallDetection()
    {
        var stalled = new PetrifiedTreeApproachTracker();
        var bottomClipped = new Rect(760, 250, 400, 830);
        Assert.False(stalled.Update(0, bottomClipped, FrameWidth).IsDodge);
        Assert.False(stalled.Update(3999, bottomClipped, FrameWidth).IsDodge);
        Assert.True(stalled.Update(4000, bottomClipped, FrameWidth).IsDodge);

        var growing = new PetrifiedTreeApproachTracker();
        Assert.False(growing.Update(0, bottomClipped, FrameWidth).IsDodge);
        var grown = new Rect(750, 250, 420, 830); // +5%
        Assert.False(growing.Update(2500, grown, FrameWidth).IsDodge);
        Assert.False(growing.Update(6499, grown, FrameWidth).IsDodge);
        Assert.True(growing.Update(6500, grown, FrameWidth).IsDodge);
    }

    /// <summary>
    /// 验证横向贴边帧不刷新宽度基线，但仍根据中心偏移输出纠偏方向。
    /// </summary>
    [Fact]
    public void Update_HorizontalClipped_DoesNotRefreshBaselineButStillAligns()
    {
        var tracker = new PetrifiedTreeApproachTracker();
        Assert.False(tracker.Update(0, BoxAtRatio(0.0, 200), FrameWidth).IsDodge);

        var rightClipped = new Rect(FrameWidth - 360, 200, 360, 300);
        var align = tracker.Update(2500, rightClipped, FrameWidth);
        Assert.False(align.IsDodge);
        Assert.Equal(1, align.Strafe);
        Assert.True(tracker.Update(4000, rightClipped, FrameWidth).IsDodge);
    }

    /// <summary>
    /// 验证延迟出现首帧树框仅建立基线，不将失速计时延后至接近 8s。
    /// </summary>
    [Fact]
    public void Update_DelayedFirstBox_DoesNotResetStallTimer()
    {
        var tracker = new PetrifiedTreeApproachTracker();

        Assert.False(tracker.Update(0, default, FrameWidth).IsDodge);
        Assert.False(tracker.Update(3500, BoxAtRatio(0.0, 200), FrameWidth).IsDodge);
        Assert.False(tracker.Update(3999, BoxAtRatio(0.0, 200), FrameWidth).IsDodge);
        Assert.True(tracker.Update(4000, BoxAtRatio(0.0, 200), FrameWidth).IsDodge);
    }

    /// <summary>
    /// 验证绕障完成后开启 900ms 直行越障窗：期间即便收到大偏移仍直行，结束后恢复纠偏。
    /// </summary>
    [Fact]
    public void OnDodgeCompleted_SuppressesAlignmentFor900MsThenResumes()
    {
        var tracker = new PetrifiedTreeApproachTracker();
        Assert.False(tracker.Update(0, default, FrameWidth).IsDodge);
        Assert.True(tracker.Update(4000, default, FrameWidth).IsDodge);
        tracker.OnDodgeCompleted(4700);

        Assert.Equal(0, tracker.Update(4950, BoxAtRatio(0.12, 200), FrameWidth).Strafe);
        Assert.Equal(0, tracker.Update(5599, BoxAtRatio(0.12, 200), FrameWidth).Strafe);
        Assert.Equal(1, tracker.Update(5600, BoxAtRatio(0.12, 200), FrameWidth).Strafe);
    }

    /// <summary>
    /// 验证首次右绕后即便持续偏右仍严格交替，且 4 次扩幅时长依次为 700/1400/1800/2400ms、第 5 次不再触发。
    /// </summary>
    [Fact]
    public void Update_DodgeSequence_AlternatesEscalatesAndStopsAtMaxCount()
    {
        var tracker = new PetrifiedTreeApproachTracker();
        var rightBox = BoxAtRatio(0.12, 200);
        var expected = new (int Dir, int Ms)[] { (1, 700), (-1, 1400), (1, 1800), (-1, 2400) };

        var elapsed = 0L;
        for (var i = 0; i < expected.Length; i++)
        {
            elapsed += 4000;
            var dodge = tracker.Update(elapsed, rightBox, FrameWidth);
            Assert.True(dodge.IsDodge);
            Assert.Equal(i + 1, dodge.DodgeCount);
            Assert.Equal(expected[i].Dir, dodge.Strafe);
            Assert.Equal(expected[i].Ms, dodge.DodgeDurationMs);

            elapsed += dodge.DodgeDurationMs;
            tracker.OnDodgeCompleted(elapsed);
        }

        Assert.False(tracker.Update(elapsed + 10_000, rightBox, FrameWidth).IsDodge);
    }

    /// <summary>
    /// 验证卡死时宽度在 ±4% 内持续抖动不会刷新高水位基线，仍准时触发绕障。
    /// </summary>
    [Fact]
    public void Update_WidthJitterWithinFourPercent_DoesNotPostponeDodge()
    {
        var tracker = new PetrifiedTreeApproachTracker();
        Assert.False(tracker.Update(0, BoxAtRatio(0.0, 200), FrameWidth).IsDodge);

        for (var t = 250; t < 4000; t += 250)
        {
            var jitterWidth = (t / 250) % 2 == 0 ? 192 : 208;
            Assert.False(tracker.Update(t, BoxAtRatio(0.0, jitterWidth), FrameWidth).IsDodge);
        }

        Assert.True(tracker.Update(4000, BoxAtRatio(0.0, 208), FrameWidth).IsDodge);
    }

    private static Rect BoxAtRatio(double offsetRatio, int width, int top = 240, int height = 300)
    {
        var x = (int)Math.Round(FrameWidth * (0.5 + offsetRatio) - width / 2.0);
        return new Rect(x, top, width, height);
    }
}
