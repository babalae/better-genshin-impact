using BetterGenshinImpact.GameTask.AutoPick;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPickTests;

/// <summary>
/// 滚轮拾取的逐帧推进，时间由测试传入，不依赖截图和输入
/// </summary>
public class ScrollPickStateTests
{
    /// <summary>
    /// 当前行的 F 键纵坐标
    /// </summary>
    private const int PickY = 380;

    /// <summary>
    /// 构造相差指定行数的目标行
    /// </summary>
    private static PickListRow Row(int offset) => new(offset, new Rect(1100, PickY + offset * 72, 32, 32));

    /// <summary>
    /// 每帧只滚动一格，发完后等 F 键到达目标行才恢复识别
    /// </summary>
    [Theory]
    [InlineData(3, ScrollPickStep.ScrollDown)]
    [InlineData(-2, ScrollPickStep.ScrollUp)]
    public void Next_ScrollsOneClickPerFrameThenWaitsForArrival(int offset, ScrollPickStep expected)
    {
        var state = new ScrollPickState();
        state.Start(Row(offset), 1, 0);

        for (var i = 0; i < Math.Abs(offset); i++)
        {
            Assert.Equal(expected, state.Next(PickY, i * 50));
        }

        Assert.Equal(ScrollPickStep.Wait, state.Next(PickY, 200));
        Assert.Equal(ScrollPickStep.Recognize, state.Next(PickY + offset * 72 + 2, 250));
        Assert.Equal(ScrollPickStep.Recognize, state.Next(PickY, 300));
    }

    /// <summary>
    /// F 键一直没有到达目标行时，超时后恢复识别
    /// </summary>
    [Fact]
    public void Next_ArrivalTimeout_ReturnsToRecognize()
    {
        var state = new ScrollPickState();
        state.Start(Row(1), 1, 0);
        state.Next(PickY, 0);

        Assert.Equal(ScrollPickStep.Wait, state.Next(PickY, 299));
        Assert.Equal(ScrollPickStep.Recognize, state.Next(PickY, 300));
    }

    /// <summary>
    /// 列表没有变化时限制识别频率，F 键位置或当前行文字变化后立即允许识别
    /// </summary>
    [Fact]
    public void TryBeginScan_ThrottlesUnchangedList()
    {
        var state = new ScrollPickState();

        Assert.True(state.TryBeginScan(PickY, "调查", 0));
        Assert.False(state.TryBeginScan(PickY, "调查", 299));
        Assert.True(state.TryBeginScan(PickY, "调查", 300));
        Assert.True(state.TryBeginScan(PickY + 72, "调查", 310));
        Assert.True(state.TryBeginScan(PickY + 72, "打开", 320));
    }

    /// <summary>
    /// 连续三次滚动都没有拾取时停止，3 秒后恢复
    /// </summary>
    [Fact]
    public void TryBeginScan_StopsAfterThreeAttemptsUntilCooldown()
    {
        var state = new ScrollPickState();
        for (var i = 0; i < 3; i++)
        {
            Assert.True(state.TryBeginScan(PickY, "调查", i * 1000));
            state.Start(Row(1), 1, i * 1000);
        }

        Assert.False(state.TryBeginScan(PickY, "调查", 4999));
        Assert.True(state.TryBeginScan(PickY, "调查", 5000));
    }

    /// <summary>
    /// 成功拾取或 F 键消失后，重新计算滚动次数
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryBeginScan_AttemptsClearedByPickOrKeyLost(bool picked)
    {
        var state = new ScrollPickState();
        for (var i = 0; i < 3; i++)
        {
            state.Start(Row(1), 1, 0);
        }

        if (picked)
        {
            state.OnPicked();
        }
        else
        {
            state.OnPickKeyLost();
        }

        Assert.True(state.TryBeginScan(PickY, "调查", 100));
    }

    /// <summary>
    /// F 键消失时丢弃未完成的滚动，并告知调用方消失前是否正在滚动
    /// </summary>
    [Fact]
    public void OnPickKeyLost_DropsPendingScroll()
    {
        var state = new ScrollPickState();
        state.Start(Row(3), 1, 0);
        state.Next(PickY, 0);

        Assert.True(state.OnPickKeyLost());
        Assert.False(state.OnPickKeyLost());
        Assert.Equal(ScrollPickStep.Recognize, state.Next(PickY, 50));
    }

    /// <summary>
    /// 触发器被暂停超过 500ms 后，不再继续之前的滚动
    /// </summary>
    [Theory]
    [InlineData(500, ScrollPickStep.ScrollDown)]
    [InlineData(501, ScrollPickStep.Recognize)]
    public void BeginFrame_DropsStaleProgress(long resumeTime, ScrollPickStep expected)
    {
        var state = new ScrollPickState();
        state.BeginFrame(0);
        state.Start(Row(3), 1, 0);

        state.BeginFrame(resumeTime);

        Assert.Equal(expected, state.Next(PickY, resumeTime));
    }
}
