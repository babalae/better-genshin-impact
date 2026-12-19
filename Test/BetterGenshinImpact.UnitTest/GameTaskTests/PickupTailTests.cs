using BetterGenshinImpact.GameTask.Common.Job;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

/// <summary>战后拾取在常规时限到达时的收尾决策，不依赖游戏窗口。</summary>
public sealed class PickupTailTests
{
    /// <summary>没有可见目标时不延长扫描。</summary>
    [Fact]
    public void EmptyAtDeadline_StopsImmediately()
    {
        var tail = new PickupTail();
        Assert.False(tail.Continue(TimeSpan.Zero, false, false));
        Assert.False(tail.Active);
    }

    /// <summary>拾取提示和光柱可能先后消失，中间的单个空帧不应终止收尾。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SignalAfterOneEmptyFrame_ResetsConfirmation(bool items, bool prompt)
    {
        var tail = new PickupTail();
        Assert.True(tail.Continue(TimeSpan.Zero, items, prompt));
        Assert.True(tail.Active);
        Assert.True(tail.Continue(TimeSpan.FromMilliseconds(350), false, false));
        Assert.True(tail.Continue(TimeSpan.FromMilliseconds(530), false, true));
        Assert.True(tail.Continue(TimeSpan.FromMilliseconds(710), false, false));
        Assert.False(tail.Continue(TimeSpan.FromMilliseconds(890), false, false));
    }

    /// <summary>持续的交互提示不能反复重置收尾时限。</summary>
    [Fact]
    public void PersistentSignal_StopsAtAbsoluteLimit()
    {
        var tail = new PickupTail();
        Assert.True(tail.Continue(TimeSpan.Zero, true, true));
        Assert.True(tail.Continue(TimeSpan.FromMilliseconds(4999), false, true));
        Assert.False(tail.Continue(TimeSpan.FromSeconds(5), true, true));
        Assert.False(new PickupTail().Continue(TimeSpan.FromSeconds(6), true, false));
    }
}
