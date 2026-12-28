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
        Assert.Equal(expected, AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, paused));
        Assert.False(lowered);
        Assert.False(AutoFightJsonTask.ConsumeRedArrowReset(ref lowered, false));
    }
}
