using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.UnitTest.ServiceTests.GameHosting;

/// <summary>运行调度：多个账号的先后、游戏的打开和关闭、跳过、停止，以及重新启动后接着处理。</summary>
public sealed class AccountRunSchedulerTests
{
    /// <summary>同时运行：不同的地方一起开始，同一个地方仍然依次；都做完后只执行一次“完成后”。</summary>
    [Fact]
    public async Task Parallel_StartsEachPlaceAtOnceAndSharesPlacesInOrder()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("三号", GamePlace.Local), ("小号", GamePlace.Cloud));
        var plan = await host.SavePlanAsync(action: PuloniaCompletionAction.Shutdown);

        await host.SubmitAsync(plan, ["大号", "三号", "小号"]);
        // 两边都要进入游戏，进入前各自先换好账号，避免带着上次的登录把另一边顶下线
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 4, null);
        Assert.Equal(["开始 大号", "开始 小号", "换号打开 大号", "换号打开 小号"], host.Events.Order(StringComparer.Ordinal));

        // 1. 大号失败不影响后面的账号；本机换成三号，不关闭游戏
        await host.FinishAsync("大号", PuloniaTaskRunStatus.Failed);
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 5, null);
        Assert.Equal("开始 三号", host.Events[4]);

        // 2. 各自做完后关闭这次自动打开的游戏，最后关机一次
        await host.FinishAsync("小号");
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 6, null);
        await host.FinishAsync("三号");
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 8, null);
        Assert.Equal(["关闭 小号", "关闭 三号", "完成后 Shutdown"], host.Events[5..]);
    }

    /// <summary>依次运行：不论在哪里，前一个账号结束后才轮到下一个。</summary>
    [Fact]
    public async Task Sequential_RunsOneAccountAtATime()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Cloud));
        await host.SubmitAsync(await host.SavePlanAsync(), ["小号", "大号"], PuloniaAccountRunMode.Sequential);

        await host.ExpectEventsAsync("打开 小号", "开始 小号");
        await host.FinishAsync("小号", PuloniaTaskRunStatus.Interrupted);
        await host.ExpectEventsAsync("打开 小号", "开始 小号", "关闭 小号", "开始 大号");
    }

    /// <summary>用户自己打开的游戏保持不动；用户只为一个账号点“开始”时，自动打开的也留着。计划要求关闭游戏时都关闭。</summary>
    [Theory]
    [InlineData(true, false, PuloniaCompletionAction.None, false)]
    [InlineData(false, true, PuloniaCompletionAction.None, false)]
    [InlineData(false, false, PuloniaCompletionAction.None, true)]
    [InlineData(true, true, PuloniaCompletionAction.CloseGame, true)]
    public async Task GameIsClosedOnlyWhenOpenedAutomatically(bool isOpenedByUser, bool isAttended, PuloniaCompletionAction action, bool closes)
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("小号", GamePlace.Cloud));
        if (isOpenedByUser)
        {
            host.OpenByUser("小号", GamePlace.Cloud);
        }

        var runs = await host.SubmitAsync(await host.SavePlanAsync(action: action), ["小号"], isAttended: isAttended);
        await host.FinishAsync("小号");
        await host.WaitForRecordAsync(runs[0]);

        Assert.Equal(closes, host.Events.Contains("关闭 小号"));
    }

    /// <summary>账号正开在另一个地方时直接在那边运行；那边有任务时排在后面。</summary>
    [Fact]
    public async Task OpenedElsewhere_RunsThere()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Local));
        host.OpenByUser("小号", GamePlace.Cloud);
        var plan = await host.SavePlanAsync();

        await host.SubmitAsync(plan, ["大号", "小号"]);
        await host.SubmitAsync(plan, ["小号"]);
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 3, null);
        Assert.Equal(["开始 大号", "开始 小号", "换号打开 大号"], host.Events.Order(StringComparer.Ordinal));
        await host.FinishAsync("小号");
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 4, null);
        Assert.Equal("开始 小号", host.Events[3]);
        await host.FinishAsync("小号");
    }

    /// <summary>桌面分身里是别的账号：空闲时换过来，分身保留；定时遇到没有登录资料的账号时跳过并通知。</summary>
    [Theory]
    [InlineData("小号", false, true)]
    [InlineData("小号无资料", false, false)]
    [InlineData("小号无资料", true, true)]
    public async Task Desktop_SwitchesWhenIdle(string name, bool isAttended, bool isSwitched)
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Desktop), (name, GamePlace.Desktop));
        host.OpenByUser("大号", GamePlace.Desktop);

        var runs = await host.SubmitAsync(await host.SavePlanAsync(), [name], isAttended: isAttended);

        if (isSwitched)
        {
            await host.ExpectEventsAsync("换下 大号", "打开 " + name, "开始 " + name);
            return;
        }

        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, (await host.WaitForRecordAsync(runs[0])).Status);
        Assert.StartsWith("通知", Assert.Single(host.Events));
    }

    /// <summary>定时遇到需要登录时立即通知并等待：登录后自动开始，一直没有登录时跳过，轮到后面的账号。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NeedsLogin_NotifiesAndWaits(bool logsIn)
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("小号", GamePlace.Cloud), ("大号", GamePlace.Local));
        host.AccountsNeedingLogin.Add(host.Id("小号"));
        var runs = await host.SubmitAsync(await host.SavePlanAsync(), ["小号", "大号"], PuloniaAccountRunMode.Sequential);

        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 2, "没有通知需要登录");
        host.Clock.Advance(TimeSpan.FromMinutes(59));
        await Task.Delay(100);
        Assert.Equal(PuloniaTaskRunStatus.Queued, host.Scheduler.GetUnfinished()[0].Status);
        if (logsIn)
        {
            host.AccountsNeedingLogin.Clear();
            await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 3, null);
            Assert.Equal("开始 小号", host.Events[2]);
            return;
        }

        host.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, (await host.WaitForRecordAsync(runs[0])).Status);
        await RunScheduleTestHost.WaitAsync(() => host.Events.Contains("开始 大号"), "跳过后没有轮到后面的账号");
    }

    /// <summary>用户停止一个账号后，同时提交、还没有开始的账号不再开始，也不关闭游戏和关机。</summary>
    [Fact]
    public async Task Cancel_DropsAccountsNotStarted()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Cloud));
        var runs = await host.SubmitAsync(await host.SavePlanAsync(action: PuloniaCompletionAction.Shutdown), ["大号", "小号"],
            PuloniaAccountRunMode.Sequential);
        await host.ExpectEventsAsync("开始 大号");

        await host.Scheduler.CancelAsync(runs[0]);

        Assert.Equal(PuloniaTaskRunStatus.Cancelled, (await host.WaitForRecordAsync(runs[0])).Status);
        Assert.Equal(PuloniaTaskRunStatus.Cancelled, (await host.WaitForRecordAsync(runs[1])).Status);
        await host.ExpectEventsAsync("开始 大号");
    }

    /// <summary>要求停止当前任务的运行先做；被停下的那一组中，其他账号照常继续。</summary>
    [Fact]
    public async Task StopCurrent_ReplacesOnlyTheRunningAccount()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("三号", GamePlace.Local));
        var plan = await host.SavePlanAsync();
        await host.SubmitAsync(plan, ["大号", "三号"]);
        await host.ExpectEventsAsync("开始 大号");

        await host.SubmitAsync(plan, ["大号"], policy: PuloniaTaskBusyPolicy.StopCurrent);
        await host.ExpectEventsAsync("开始 大号", "开始 大号");
        await host.FinishAsync("大号");
        await host.ExpectEventsAsync("开始 大号", "开始 大号", "开始 三号");
    }

    /// <summary>主程序意外退出后重新启动：接回仍在后台进程中执行的运行，做完后照常关闭自动打开的游戏，并接着安排依次运行中还没有开始的账号。</summary>
    [Fact]
    public async Task Restart_ReattachesAndContinuesTheGroup()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Cloud));
        var runs = await host.SubmitAsync(await host.SavePlanAsync(), ["小号", "大号"], PuloniaAccountRunMode.Sequential, isAttended: true);
        await host.ExpectEventsAsync("打开 小号", "开始 小号");
        await host.StopSchedulerAsync();

        host.StartScheduler();
        await RunScheduleTestHost.WaitAsync(() => host.Scheduler.FindAccount(runs[0]) is not null, "没有接回运行");
        await host.FinishAsync("小号");

        Assert.Equal(PuloniaTaskRunStatus.Succeeded, (await host.WaitForRecordAsync(runs[0])).Status);
        await host.ExpectEventsAsync("打开 小号", "开始 小号", "关闭 小号", "开始 大号");
    }

    /// <summary>重新启动时执行它的进程已经不在：有执行记录的以记录为准，没有的算中断；用户手动发起、还没有开始的不再开始。</summary>
    [Fact]
    public async Task Restart_WithoutProcessArchivesTheRest()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("三号", GamePlace.Local));
        var runs = await host.SubmitAsync(await host.SavePlanAsync(), ["大号", "三号"], isAttended: true);
        await host.ExpectEventsAsync("开始 大号");
        await host.StopSchedulerAsync();
        await host.FinishAsync("大号");

        host.StartScheduler();

        Assert.Equal(PuloniaTaskRunStatus.Interrupted, (await host.WaitForRecordAsync(runs[1])).Status);
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, (await host.WaitForRecordAsync(runs[0])).Status);
        await host.ExpectEventsAsync("开始 大号");
    }

    /// <summary>用户确认退出软件：还没有开始的记为取消，下次启动时不继续。</summary>
    [Fact]
    public async Task Stop_ClearsWaitingRuns()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("三号", GamePlace.Local));
        var runs = await host.SubmitAsync(await host.SavePlanAsync(), ["大号", "三号"]);
        await host.ExpectEventsAsync("开始 大号");

        await host.Scheduler.StopAsync();

        Assert.Equal(PuloniaTaskRunStatus.Cancelled, Assert.Single(await host.Store.ListHistoryAsync(), run => run.RunId == runs[1]).Status);
        Assert.Empty((await host.Store.LoadRunScheduleAsync()).State!.Groups);
    }
}
