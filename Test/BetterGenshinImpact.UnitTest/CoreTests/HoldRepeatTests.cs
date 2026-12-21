using BetterGenshinImpact.Core.Monitor;

namespace BetterGenshinImpact.UnitTest.CoreTests;

/// 不发送真实按键的长按计时测试。
public class HoldRepeatTests
{
    /// 短按不补发，松手后必须重新计时。
    [Fact]
    public void ShortPressAndRelease()
    {
        var key = new HoldRepeat();
        key.Press(0);
        Assert.False(key.Poll(299));
        key.Release();
        Assert.False(key.Poll(500));
        key.Press(600);
        Assert.False(key.Poll(899));
        Assert.True(key.Poll(900));
        key.Release();
        Assert.False(key.Poll(1000));
    }

    /// 重复按下不重置长按，卡顿结束不突发补点。
    [Fact]
    public void RepeatedKeyDownAndLag()
    {
        var key = new HoldRepeat();
        key.Press(0);
        key.Press(200);
        Assert.True(key.Poll(300));
        Assert.False(key.Poll(399));
        Assert.True(key.Poll(400));
        Assert.True(key.Poll(3000));
        Assert.False(key.Poll(3001));
    }

    /// 同时长按时各键独立。
    [Fact]
    public void IndependentKeys()
    {
        var left = new HoldRepeat();
        var right = new HoldRepeat();
        left.Press(0);
        right.Press(200);
        Assert.True(left.Poll(300));
        Assert.False(right.Poll(300));
        left.Release();
        Assert.True(right.Poll(500));
        Assert.False(left.Active);
    }
}
