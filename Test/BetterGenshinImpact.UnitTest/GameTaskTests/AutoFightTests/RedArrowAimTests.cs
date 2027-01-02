using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.Runtime;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenCvSharp;
using Vanara.PInvoke;
using static Vanara.PInvoke.User32;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

/// <summary>JSON 三态及前进键交接。只向内存通道发送输入。</summary>
public class RedArrowAimTests
{
    /// <summary>旧值、缺省和非法值仅影响本字段，写回时规范为字符串。</summary>
    [Theory]
    [InlineData("true", "aim")]
    [InlineData("false", "off")]
    [InlineData("\"true\"", "aim")]
    [InlineData("\"false\"", "off")]
    [InlineData("\"off\"", "off")]
    [InlineData("\"aim\"", "aim")]
    [InlineData("\"aimAndMove\"", "aimAndMove")]
    [InlineData("\"  AIMandMOVE  \"", "aimAndMove")]
    [InlineData("\"追敌\"", "off")]
    [InlineData("\"\"", "off")]
    [InlineData("null", "off")]
    [InlineData("1", "off")]
    [InlineData("[true]", "off")]
    [InlineData("{\"RedArrowAim\":true}", "off")]
    public void MapsOldAndNewValuesWithoutLosingFollowingFields(string json, string expected)
    {
        var strategy = JsonConvert.DeserializeObject<JsonCombatStrategy>(
            $$"""{"Actions":[{"redArrowAim":{{json}},"Action":"wait(1)"},{}]}""")!;
        var action = strategy.Actions[0];
        Assert.Equal(expected, action.RedArrowAim);
        Assert.Equal("wait(1)", action.Action);
        Assert.Equal("off", strategy.Actions[1].RedArrowAim);
        var saved = JObject.FromObject(action)["RedArrowAim"]!;
        Assert.Equal(JTokenType.String, saved.Type);
        Assert.Equal(expected, saved.Value<string>());
    }

    /// <summary>命中、持续可见、失标和退出均只管理本动作的键。</summary>
    [Fact]
    public void FollowsVisibleFramesAndDoesNotTakeOverAnExistingHold()
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_UP, VK.VK_DOWN, new RunnerContext(), default, new GameWindow());
        input.KeyDown(VK.VK_UP);
        move.Update(true, move.Version);
        move.Update(false, move.Version);
        Assert.True(input.IsKeyDown(VK.VK_UP));
        input.KeyUp(VK.VK_UP);
        input.Events.Clear();
        foreach (bool seen in new[] { false, true, true, false, false, true }) move.Update(seen, move.Version);
        move.Dispose();
        Assert.Equal(new[] { "+VK_UP", "-VK_UP", "+VK_UP", "-VK_UP" }, input.Events);
    }

    /// <summary>取消后立即归还按键，迟到的识别不能重新按下。</summary>
    [Fact]
    public void CancellationReleasesDuringCaptureAndRejectsLateHits()
    {
        using var cts = new CancellationTokenSource();
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), cts.Token, new GameWindow());
        using var registration = move.ReleaseOnCancellation();
        move.Update(true, move.Version);
        cts.Cancel();
        move.Update(true, move.Version);
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, input.Events);
    }

    /// <summary>截图重试和暂停期间释放移动，暂停等待能被动作取消。</summary>
    [Fact]
    public async Task ReleasesBeforeRetryAndWhenWaitingForResume()
    {
        var input = new RecordingChannel();
        var runner = new RunnerContext();
        using var cts = new CancellationTokenSource();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, cts.Token, new GameWindow());
        move.Update(true, move.Version);
        int attempts = 0;
        using var frame = await move.CaptureAsync(() =>
        {
            if (++attempts == 1) return null;
            Assert.False(input.IsKeyDown(VK.VK_W));
            return new Mat(1, 1, MatType.CV_8UC1);
        });
        Assert.Equal(2, attempts);
        move.Update(true, move.Version);
        runner.IsSuspend = true;
        var pending = move.CaptureAsync(() => throw new InvalidOperationException());
        Assert.False(input.IsKeyDown(VK.VK_W));
        move.Update(true, move.Version);
        Assert.False(input.IsKeyDown(VK.VK_W));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    /// <summary>嵌套移动结束前以及旧帧到达时均不抢键。</summary>
    [Theory]
    [InlineData(VK.VK_W)]
    [InlineData(VK.VK_S)]
    [InlineData(null)]
    public void NestedScriptOwnsMovementUntilAFreshDetection(VK? key)
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
        Assert.Null(RedArrowControl.YieldToMovement());
        using (move.TrackCommands())
        {
            int oldFrame = move.Version;
            move.Update(true, oldFrame);
            Assert.Null(RedArrowControl.YieldToMovement(VK.VK_E));
            Assert.True(input.IsKeyDown(VK.VK_W));
            using (RedArrowControl.YieldToMovement(key))
            {
                Assert.False(input.IsKeyDown(VK.VK_W));
                input.KeyDown(key ?? VK.VK_W);
                using (RedArrowControl.YieldToMovement()) move.Update(false, move.Version);
                Assert.True(input.IsKeyDown(key ?? VK.VK_W));
                input.KeyUp(key ?? VK.VK_W);
                move.Update(true, move.Version);
                Assert.False(input.IsKeyDown(VK.VK_W));
            }
            move.Update(true, oldFrame);
            Assert.False(input.IsKeyDown(VK.VK_W));
            move.Update(true, move.Version);
            Assert.True(input.IsKeyDown(VK.VK_W));
            input.KeyDown(VK.VK_S);
            move.Update(true, move.Version);
            Assert.False(input.IsKeyDown(VK.VK_W));
            Assert.True(input.IsKeyDown(VK.VK_S));
        }
        Assert.Null(RedArrowControl.YieldToMovement());
    }

    /// <summary>前台、网页和停止三种状态的输入许可。</summary>
    [Fact]
    public void OnlyTheOriginalUsableWindowReceivesForwardInput()
    {
        var input = new RecordingChannel();
        var window = new GameWindow();
        using var stopping = new CancellationTokenSource();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), stopping.Token, window);

        move.Update(true, 0);
        window.IsForeground = false;
        move.Update(true, 0);
        move.Update(true, 0);
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, input.Events);
        window.RequiresForeground = false;
        move.Update(true, 0);
        Assert.True(input.IsKeyDown(VK.VK_W));
        window.IsMinimized = true;
        move.Update(true, 0);
        window.IsMinimized = false;
        window.IsAlive = false;
        move.Update(true, 0);
        window.IsAlive = true;
        stopping.Cancel();
        move.Update(true, 0);
        Assert.Equal(new[] { "+VK_W", "-VK_W", "+VK_W", "-VK_W" }, input.Events);
    }

    /// <summary>查键途中失焦时禁止迟到的按下。</summary>
    [Fact]
    public void FocusLostWhileCheckingKeyStatePreventsLateKeyDown()
    {
        var window = new GameWindow();
        var input = new RecordingChannel { OnQueryForward = () => window.IsForeground = false };
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, window);
        move.Update(true, 0);
        Assert.Empty(input.Events);
        input.OnQueryForward = null;
        window.IsForeground = true;
        move.Update(false, 0);
        Assert.Empty(input.Events);
        move.Update(true, 0);
        input.OnQueryForward = () => window.IsForeground = false;
        move.Update(true, 0);
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, input.Events);
    }

    /// <summary>失焦期间释放截图和按键，退出不要求恢复前台。</summary>
    [Fact]
    public async Task DropsFrameOnWindowChangeAndCanCancelWithoutRefocusing()
    {
        var input = new RecordingChannel();
        var runner = new RunnerContext();
        using var cts = new CancellationTokenSource();
        var window = new GameWindow();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, cts.Token, window);
        move.Update(true, 0);
        using var stale = new Mat(1, 1, MatType.CV_8UC1);
        var pending = move.CaptureAsync(() =>
        {
            window.IsForeground = false;
            return stale;
        });
        Assert.True(stale.IsDisposed);
        Assert.False(input.IsKeyDown(VK.VK_W));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    /// <summary>网页取消的松键与此前按下按队列顺序执行。</summary>
    [Fact]
    public async Task WebCancellationDoesNotOvertakePendingKeyDown()
    {
        // 模拟 WebView 的派发行为：UI 线程就地执行，后台调用等待 UI 队列。
        using var onUi = new ThreadLocal<bool>();
        var applied = new List<string>();
        var pending = new List<string>();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new RecordingChannel
        {
            Deliver = key =>
            {
                (onUi.Value ? applied : pending).Add(key);
                if (key.StartsWith('-')) released.TrySetResult();
            }
        };
        using var cts = new CancellationTokenSource();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), cts.Token, new GameWindow(), web: true);
        using var registration = move.ReleaseOnCancellation();
        move.Update(true, 0);
        onUi.Value = true;
        cts.Cancel();
        onUi.Value = false;
        await released.Task.WaitAsync(TimeSpan.FromSeconds(2));
        applied.AddRange(pending);
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, applied);
    }

    /// <summary>发送异常时退出仍尝试释放。</summary>
    [Fact]
    public void FailedInputStillReleasesOnExit()
    {
        var input = new RecordingChannel { FailDown = true };
        Assert.Throws<InvalidOperationException>(() =>
        {
            using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
            move.Update(true, move.Version);
        });
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, input.Events);
    }

    /// <summary>取消在取图中途到达时，先关闭转向和前进，随后才抬键。</summary>
    [Fact]
    public void CancellationDisablesTrackingBeforeKeyUp()
    {
        using var cts = new CancellationTokenSource();
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), cts.Token, new GameWindow());
        using var registration = move.ReleaseOnCancellation();
        bool? enabledOnKeyUp = null;
        input.Deliver = key => { if (key == "-VK_W") enabledOnKeyUp = move.Enabled; };
        move.Update(true, move.Version);
        cts.Cancel();
        Assert.False(enabledOnKeyUp);
        move.SetMode("aimAndMove");
        Assert.False(move.Enabled);
        Assert.False(move.TryRotate(10, 3000));
    }

    /// <summary>只有自动前进、当前帧命中且不在让键期间这三个条件同时满足时才前进。</summary>
    [Theory]
    [InlineData("aimAndMove", true, false, true)]
    [InlineData("aimAndMove", true, true, false)]
    [InlineData("aimAndMove", false, false, false)]
    [InlineData("aimAndMove", false, true, false)]
    [InlineData("aim", true, false, false)]
    [InlineData("aim", false, true, false)]
    [InlineData("off", true, false, false)]
    public void ForwardNeedsModeVisibleAndAllowed(string mode, bool seen, bool blocked, bool expected)
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
        move.SetMode(mode);
        using var tracked = move.TrackCommands();
        using var checking = blocked ? RedArrowControl.YieldToMovement() : null;
        move.Update(seen, move.Version);
        Assert.Equal(expected, input.IsKeyDown(VK.VK_W));
        Assert.Equal(mode != "off", move.TryRotate(0, 3000));
    }

    /// <summary>动作结束保留自动前进键并清理其他按键。手动前进键仍按脚本规则收回。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameModePreservesOnlyOwnedForward(bool shared)
    {
        var input = new RecordingChannel();
        var background = shared ? input : new RecordingChannel();
        using var backend = new RecordingBackend(input, background);
        using var move = new RedArrowControl(input, VK.VK_UP, VK.VK_DOWN, new RunnerContext(), default, new GameWindow());
        int version = move.Version;
        move.Update(true, version);
        input.KeyDown(VK.VK_E);
        background.KeyDown(VK.VK_A);
        move.ReleaseActionKeys(backend);
        move.SetMode("aimAndMove");
        move.Update(true, version);
        move.ReleaseActionKeys(backend);
        Assert.Equal(version, move.Version);
        Assert.True(input.IsKeyDown(VK.VK_UP));
        Assert.False(input.IsKeyDown(VK.VK_E));
        Assert.False(background.IsKeyDown(VK.VK_A));
        Assert.Equal(new[] { "+VK_UP" }, input.Events.Where(e => e.EndsWith("VK_UP")));
        move.SetMode("aim");
        Assert.False(input.IsKeyDown(VK.VK_UP));
        input.KeyDown(VK.VK_UP);
        move.ReleaseActionKeys(backend);
        Assert.False(input.IsKeyDown(VK.VK_UP));
    }

    /// <summary>切人前松键，整个切人和可选的结束检查期间保留视角，恢复只认新帧。</summary>
    [Theory]
    [InlineData(false, "aimAndMove")]
    [InlineData(true, "aimAndMove")]
    [InlineData(true, "aim")]
    [InlineData(true, "off")]
    public void SwitchWaitsForNextActionAndFreshFrame(bool check, string nextMode)
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_UP, VK.VK_DOWN, new RunnerContext(), default, new GameWindow());
        using var tracked = move.TrackCommands();
        int before = move.Version;
        move.Update(true, before);
        move.PrepareForAvatarSwitch("芙宁娜", "玛薇卡");
        Assert.Equal(new[] { "+VK_UP", "-VK_UP" }, input.Events);
        int switching = move.Version;
        move.Update(true, switching);
        Assert.True(move.TryRotate(27, 3000));
        if (check)
        {
            using var checking = RedArrowControl.YieldToMovement();
            move.Update(true, move.Version);
            Assert.True(move.TryRotate(0, 3000));
        }
        int during = move.Version;
        move.Update(true, during);
        move.SetMode(nextMode);
        move.Update(true, before);
        move.Update(true, switching);
        move.Update(true, during);
        move.Update(false, move.Version);
        Assert.Equal(new[] { "+VK_UP", "-VK_UP" }, input.Events.Where(e => e.EndsWith("VK_UP")));
        move.Update(true, move.Version);
        Assert.Equal(nextMode == "aimAndMove", input.IsKeyDown(VK.VK_UP));
    }

    /// <summary>首次松键抛错时，通道记录已清空，但设备仍持键。交接必须中止，退出时重试归还。</summary>
    [Fact]
    public void FailedSwitchReleaseStopsDispatchAndRetriesOnExit()
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
        bool deviceDown = false;
        int attempts = 0;
        input.Deliver = key =>
        {
            if (key == "+VK_W") deviceDown = true;
            if (key != "-VK_W") return;
            if (++attempts == 1) throw new InvalidOperationException();
            deviceDown = false;
        };
        move.Update(true, move.Version);
        Assert.Throws<InvalidOperationException>(() => move.PrepareForAvatarSwitch("芙宁娜", "玛薇卡"));
        Assert.False(input.IsKeyDown(VK.VK_W));
        Assert.True(deviceDown);
        Assert.False(move.CanMove);
        move.SetMode("off");
        Assert.False(deviceDown);
        Assert.Equal(2, attempts);
    }

    /// <summary>普通模式切换也必须在新动作发键前让出 W，且不会无限重试。</summary>
    [Theory]
    [InlineData("aim", 0)]
    [InlineData("off", 0)]
    [InlineData("aim", 1)]
    [InlineData("off", 1)]
    [InlineData("aim", 2)]
    [InlineData("off", 2)]
    public void NextActionRequiresForwardReleased(string mode, int failures)
    {
        var input = new RecordingChannel();
        int attempts = 0;
        using (var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow()))
        {
            move.Update(true, move.Version);
            input.Deliver = key =>
            {
                if (key == "-VK_W" && ++attempts <= failures) throw new InvalidOperationException();
            };
            if (failures == 2)
                Assert.Throws<InvalidOperationException>(() => move.SetMode(mode, beforeAction: true));
            else
                move.SetMode(mode, beforeAction: true);
            Assert.Equal(Math.Min(2, failures + 1), attempts);
        }
        Assert.Equal(failures + 1, attempts);
    }

    /// <summary>同角色与空角色不打断前进，切人时也不抬起其他来源已按住的键。</summary>
    [Fact]
    public void SwitchPreservesSameAvatarAndExternalForward()
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
        int version = move.Version;
        move.Update(true, version);
        move.PrepareForAvatarSwitch("芙宁娜", "");
        move.PrepareForAvatarSwitch("芙宁娜", "芙宁娜");
        Assert.Equal(version, move.Version);
        Assert.Equal(new[] { "+VK_W" }, input.Events);
        move.Update(false, version);
        input.KeyDown(VK.VK_W);
        move.Update(true, version);
        move.PrepareForAvatarSwitch("芙宁娜", "玛薇卡");
        Assert.True(input.IsKeyDown(VK.VK_W));
        input.KeyUp(VK.VK_W);
    }

    /// <summary>检查期间保持转向，恢复后拒绝检查前和检查中的截图，失标时立即松键。</summary>
    [Fact]
    public void CheckYieldsForwardButKeepsTheView()
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
        using var tracked = move.TrackCommands();
        int before = move.Version, during;
        move.Update(true, before);
        using (RedArrowControl.YieldToMovement())
        {
            during = move.Version;
            move.Update(true, during);
            Assert.True(move.TryRotate(27, 3000));
        }
        move.Update(true, before);
        move.Update(true, during);
        Assert.Equal(new[] { "+VK_W", "-VK_W", "27,3000" }, input.Events);
        move.Update(true, move.Version);
        move.Update(false, move.Version);
        Assert.Equal(new[] { "+VK_W", "-VK_W", "27,3000", "+VK_W", "-VK_W" }, input.Events);
    }

    /// <summary>先 off 再结束，未完成的识别不能越过关闭时机，重开和取消均能唤醒休眠。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OffRejectsInFlightFramesAndWaitsWithoutPolling(bool resume)
    {
        using var cts = new CancellationTokenSource();
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), cts.Token, new GameWindow());
        int oldView = await move.BeginFrameAsync();
        int oldForward = move.Version;
        move.Update(true, oldForward);
        move.SetMode("off");
        move.Update(true, oldForward);
        Assert.False(move.TryRotate(23, 3000, oldView));
        var waiting = move.BeginFrameAsync().AsTask();
        Assert.False(waiting.IsCompleted);
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, input.Events);
        if (resume)
        {
            move.SetMode("aim");
            int view = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
            move.SetMode("aimAndMove");
            move.Update(true, oldForward);
            Assert.False(input.IsKeyDown(VK.VK_W));
            Assert.False(move.TryRotate(30, 3000, oldView));
            Assert.True(move.TryRotate(0, 3000, view));
            move.Update(true, move.Version);
            Assert.True(input.IsKeyDown(VK.VK_W));
        }
        else
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        }
    }

    /// <summary>旧图即使晚于重新启用才返回，也不占新一轮的空图重试次数。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SwitchingOffDiscardsPendingCapture(bool resumeEarly, bool lateHit)
    {
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), default, new GameWindow());
        int view = await move.BeginFrameAsync();
        int attempts = 0;
        var previous = lateHit ? new Mat(1, 1, MatType.CV_8UC1) : null;
        var discarded = await move.CaptureFrameAsync(() =>
        {
            attempts++;
            move.SetMode("off");
            if (resumeEarly) move.SetMode("aimAndMove");
            return previous;
        }, view);
        Assert.Null(discarded);
        Assert.Equal(1, attempts);
        if (previous != null) Assert.True(previous.IsDisposed);

        move.SetMode("aimAndMove");
        int fresh = 0;
        using var frame = await move.CaptureFrameAsync(() =>
            ++fresh < 4 ? null : new Mat(1, 1, MatType.CV_8UC1), await move.BeginFrameAsync());
        Assert.NotNull(frame);
        Assert.Equal(4, fresh);
        Assert.Empty(input.Events);
    }

    /// <summary>模拟共用和独立的前后台通道，不调用系统输入。</summary>
    private sealed class RecordingBackend(IInputChannel foreground, IInputChannel background) : IInputBackend
    {
        public IInputChannel Foreground => foreground;
        public IInputChannel Background => background;
        public InputBackendKind Kind => InputBackendKind.Win32;

        public void ReleaseAll()
        {
            if (!ReferenceEquals(background, foreground)) background.ReleaseAll();
            foreground.ReleaseAll();
        }

        public void Dispose() { }
    }

    /// <summary>仅对准模式既不发键也不接管移动。</summary>
    [Fact]
    public void AimOnlyDoesNotReadOrClaimMovement()
    {
        var input = new RecordingChannel { OnQueryForward = () => throw new InvalidOperationException() };
        using var move = new RedArrowControl(input, VK.VK_NONAME, VK.VK_NONAME, new RunnerContext(), default, new GameWindow());
        Assert.False(move.CanMove);
        using var tracked = move.TrackCommands();
        Assert.Null(RedArrowControl.YieldToMovement());
        move.Update(true, 0);
        move.Update(false, 0);
        Assert.Empty(input.Events);
    }

    /// <summary>短暂停跨过取帧时丢弃旧图，即使已经连续三次空图也能重取。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task CompletedPauseWhileCapturingRequiresANewFrame(int failures)
    {
        var input = new RecordingChannel();
        var runner = new RunnerContext();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, default, new GameWindow());
        move.Update(true, 0);
        using var stale = new Mat(1, 1, MatType.CV_8UC1);
        using var fresh = new Mat(1, 1, MatType.CV_8UC1);
        int attempts = 0;
        var result = await move.CaptureAsync(() =>
        {
            if (++attempts <= failures) return null;
            if (attempts == failures + 1)
            {
                runner.IsSuspend = true;
                runner.IsSuspend = false;
                return stale;
            }
            Assert.False(input.IsKeyDown(VK.VK_W));
            return fresh;
        });
        Assert.Same(fresh, result);
        Assert.True(stale.IsDisposed);
        Assert.Equal(failures + 2, attempts);
        move.Update(true, 0);
        Assert.True(input.IsKeyDown(VK.VK_W));
    }

    /// <summary>第四次取图恰逢暂停或失焦时，等待可取消，旧图不得算成截图失败。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidatedLastAttemptCanStillBeCancelled(bool pause)
    {
        var input = new RecordingChannel();
        var runner = new RunnerContext();
        var window = new GameWindow();
        using var cts = new CancellationTokenSource();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, cts.Token, window);
        using var stale = new Mat(1, 1, MatType.CV_8UC1);
        int attempts = 0;
        var invalidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = move.CaptureAsync(() =>
        {
            if (++attempts < 4) return null;
            runner.IsSuspend = pause;
            window.IsForeground = pause;
            invalidated.SetResult();
            return stale;
        });

        await invalidated.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(stale.IsDisposed);
        Assert.Equal(4, attempts);
        Assert.Empty(input.Events);
    }

    /// <summary>跨暂停的识别结果不能触发按键或转向。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PauseAfterCaptureOrDuringKeyLookupInvalidatesCommands(bool duringLookup)
    {
        var runner = new RunnerContext();
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, default, new GameWindow());
        // 取帧结束到发键前完成暂停和恢复。
        void PauseOnce()
        {
            runner.IsSuspend = true;
            runner.IsSuspend = false;
        }
        if (duringLookup) input.OnQueryForward = PauseOnce;
        else PauseOnce();
        move.Update(true, 0);
        Assert.False(move.CanUseFrame);
        Assert.Empty(input.Events);
    }

    /// <summary>通过运行环境的停止令牌取消索敌。</summary>
    [Fact]
    public async Task UnbindingDuringCaptureReleasesAndDiscardsLateFrame()
    {
        using var runtime = TestGameRuntime.Create(new FakeSystemInfo(new RECT(0, 0, 1920, 1080), 1));
        using var task = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(task.Token, runtime.Stopping);
        var input = new RecordingChannel();
        using var control = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), linked.Token, runtime.Window);
        using var registration = control.ReleaseOnCancellation();
        control.Update(true, 0);
        using var late = new Mat(1, 1, MatType.CV_8UC1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => control.CaptureAsync(() =>
        {
            runtime.SignalStopping();
            Assert.False(input.IsKeyDown(VK.VK_W));
            return late;
        }));
        Assert.True(late.IsDisposed);
        Assert.Equal(new[] { "+VK_W", "-VK_W" }, input.Events);
    }

    /// <summary>前台 check 已返回、后台还在取图或持键时，红箭头不能抢按或提前松键。</summary>
    [Theory]
    [InlineData(false, VK.VK_W)]
    [InlineData(true, VK.VK_W)]
    [InlineData(true, VK.VK_S)]
    public async Task QueuedCheckOwnsMovementThroughActualKeyUp(bool temporaryAim, VK direction)
    {
        var input = new RecordingChannel();
        using var cts = new CancellationTokenSource();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), cts.Token, new GameWindow());
        using var tracked = move.TrackCommands(cts);
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        move.Update(true, move.Version);
        if (temporaryAim) move.PauseForward();
        using (RedArrowControl.YieldToMovement())
        {
            RedArrowControl.QueueMovement(async token =>
            {
                await captured.Task.WaitAsync(token);
                input.KeyDown(direction);
                pressed.SetResult();
                try { await finish.Task.WaitAsync(token); }
                finally { input.KeyUp(direction); }
            }, cts.Token);
        }
        if (temporaryAim) move.SetMode("aimAndMove");
        int stale = move.Version;
        move.Update(true, stale);
        Assert.False(input.IsKeyDown(VK.VK_W));
        captured.SetResult();
        await pressed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        move.Update(false, stale);
        Assert.True(input.IsKeyDown(direction));
        finish.SetResult();
        await move.PendingMovement.WaitAsync(TimeSpan.FromSeconds(2));
        move.Update(true, stale);
        Assert.False(input.IsKeyDown(VK.VK_W));
        move.Update(true, move.Version);
        Assert.True(input.IsKeyDown(VK.VK_W));
    }

    /// <summary>脚本先持键、后执行 check 时，只归还附属移动自己按下的方向。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CheckPreservesPreviouslyHeldDirections(bool forward, bool left)
    {
        using var action = new CancellationTokenSource();
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), action.Token, new GameWindow())
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands(action);
        if (forward) input.KeyDown(VK.VK_W);
        if (left) input.KeyDown(VK.VK_A);
        input.Events.Clear();
        input.Deliver = key => { if (key.StartsWith('+')) action.Cancel(); };
        RedArrowControl.QueueMovement(token =>
            MoveForwardTask.HoldAsync(input, token, GIActions.MoveForward, GIActions.MoveLeft), action.Token);
        await move.PendingMovement.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(forward, input.IsKeyDown(VK.VK_W));
        Assert.Equal(left, input.IsKeyDown(VK.VK_A));
        Assert.Equal(forward && left ? Array.Empty<string>() :
            forward ? new[] { "+VK_A", "-VK_A" } : new[] { "+VK_W", "-VK_W" }, input.Events);
        if (forward) input.KeyUp(VK.VK_W);
        if (left) input.KeyUp(VK.VK_A);
    }

    /// <summary>旋转寻敌的前台连点与后台移动独立，必须沿用前台首图的暂停代次。</summary>
    [Theory]
    [InlineData("held", 0)]
    [InlineData("capture", 0)]
    [InlineData("between", 1)]
    [InlineData("cancel", 1)]
    [InlineData("normal", 2)]
    public void ForwardTapsRespectExistingHoldAndOriginalFrame(string scenario, int taps)
    {
        using var action = new CancellationTokenSource();
        var runner = new RunnerContext();
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, action.Token, new GameWindow())
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands(action);
        Assert.Same(move, RedArrowControl.CurrentAction);
        if (scenario == "held") input.KeyDown(VK.VK_W);
        input.Events.Clear();
        int pause = move.PauseVersion;
        void PauseOnce()
        {
            runner.IsSuspend = true;
            runner.IsSuspend = false;
        }
        if (scenario == "capture") PauseOnce();
        input.Deliver = key =>
        {
            if (key != "+VK_W") return;
            if (scenario == "between") PauseOnce();
            if (scenario == "cancel") action.Cancel();
        };
        move.TapForwardTwice(pause);
        Assert.Equal(Enumerable.Repeat(new[] { "+VK_W", "-VK_W" }, taps).SelectMany(pair => pair), input.Events);
        Assert.Equal(scenario == "held", input.IsKeyDown(VK.VK_W));
        if (scenario == "held") input.KeyUp(VK.VK_W);
    }

    /// <summary>查键期间完成暂停及恢复时，不能在旧的检查结果上发键。</summary>
    [Fact]
    public async Task PauseDuringCheckKeyLookupDiscardsBothDirections()
    {
        var runner = new RunnerContext();
        var input = new RecordingChannel { OnQueryForward = () => { runner.IsSuspend = true; runner.IsSuspend = false; } };
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, default, new GameWindow())
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands();
        RedArrowControl.QueueMovement(token =>
            MoveForwardTask.HoldAsync(input, token, GIActions.MoveForward, GIActions.MoveLeft), default);
        await move.PendingMovement.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(input.Events);
    }

    /// <summary>取消时同时归还主方向和侧向，尚未启动的第二次检查不能补按。</summary>
    [Fact]
    public async Task CancellingQueuedCheckReleasesBothDirectionsAndSkipsPendingCheck()
    {
        using var cts = new CancellationTokenSource();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new RecordingChannel { Deliver = key => { if (key == "+VK_A") held.TrySetResult(); } };
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), cts.Token, new GameWindow())
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands(cts);
        RedArrowControl.QueueMovement(token => MoveForwardTask.HoldAsync(input, token, GIActions.MoveForward, GIActions.MoveLeft), cts.Token);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(2));
        bool late = false;
        RedArrowControl.QueueMovement(_ => { late = true; return Task.CompletedTask; }, cts.Token);
        cts.Cancel();
        await move.PendingMovement.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(late);
        Assert.Equal(new[] { "+VK_W", "+VK_A", "-VK_W", "-VK_A" }, input.Events);
    }

    /// <summary>取图后或主键已按下时暂停再恢复、失焦，不能再发下一键。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InvalidatedCheckCannotSendLateDirection(bool afterPrimary, bool pause)
    {
        var runner = new RunnerContext();
        var window = new GameWindow();
        var input = new RecordingChannel();
        using var action = new CancellationTokenSource();
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, action.Token, window)
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands(action);
        void Invalidate()
        {
            if (pause)
            {
                runner.IsSuspend = true;
                runner.IsSuspend = false;
            }
            else window.IsForeground = false;
        }

        input.Deliver = key => { if (afterPrimary && key == "+VK_W") Invalidate(); };
        RedArrowControl.QueueMovement(token =>
        {
            if (!afterPrimary) Invalidate();
            return MoveForwardTask.HoldAsync(input, token, GIActions.MoveForward, GIActions.MoveLeft);
        }, action.Token);
        await move.PendingMovement.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(afterPrimary ? new[] { "+VK_W", "-VK_W" } : Array.Empty<string>(), input.Events);
    }

    /// <summary>两键都已按下后再暂停、恢复或失焦，也要提前归还，不能等满一秒。</summary>
    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("focus")]
    public async Task CheckReleasesHeldDirectionsWhenInputBecomesInvalid(string scenario)
    {
        using var action = new CancellationTokenSource();
        var runner = new RunnerContext();
        var window = new GameWindow();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new RecordingChannel { Deliver = key => { if (key == "+VK_A") held.TrySetResult(); } };
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, runner, action.Token, window)
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands(action);
        RedArrowControl.QueueMovement(token =>
            MoveForwardTask.HoldAsync(input, token, GIActions.MoveForward, GIActions.MoveLeft), action.Token);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(2));
        if (scenario == "focus") window.IsForeground = false;
        else
        {
            runner.IsSuspend = true;
            if (scenario == "resume") runner.IsSuspend = false;
        }

        await move.PendingMovement.WaitAsync(TimeSpan.FromMilliseconds(750));
        Assert.Equal(new[] { "+VK_W", "+VK_A", "-VK_W", "-VK_A" }, input.Events);
        Assert.False(input.IsKeyDown(VK.VK_W));
        Assert.False(input.IsKeyDown(VK.VK_A));
    }

    /// <summary>脚本先按或后按前进键时，附属移动都不能在接管后补按或提前松键。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScriptTakesOverBeforeOrAfterCheckPresses(bool holding)
    {
        using var action = new CancellationTokenSource();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new RecordingChannel { Deliver = key => { if (key == "+VK_A") reached.TrySetResult(); } };
        using var move = new RedArrowControl(input, VK.VK_W, VK.VK_S, new RunnerContext(), action.Token, new GameWindow())
            { ResolveKey = RecordingChannel.Resolve };
        using var tracked = move.TrackCommands(action);
        RedArrowControl.QueueMovement(async token =>
        {
            if (!holding)
            {
                reached.SetResult();
                await resume.Task; // 模拟取消后才返回的截图
            }
            await MoveForwardTask.HoldAsync(input, token, GIActions.MoveForward, GIActions.MoveLeft);
        }, action.Token);

        await reached.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using (RedArrowControl.YieldToMovement(VK.VK_W))
            input.KeyDown(VK.VK_W);
        resume.SetResult();
        await move.PendingMovement.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(input.IsKeyDown(VK.VK_W));
        Assert.False(input.IsKeyDown(VK.VK_A));
        Assert.Equal(holding ? new[] { "+VK_W", "+VK_A", "-VK_W", "-VK_A", "+VK_W" } : new[] { "+VK_W" }, input.Events);
        input.KeyUp(VK.VK_W);
    }

    /// <summary>复苏或恢复传送接管后，两种模式都不再发送转向、下压或前进。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryStopsAimAndForwardWithoutCancellingFight(bool advance)
    {
        using var fight = new CancellationTokenSource();
        using var action = CancellationTokenSource.CreateLinkedTokenSource(fight.Token);
        var input = new RecordingChannel();
        using var move = new RedArrowControl(input, advance ? VK.VK_W : VK.VK_NONAME, VK.VK_S,
            new RunnerContext(), action.Token, new GameWindow());
        using var tracked = move.TrackCommands(action);
        move.Update(true, 0);
        Assert.True(move.TryRotate(1, 2));
        RedArrowControl.StopForRecovery();
        RedArrowControl.StopForRecovery();
        Assert.True(move.Recovering);
        Assert.True(move.SuppressViewReset);
        RedArrowControl.FinishSwimRecovery();
        Assert.False(move.SuppressViewReset);
        Assert.True(move.Recovering);
        Assert.True(action.IsCancellationRequested);
        Assert.False(fight.IsCancellationRequested);
        Assert.False(move.TryRotate(0, 1));
        Assert.False(move.TryRotate(10, 2));
        move.Update(true, move.Version);
        Assert.Equal(advance ? new[] { "+VK_W", "1,2", "-VK_W" } : new[] { "1,2" }, input.Events);
        // 同一动作之后再进入传送时，不能在地图界面回正。
        RedArrowControl.StopForRecovery();
        Assert.True(move.SuppressViewReset);
    }

    /// <summary>可切换前台和存活状态的窗口替身，不调用系统窗口。</summary>
    internal sealed class GameWindow : IGameWindow
    {
        public nint Handle => 1;
        public int ProcessId => 1;
        public GameViewport Viewport => default;
        public bool IsAlive { get; set; } = true;
        public bool IsForeground { get; set; } = true;
        public bool IsMinimized { get; set; }
        public bool RequiresForeground { get; set; } = true;
        public event EventHandler? ViewportChanged { add { } remove { } }
        public void Activate() => throw new NotSupportedException();
        public void Dispose() { }
    }

    /// <summary>仅记录本次测试发出的键，支持在查键时切换焦点以及模拟发键异常。</summary>
    internal sealed class RecordingChannel : InputChannelBase
    {
        internal readonly List<string> Events = [];
        internal bool FailDown;
        internal Action<string>? Deliver;
        internal Action? OnQueryForward;

        // 不读取实际键位配置，用固定的内存键模拟方向键交接。
        internal static KeyId Resolve(GIActions action) => action switch
        {
            GIActions.MoveForward => KeyId.W,
            GIActions.MoveLeft => KeyId.A,
            _ => throw new NotSupportedException()
        };

        public override IInputChannel SimulateAction(GIActions action, KeyType type = KeyType.KeyPress)
        {
            var key = Resolve(action).ToVK();
            if (type == KeyType.KeyDown) KeyDown(key);
            else if (type == KeyType.KeyUp) KeyUp(key);
            else if (type == KeyType.KeyPress) KeyPress(key);
            else throw new NotSupportedException();
            return this;
        }

        public override bool IsKeyDown(VK key)
        {
            if (key == VK.VK_W) OnQueryForward?.Invoke();
            return base.IsKeyDown(key);
        }

        protected override void OnKeyDown(VK key)
        {
            Events.Add("+" + key);
            Deliver?.Invoke("+" + key);
            if (FailDown) throw new InvalidOperationException();
        }

        protected override void OnKeyUp(VK key)
        {
            Events.Add("-" + key);
            Deliver?.Invoke("-" + key);
        }

        protected override void OnMouseClick(InputMouseButton button)
        {
            if (button != InputMouseButton.Middle) throw new NotSupportedException();
            Deliver?.Invoke("middle");
            Events.Add("middle");
        }

        protected override void OnMouseButton(InputMouseButton button, bool down) => throw new NotSupportedException();
        protected override void OnMoveBy(int dx, int dy) => Events.Add($"{dx},{dy}");
        protected override void OnMoveTo(double absX, double absY) => throw new NotSupportedException();
        protected override void OnScroll(int clicks) => throw new NotSupportedException();
    }
}
