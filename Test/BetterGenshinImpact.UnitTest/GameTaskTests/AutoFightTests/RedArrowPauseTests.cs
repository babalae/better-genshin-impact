using BetterGenshinImpact.GameTask;
using static Vanara.PInvoke.User32;
using BetterGenshinImpact.GameTask.AutoFight;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

/// <summary>仅对准时的取帧重试、取消及视角清理。</summary>
public class RedArrowPauseTests
{
    // 使用未绑定前进键的控制器，始终不操作真实键盘。
    private static RedArrowControl CreateControl(RunnerContext runner, CancellationToken token) =>
        new(new RedArrowAimTests.RecordingChannel(), VK.VK_NONAME, VK.VK_NONAME, runner, token, new RedArrowAimTests.GameWindow());

    /// <summary>低头后或切回普通动作时，首条按键宏必须等恢复，停止后不再补发。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task FirstCommandRequiresAnOperableWindow(bool pause, bool stop)
    {
        var input = new RedArrowAimTests.RecordingChannel();
        var runner = new RunnerContext();
        var window = new RedArrowAimTests.GameWindow();
        using var cts = new CancellationTokenSource();
        using var control = new RedArrowControl(input, VK.VK_NONAME, VK.VK_NONAME, runner, cts.Token, window);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 用内存通道模拟不经过切人的首条宏，不触碰系统窗口。
        async Task DispatchAsync()
        {
            await control.WaitForInputAsync((_, token) => resume.Task.WaitAsync(token));
            input.KeyDown(VK.VK_F);
            input.KeyUp(VK.VK_F);
        }

        runner.IsSuspend = pause;
        window.IsForeground = pause;
        var pending = DispatchAsync();
        Assert.False(pending.IsCompleted);
        Assert.Empty(input.Events);
        if (stop) cts.Cancel();
        runner.IsSuspend = false;
        window.IsForeground = true;
        resume.SetResult();
        if (stop)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Empty(input.Events);
        }
        else
        {
            await pending.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(new[] { "+VK_F", "-VK_F" }, input.Events);
        }
    }

    /// <summary>持续对准时的正常前台和未最小化的网页后台均无需额外等待。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadyWindowSkipsRecovery(bool web)
    {
        var window = new RedArrowAimTests.GameWindow { RequiresForeground = !web, IsForeground = !web };
        using var control = new RedArrowControl(new RedArrowAimTests.RecordingChannel(), VK.VK_NONAME, VK.VK_NONAME,
            new RunnerContext(), default, window, web);
        var ready = control.WaitForInputAsync((_, _) => throw new InvalidOperationException("不应恢复窗口"));
        Assert.True(ready.IsCompletedSuccessfully);
        await ready;
    }

    /// <summary>截图重试中的暂停只等待本动作的令牌。</summary>
    [Fact]
    public async Task FailedCaptureCanBeCancelledWhilePaused()
    {
        var runner = new RunnerContext();
        using var local = new CancellationTokenSource();
        int attempts = 0;
        using var control = CreateControl(runner, local.Token);
        var capture = control.CaptureAsync(() =>
        {
            if (++attempts == 2) runner.IsSuspend = true;
            return null;
        });

        Assert.True(runner.IsSuspend);
        local.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(2, attempts);
        Assert.True(runner.IsSuspend);
    }

    /// <summary>首次取图失败后仍重试三次。</summary>
    [Fact]
    public async Task FailedCaptureRetainsThreeRetries()
    {
        int attempts = 0;
        using var control = CreateControl(new RunnerContext(), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => control.CaptureAsync(() =>
        {
            attempts++;
            return null;
        }));
        Assert.Equal(4, attempts);
    }

    /// <summary>只有实际低头且未暂停时回正一次。</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    public void ResetOnlyOnceOutsidePause(bool lowered, bool paused, bool expected)
    {
        var input = new RedArrowAimTests.RecordingChannel();
        bool deferred = lowered && paused;
        Assert.Equal(expected, AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, paused, input.Mouse));
        Assert.Equal(deferred, lowered);
        Assert.Equal(deferred, AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, false, input.Mouse));
        Assert.False(lowered);
        Assert.False(AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, false, input.Mouse));
        Assert.Equal(expected || deferred ? 1 : 0, input.Events.Count);
    }

    [Fact]
    public void FailedResetRetainsRequestUntilSuccessfulClick()
    {
        var input = new RedArrowAimTests.RecordingChannel { Deliver = _ => throw new InvalidOperationException() };
        bool lowered = true;
        Assert.Throws<InvalidOperationException>(() => AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, false, input.Mouse));
        Assert.True(lowered);
        input.Deliver = null;
        Assert.True(AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, false, input.Mouse));
        Assert.False(lowered);
        Assert.Single(input.Events);
    }

    /// <summary>并发的相同状态写入只发布一次，暂停和恢复各占一个版本。</summary>
    [Fact]
    public void ConcurrentPauseChangesPublishStateAndVersionTogether()
    {
        var runner = new RunnerContext();
        Parallel.For(0, 32, _ => runner.IsSuspend = true);
        Assert.True(runner.IsSuspend);
        Assert.Equal(1, runner.PauseVersion);
        Parallel.For(0, 32, _ => runner.IsSuspend = false);
        Assert.False(runner.IsSuspend);
        Assert.Equal(2, runner.PauseVersion);
    }

    /// <summary>下限和上限都只截断本次调整，不锁死后续反馈。</summary>
    [Fact]
    public void RotationStepCanRecoverFromBothBounds()
    {
        double ema = 0;
        double step = 30;
        for (int i = 0; i < 8; i++)
            step = AutoFightJsonTask.AdjustRedArrowStep(step, 30, 1, ref ema);
        Assert.Equal(5, step);
        Assert.Equal(step, AutoFightJsonTask.AdjustRedArrowStep(step, 0.5, 170, ref ema));
        Assert.True(AutoFightJsonTask.AdjustRedArrowStep(step, 1, 170, ref ema) > step);
        for (int i = 0; i < 32; i++)
            step = AutoFightJsonTask.AdjustRedArrowStep(step, 1, 170, ref ema);
        Assert.Equal(600, step);
        Assert.True(AutoFightJsonTask.AdjustRedArrowStep(step, 40, 1, ref ema) < step);
    }
}
