using System.Text.Json;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.KeyMacro.Script;
using BetterGenshinImpact.GameTask.Operator;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using Microsoft.Extensions.Logging.Abstractions;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.OperatorTests;

/// <summary>检查键鼠动作的执行顺序、坐标、中途停下时松开按键，以及参数检查。不发送真实输入。</summary>
public class GameInputSequenceTests
{
    /// <summary>记录收到的输入。</summary>
    private readonly RecordingChannel _input = new();

    /// <summary>执行一组动作。</summary>
    private void Run(IReadOnlyList<GameInputStep> steps, Func<string?>? findInterruption = null, double dpiScale = 1, CancellationToken ct = default)
        => new GameInputSequence(steps, (x, y) => _input.Events.Add($"move {x},{y}"), dpiScale, () => _input, false, findInterruption ?? (() => null), ct).Run(_ => { });

    /// <summary>按顺序执行；没有松开的键在结束时松开。</summary>
    [Fact]
    public void Steps_ShouldRunInOrderAndRelease()
    {
        Run([
            new GameInputStep(GameInputStepType.KeyDown, "w"),
            new GameInputStep(GameInputStepType.KeyPress, "space", DurationMs: 10),
            new GameInputStep(GameInputStepType.Click, X: 960, Y: 540),
            new GameInputStep(GameInputStepType.Click, Button: KeyMacroMouseButton.Right),
            new GameInputStep(GameInputStepType.Scroll, Amount: -2)
        ]);
        Assert.Equal(["down VK_W", "down VK_SPACE", "up VK_SPACE", "move 960,540", "down Left", "up Left", "down Right", "up Right", "scroll -1", "scroll -1", "up VK_W"],
            _input.Events);
    }

    /// <summary>条件不满足时立即停下并松开按键；一开始就不满足时什么也不发送。</summary>
    [Fact]
    public void Interruption_ShouldStopAndRelease()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Run(
            [new GameInputStep(GameInputStepType.KeyDown, "w"), new GameInputStep(GameInputStepType.Wait, DurationMs: 5000), new GameInputStep(GameInputStepType.KeyPress, "f")],
            () => _input.Events.Count > 0 ? "游戏不在前台" : null));
        Assert.Contains("游戏不在前台，在第 1 个动作停下", error.Message);
        Assert.Equal(["down VK_W", "up VK_W"], _input.Events);

        _input.Events.Clear();
        Assert.Throws<InvalidOperationException>(() => Run([new GameInputStep(GameInputStepType.KeyPress, "f")], () => "有任务正在运行"));
        Assert.Throws<OperationCanceledException>(() => Run([new GameInputStep(GameInputStepType.KeyPress, "f")], ct: new CancellationToken(true)));
        Assert.Empty(_input.Events);
    }

    /// <summary>拖动时分成小段移动，最后停在目标位置。</summary>
    [Fact]
    public void Drag_ShouldMoveGradually()
    {
        Run([
            new GameInputStep(GameInputStepType.MouseDown, X: 300, Y: 540),
            new GameInputStep(GameInputStepType.MoveTo, X: 1500, Y: 540, DurationMs: 100),
            new GameInputStep(GameInputStepType.MouseUp)
        ]);
        Assert.Equal(["move 300,540", "down Left"], _input.Events.Take(2));
        Assert.Equal(["move 1500,540", "up Left"], _input.Events.TakeLast(2));
        var moves = _input.Events.Skip(2).SkipLast(1).Select(item => int.Parse(item[5..item.IndexOf(',')])).ToArray();
        Assert.Equal(10, moves.Length);
        Assert.Equal(moves.Order(), moves);
    }

    /// <summary>相对移动按系统缩放换算，分段后总距离不变。</summary>
    [Fact]
    public void MoveBy_ShouldKeepTotalDistance()
    {
        Run([new GameInputStep(GameInputStepType.MoveBy, X: 333, Y: -100, DurationMs: 70)], dpiScale: 1.5);
        var moves = _input.Events.Select(item => item[3..].Split(',').Select(int.Parse).ToArray()).ToArray();
        Assert.Equal(7, moves.Length);
        Assert.Equal((499, -150), (moves.Sum(move => move[0]), moves.Sum(move => move[1])));
    }

    /// <summary>不能执行的动作在发送任何输入之前拒绝。</summary>
    [Theory]
    [InlineData("""{"type":"keyPress"}""", "key 和 action")]
    [InlineData("""{"type":"keyPress","key":"不存在"}""", "没有名为")]
    [InlineData("""{"type":"keyPress","key":"lwin"}""", "Windows 键")]
    [InlineData("""{"type":"click","x":100}""", "x 和 y")]
    [InlineData("""{"type":"click","x":1921,"y":10}""", "1920×1080")]
    [InlineData("""{"type":"moveTo"}""", "x 和 y")]
    [InlineData("""{"type":"moveBy"}""", "moveBy")]
    [InlineData("""{"type":"scroll","amount":0}""", "amount")]
    [InlineData("""{"type":"wait"}""", "durationMs")]
    [InlineData("""{"type":"wait","durationMs":60001}""", "durationMs")]
    [InlineData("""{"type":"text","text":""}""", "text")]
    [InlineData("""{"type":"moveBy","x":10}""", "后台", true)]
    [InlineData("""{"type":"click","button":"middle"}""", "后台", true)]
    public void InvalidStep_ShouldBeRejected(string json, string message, bool isBackground = false)
    {
        var step = Read($$"""{"steps":[{{json}}]}""").Steps[0];
        Assert.Contains(message, Assert.Throws<ArgumentException>(() => step.Validate(1920, 1080, isBackground)).Message);
    }

    /// <summary>能执行的动作通过检查，说明文字写明要做什么。</summary>
    [Fact]
    public void ValidSteps_ShouldBeDescribed()
    {
        var request = Read("""
            {"background":true,"steps":[{"type":"keyPress","key":"F","durationMs":500},{"type":"click","x":0,"y":1080},{"type":"wait","durationMs":1000}]}
            """);
        Assert.True(request.Background);
        Assert.All(request.Steps, step => step.Validate(1920, 1080, true));
        Assert.Equal([("按 F", "按住 500 毫秒"), ("点击左键", "(0, 1080)"), ("等待", "1000 毫秒")], request.Steps.Select(step => step.Describe()));
        Assert.Throws<JsonException>(() => Read("""{"steps":[{"type":"keyPress","keys":"f"}]}"""));
    }

    /// <summary>数量、总时长和网页版的限制，错误中写明是第几个动作。</summary>
    [Fact]
    public async Task Performer_ShouldValidateBeforeSending()
    {
        var runtime = TestGameRuntime.Create(new FakeSystemInfo(new RECT(0, 0, 1920, 1080), 1) { CaptureAreaRect = new RECT(0, 0, 1920, 1080) });
        var performer = new GameInputPerformer(new TaskStopService(NullLogger<TaskStopService>.Instance), NullLogger<GameInputPerformer>.Instance);
        var wait = new GameInputStep(GameInputStepType.Wait, DurationMs: 31_000);
        Assert.Contains("数量", (await Fail([])).Message);
        Assert.Contains("60 秒", (await Fail([wait, wait])).Message);
        Assert.Contains("第 2 个动作：网页版", (await Fail([new GameInputStep(GameInputStepType.Wait, DurationMs: 1), new GameInputStep(GameInputStepType.Text, Text: "你好")])).Message);
        // 等待不发送输入，可以真正执行一次
        await performer.PerformAsync(runtime, [new GameInputStep(GameInputStepType.Wait, DurationMs: 1)], false, CancellationToken.None);

        Task<ArgumentException> Fail(GameInputStep[] steps)
            => Assert.ThrowsAsync<ArgumentException>(() => performer.PerformAsync(runtime, steps, false, CancellationToken.None));
    }

    /// <summary>停止对已经提交的每一组动作都有效，包括还在排队的；之后提交的照常执行。</summary>
    [Fact]
    public async Task Performer_StopShouldIncludeQueued()
    {
        var runtime = TestGameRuntime.Create(new FakeSystemInfo(new RECT(0, 0, 1920, 1080), 1) { CaptureAreaRect = new RECT(0, 0, 1920, 1080) });
        var stopService = new TaskStopService(NullLogger<TaskStopService>.Instance);
        var performer = new GameInputPerformer(stopService, NullLogger<GameInputPerformer>.Instance);
        // 等待不发送输入；时间远长于停止所需的时间，没有停下时会超时
        var running = Perform(30_000);
        var queued = Perform(30_000);

        stopService.StopAll(TaskStopReason.UserRequested);
        await Assert.ThrowsAsync<InvalidOperationException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queued.WaitAsync(TimeSpan.FromSeconds(10)));
        await Perform(1).WaitAsync(TimeSpan.FromSeconds(10));

        Task Perform(int durationMs)
            => performer.PerformAsync(runtime, [new GameInputStep(GameInputStepType.Wait, DurationMs: durationMs)], false, CancellationToken.None);
    }

    /// <summary>按对外接口的规则读取请求。</summary>
    private static PerformInputRequest Read(string json) => JsonSerializer.Deserialize<PerformInputRequest>(json, ExternalAccessJson.ReadOptions)!;

    /// <summary>只记录、不发送的输入通道。</summary>
    private sealed class RecordingChannel : InputChannelBase
    {
        /// <summary>收到的输入。</summary>
        public List<string> Events { get; } = [];

        /// <inheritdoc />
        protected override void OnKeyDown(User32.VK key) => Events.Add("down " + key);

        /// <inheritdoc />
        protected override void OnKeyUp(User32.VK key) => Events.Add("up " + key);

        /// <inheritdoc />
        protected override void OnMouseButton(InputMouseButton button, bool down) => Events.Add((down ? "down " : "up ") + button);

        /// <inheritdoc />
        protected override void OnMoveBy(int dx, int dy) => Events.Add($"by {dx},{dy}");

        /// <inheritdoc />
        protected override void OnMoveTo(double absX, double absY) => throw new InvalidOperationException("移动应当交给运行环境换算坐标。");

        /// <inheritdoc />
        protected override void OnScroll(int clicks) => Events.Add("scroll " + clicks);
    }
}
