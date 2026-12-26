using System.Windows;
using BetterGenshinImpact.GuideRoute.Pointer;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>屏幕指引何时显示：镜头朝向取舍、目标保留和近距离隐藏、两者合并。</summary>
public sealed class VideoPointerTargetTests
{
    /// <summary>右侧若干距离处的目标。</summary>
    private static PointerTarget Right(double distance, bool isKnown = true) => PointerTarget.Create(new Vector(distance, 0), isKnown);

    [Fact]
    public void Camera_ReliableConfidence_IsUsedDirectly()
    {
        var filter = new CameraAngleFilter();
        Assert.Equal(10, filter.Update(10, 0.5f, 100_000));
        Assert.Equal(200, filter.Update(200, 0.8f, 100_050));
    }

    [Fact]
    public void Camera_UsableConfidence_RequiresCloseToPrevious()
    {
        var filter = new CameraAngleFilter();
        // 还没有上一次的结果，不能采用
        Assert.Null(filter.Update(350, 0.45f, 100_000));
        filter.Update(350, 0.7f, 100_050);
        // 跨越 0° 也算接近
        Assert.Equal(5, filter.Update(5, 0.45f, 100_100));
        // 相差太大，沿用上一次
        Assert.Equal(5, filter.Update(60, 0.45f, 100_150));
        Assert.Equal(5, filter.Update(6, 0.3f, 100_200));
    }

    [Fact]
    public void Camera_FailureHoldsOneSecond()
    {
        var filter = new CameraAngleFilter();
        filter.Update(30, 0.7f, 100_000);
        Assert.Equal(30, filter.Update(200, 0.1f, 101_000));
        Assert.Null(filter.Update(200, 0.1f, 101_001));
        // 超时后，置信度一般的结果没有参照，不能采用
        Assert.Null(filter.Update(30, 0.45f, 101_050));
    }

    [Fact]
    public void Camera_ResetForgetsPrevious()
    {
        var filter = new CameraAngleFilter();
        filter.Update(30, 0.7f, 100_000);
        filter.Reset();
        Assert.Null(filter.Update(30, 0.45f, 100_050));
    }

    [Fact]
    public void Target_FailureHoldsTwoSeconds()
    {
        var tracker = new PointerTargetTracker();
        Assert.Null(tracker.Update(null, 100_000));
        Assert.Equal(Right(50), tracker.Update(Right(50), 100_100));
        Assert.Equal(Right(50), tracker.Update(null, 102_100));
        Assert.Null(tracker.Update(null, 102_101));
    }

    [Fact]
    public void Target_HidesWhenNearAndReturnsFartherAway()
    {
        var tracker = new PointerTargetTracker();
        Assert.NotNull(tracker.Update(Right(12), 100_000));
        Assert.Null(tracker.Update(Right(10), 100_100));
        // 稍微走远一点还不出现，避免闪烁
        Assert.Null(tracker.Update(Right(12), 100_200));
        Assert.NotNull(tracker.Update(Right(16), 100_300));
    }

    [Fact]
    public void State_ShowsOnlyWithBothTargetAndCamera()
    {
        var state = new VideoPointerState();
        var changes = 0;
        state.Changed += () => changes++;
        state.SetTarget(Right(126.4), null);
        Assert.False(state.Current.IsVisible);
        state.SetCamera(300);
        Assert.True(state.Current.IsVisible);
        Assert.Equal(60, state.Current.Turn);
        Assert.Equal(126, state.Current.Distance);
        Assert.Equal(1, changes);

        // 站着不动时朝向有小幅抖动，不通知
        state.SetCamera(300.1f);
        Assert.Equal(1, changes);
        state.SetCamera(null);
        Assert.Same(VideoPointerScene.Hidden, state.Current);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void State_UnknownDistanceHasNoNumber()
    {
        var state = new VideoPointerState();
        state.SetCamera(0);
        state.SetTarget(Right(80, false), null);
        Assert.True(state.Current.IsVisible);
        Assert.Null(state.Current.Distance);
    }
}
