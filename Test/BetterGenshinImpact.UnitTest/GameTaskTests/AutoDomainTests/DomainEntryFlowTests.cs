using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.SoloTask;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoDomainTests;

/// <summary>按截图顺序提供识别结果，记录实际入口流程下发的操作，不连接游戏或发送输入。</summary>
public sealed class DomainEntryFlowTests
{
    /// <summary>记录交互、选关、确认和切队的调用顺序。</summary>
    private readonly List<string> _actions = [];

    /// <summary>记录模拟等待，检查是否重复等待队伍页。</summary>
    private readonly List<int> _delays = [];

    /// <summary>门口存在交互提示。</summary>
    private DomainEntryFrame Door => new(Interact: () => Record("交互"));

    /// <summary>入口菜单中的确认图标。</summary>
    private DomainEntryFrame Menu => new(MenuTitle: true, SinglePlayer: true, Confirm: () => _actions.Add("单人"));

    /// <summary>队伍选择页同一位置的确认图标。</summary>
    private DomainEntryFrame Party => new(Party: true, Start: true, Confirm: () => _actions.Add("开始"));

    /// <summary>已确认秘境图标或地脉异常提示。</summary>
    private static DomainEntryFrame Inside => new(InDomain: true);

    /// <summary>记录一个无需实际延时的动作。</summary>
    private Task Record(string action)
    {
        _actions.Add(action);
        return Task.CompletedTask;
    }

    /// <summary>画面用完后停在最后一帧，以便检测超时和重复操作。</summary>
    private Task Run(DomainEntryFrame[] frames, bool training = false, bool partyFound = true,
        CancellationToken ct = default, Action<int>? onCapture = null)
    {
        var index = 0;
        return DomainEntryFlow.RunAsync(training, checkDomain =>
        {
            onCapture?.Invoke(index);
            var frame = frames[Math.Min(index++, frames.Length - 1)];
            if (frame.InDomain) Assert.True(checkDomain);
            return frame;
        }, () => Record("选关"), () =>
        {
            _actions.Add("切队");
            return Task.FromResult(partyFound);
        }, (ms, token) =>
        {
            token.ThrowIfCancellationRequested();
            _delays.Add(ms);
            return Task.CompletedTask;
        }, ct);
    }

    /// <summary>入口已打开时不按 F，等旧菜单和转场消失后先切队再开始。</summary>
    [Fact]
    public async Task OpenMenu_ConfirmsOnceAndSwitchesBeforeStart()
    {
        await Run([Menu with { Interact = Door.Interact }, Menu, Menu, default, Party, Party, Party, Party, default, Inside]);

        Assert.Equal(["选关", "单人", "切队", "开始"], _actions);
    }

    /// <summary>队伍页优先于同帧入口残影，不能先按交互或点击共享确认。</summary>
    [Fact]
    public async Task OpenParty_SkipsMenuAndWaitsForStart()
    {
        var early = Party with { Start = false };
        await Run([Party with { SinglePlayer = true, Interact = Door.Interact }, early, early, Party, Inside]);

        Assert.Equal(["切队", "开始"], _actions);
        Assert.Equal([500, 500, 1000], _delays);
    }

    /// <summary>普通门口只交互一次，旧帧和转场不影响后续选关和切队。</summary>
    [Fact]
    public async Task Door_DelayedFramesDoNotRepeatInput()
    {
        await Run([default, Door, Door, default, Menu, Menu, default, Party, Party, Party, Inside]);

        Assert.Equal(["交互", "选关", "单人", "切队", "开始"], _actions);
    }

    /// <summary>标题已显示、单人按钮还未识别时，只等待；选关后如果已进入队伍页也不补点。</summary>
    [Fact]
    public async Task TitleOnly_WaitsForButtonThenRechecksAfterSelection()
    {
        await Run([Menu with { SinglePlayer = false, Interact = Door.Interact }, Menu, Party, Party, Party, Inside]);

        Assert.Equal(["选关", "切队", "开始"], _actions);
    }

    /// <summary>培养指南在单人挑战解锁前就要选关；随后必须识别到按钮才确认。</summary>
    [Fact]
    public async Task Training_RequiresTitleBeforeSelectionAndButtonAfterwards()
    {
        var locked = Menu with { SinglePlayer = false };
        await Run([Menu with { MenuTitle = false }, locked, locked, Menu, Party, Party, Party, Inside], training: true);

        Assert.Equal(["选关", "单人", "切队", "开始"], _actions);
        Assert.Equal([500, 500], _delays.Take(2));
    }

    /// <summary>培养任务不能绕过选关，使用未确认的奖励和难度。</summary>
    [Fact]
    public async Task Training_AlreadyInParty_StopsBeforeInput()
    {
        var error = await Assert.ThrowsAsync<SoloTaskAbortException>(() => Run([Party], training: true));

        Assert.Equal(SoloTaskReasons.PageNotReached, error.Result.ReasonCode);
        Assert.Empty(_actions);
    }

    /// <summary>切队的白色确认已触发载入时，不能再点击开始。</summary>
    [Fact]
    public async Task SwitchAlreadyEnteredDomain_DoesNotClickStart()
    {
        await Run([Party, Party, default, Inside]);

        Assert.Equal(["切队"], _actions);
    }

    /// <summary>切队确认和显式开始触发的加载都可超过 20 帧，不能当作缺少开始按钮。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlowLoading_UsesSameWindowAfterSwitchOrStart(bool fromSwitch)
    {
        DomainEntryFrame[] beforeLoading = fromSwitch ? [Party, Party] : [Party, Party, Party];
        await Run([.. beforeLoading, .. new DomainEntryFrame[20], Inside]);

        Assert.Equal(fromSwitch ? "切队" : "切队,开始", string.Join(",", _actions));
    }

    /// <summary>切队失败会返回主界面，必须停止后续操作。</summary>
    [Fact]
    public async Task FailedSwitch_DoesNotStart()
    {
        var error = await Assert.ThrowsAsync<SoloTaskAbortException>(() => Run([Party], partyFound: false));

        Assert.Equal(SoloTaskReasons.PageNotReached, error.Result.ReasonCode);
        Assert.Equal(["切队"], _actions);
    }

    /// <summary>入口、队伍和载入超时都必须失败，不能凭短暂缺字开战或反复点击旧按钮。</summary>
    [Theory]
    [InlineData("未知", "")]
    [InlineData("门口", "交互")]
    [InlineData("菜单", "选关,单人")]
    [InlineData("队伍闪现", "选关,单人")]
    [InlineData("无开始文字", "切队")]
    public async Task Timeout_StopsAtLastConfirmedStep(string scenario, string expected)
    {
        DomainEntryFrame[] frames = scenario switch
        {
            "未知" => [new(Confirm: Menu.Confirm)],
            "门口" => [Door],
            "菜单" => [Menu],
            "队伍闪现" => [Menu, Menu, Party, default],
            "无开始文字" => [Party with { Start = false }],
            _ => throw new ArgumentException(scenario)
        };

        var error = await Assert.ThrowsAsync<SoloTaskAbortException>(() => Run(frames));

        Assert.Equal(SoloTaskReasons.PageNotReached, error.Result.ReasonCode);
        Assert.Equal(expected, string.Join(",", _actions));
        Assert.InRange(_delays.Sum(), 9000, 12000);
    }

    /// <summary>加载中的空白帧不能当作成功，返回队伍页也不能再点一次。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Loading_NeedsPositiveDomainSignal(bool returnToParty)
    {
        var error = await Assert.ThrowsAsync<SoloTaskAbortException>(() =>
            Run([Party, Party, Party, default, returnToParty ? Party : default]));

        Assert.Equal(SoloTaskReasons.PageNotReached, error.Result.ReasonCode);
        Assert.Equal(["切队", "开始"], _actions);
    }

    /// <summary>转场中途出现树脂提示时也要终止，不能继续进入战斗。</summary>
    [Fact]
    public async Task Loading_HandlesLateResinPrompt()
    {
        var error = await Assert.ThrowsAsync<SoloTaskAbortException>(() =>
            Run([Party, Party, Party, default, Party with { ResinPrompt = true }]));

        Assert.Equal(SoloTaskReasons.ResinExhausted, error.Result.ReasonCode);
        Assert.Equal(["切队", "开始"], _actions);
    }

    /// <summary>培养计划后续入口失败保留已领奖记录，首轮尚无消耗时仍为空。</summary>
    [Fact]
    public void ReentryFailure_PreservesPriorClaimsAndRewards()
    {
        var selector = new ResinClaimSelector(ResinCapabilities.Domain.Defaults, ResinCapabilities.Domain);
        var failure = SoloTaskResult.Failed(SoloTaskReasons.PageNotReached, "未进入秘境");
        Assert.Null(AutoDomainTask.BuildEntryFailureResult(failure, selector, []).Data);

        selector.RecordClaim(ResinKind.Original, 20);
        var result = AutoDomainTask.BuildEntryFailureResult(failure, selector, new() { ["摩拉"] = 100 });

        Assert.Equal(SoloTaskResultKind.Failed, result.Kind);
        Assert.Equal(SoloTaskReasons.PageNotReached, result.ReasonCode);
        Assert.Equal(ResinStopReason.Interrupted, result.Data!.Resin.StopReason);
        Assert.Equal(20, result.Data.Resin.Consumed.Original);
        Assert.Equal(100, result.Data.Rewards.ToDictionary()["摩拉"]);
    }

    /// <summary>即使能看见背景中的入口或队伍按钮，也先处理树脂不足。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResinPrompt_PrecedesInput(bool afterConfirm)
    {
        DomainEntryFrame[] frames = afterConfirm
            ? [Menu, Menu, Party with { ResinPrompt = true }]
            : [Menu with { ResinPrompt = true }];

        var error = await Assert.ThrowsAsync<SoloTaskAbortException>(() => Run(frames));

        Assert.Equal(SoloTaskReasons.ResinExhausted, error.Result.ReasonCode);
        Assert.Equal(SoloTaskResultKind.Skipped, error.Result.Kind);
        Assert.Equal(afterConfirm ? "选关,单人" : "", string.Join(",", _actions));
    }

    /// <summary>识别期间收到取消信号时，本帧的交互、确认和切队均不得下发。</summary>
    [Theory]
    [InlineData(0, "")]
    [InlineData(2, "交互,选关")]
    [InlineData(4, "交互,选关,单人")]
    [InlineData(5, "交互,选关,单人,切队")]
    public async Task CancelDuringCapture_DoesNotSendPendingInput(int cancelAt, string expected)
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Run([Door, Menu, Menu, Party, Party, Party, default], ct: cts.Token,
                onCapture: i => { if (i == cancelAt) cts.Cancel(); }));

        Assert.Equal(expected, string.Join(",", _actions));
    }
}
