using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.UnitTest.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.GameHosting;

/// <summary>定时与快捷键的准入：去重、补做、忙碌策略和进度的保存。不启动应用或游戏。</summary>
public sealed class PlanTriggerServiceTests
{
    /// <summary>到点立即为选择的账号提交，重启和回拨时钟都不会再次运行同一时刻；重启后从执行记录显示最近一次结果。</summary>
    [Fact]
    public async Task Schedule_RunsOnceAcrossRestart()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Cloud));
        var trigger = CreateTrigger(host);
        trigger.Accounts = [host.Id("小号"), host.Id("大号")];
        trigger.RunMode = PuloniaAccountRunMode.Sequential;
        var plan = await host.SavePlanAsync(triggers: trigger);
        var service = CreateService(host);

        await service.CheckAsync([plan]);
        await service.CheckAsync([plan]);
        var runs = host.Scheduler.GetUnfinished();
        Assert.Equal([host.Id("小号"), host.Id("大号")], runs.Select(run => run.AccountId));
        await host.FinishAsync("小号");
        await host.FinishAsync("大号", PuloniaTaskRunStatus.Failed);
        await host.WaitForRecordAsync(runs[1].RunId);
        // 多个账号合并成一个结果，显示最需要注意的；结果在记录写入以后才通知
        await RunScheduleTestHost.WaitAsync(() => service.GetStatuses().Single().RunStatus == PuloniaTaskRunStatus.Failed, null);
        Assert.Equal(PuloniaTaskRunStatus.Failed, Assert.Single(service.GetStatuses()).RunStatus);

        // 停止后才读取：正在写盘时可能读到上一版
        await host.StopSchedulerAsync();
        Assert.Equal(DateTimeOffset.Parse("2026-10-04T04:00:00+08:00"), Assert.Single(await ReadCursorsAsync(host)).LastOccurrenceUtc);
        host.StartScheduler();
        host.Clock.Advance(TimeSpan.FromMinutes(-20));
        var restarted = CreateService(host);
        await restarted.CheckAsync([plan]);
        Assert.Empty(host.Scheduler.GetUnfinished());
        Assert.Equal(PuloniaTaskRunStatus.Failed, Assert.Single(restarted.GetStatuses()).RunStatus);
    }

    /// <summary>没有上次的定时进度时从现在开始，不补做；进度立即写盘，下次启动可以正常补做。</summary>
    [Fact]
    public async Task Schedule_WithoutProgressStartsFromNow()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local));
        await host.StopSchedulerAsync();
        File.Delete(host.Store.RunSchedulePath);
        var plan = await host.SavePlanAsync(triggers: CreateTrigger(host));

        host.StartScheduler();
        await CreateService(host).CheckAsync([plan]);
        Assert.Empty(host.Scheduler.GetUnfinished());
        await host.StopSchedulerAsync();

        host.StartScheduler();
        host.Clock.Advance(TimeSpan.FromHours(24.5));
        await CreateService(host).CheckAsync([plan]);
        Assert.Single(host.Scheduler.GetUnfinished());
    }

    /// <summary>删除计划或触发器后剔除进度；停用的定时和读取失败的计划保留进度，快捷键没有进度。</summary>
    [Fact]
    public async Task Schedule_PrunesOrphanCursors()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local));
        var disabled = CreateTrigger(host);
        disabled.Enabled = false;
        var hotkey = CreateTrigger(host);
        hotkey.Kind = PuloniaTaskTriggerKind.Hotkey;
        var plan = await host.SavePlanAsync(triggers: [disabled, hotkey]);
        await host.StopSchedulerAsync();
        await host.Store.SaveRunScheduleAsync(PuloniaTaskJson.Write(new PuloniaRunScheduleState
        {
            Triggers = [CreateCursor(plan.Id, disabled.Id), CreateCursor(plan.Id, hotkey.Id), CreateCursor(PuloniaId.NewPlanId(), PuloniaId.NewTriggerId())]
        }));
        host.StartScheduler();
        var service = CreateService(host);

        await service.CheckAsync([plan]);
        Assert.Equal(disabled.Id, Assert.Single(await ReadCursorsAsync(host)).TriggerId);
        await service.CheckAsync([], [plan.Id]);
        Assert.Single(await ReadCursorsAsync(host));
        await service.CheckAsync([]);
        Assert.Empty(await ReadCursorsAsync(host));

        PuloniaTaskTriggerState CreateCursor(string planId, string triggerId) => new()
        {
            PlanId = planId, TriggerId = triggerId, TriggerActivatedAtUtc = disabled.ActivatedAtUtc, LastOccurrenceUtc = host.Clock.GetUtcNow().AddDays(-1)
        };
    }

    /// <summary>离线多日只补做时限内最新的一次，关闭补做时不运行旧时间。</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Schedule_CatchUpIsBounded(bool catchUp, int expected)
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local));
        host.Clock.Advance(TimeSpan.FromHours(2));
        var trigger = CreateTrigger(host);
        trigger.ActivatedAtUtc = host.Clock.GetUtcNow().AddDays(-20);
        trigger.CatchUp = catchUp;
        await CreateService(host).CheckAsync([await host.SavePlanAsync(triggers: trigger)]);

        var runs = host.Scheduler.GetUnfinished();
        Assert.Equal(expected, runs.Count);
        if (runs.Count > 0)
        {
            Assert.Equal(DateTimeOffset.Parse("2026-10-04T04:00:00+08:00"), runs[0].OccurrenceUtc);
        }
    }

    /// <summary>关闭补做时，两轮检查之间长时间没有检查（例如系统睡眠）期间到点的仍按错过处理。</summary>
    [Fact]
    public async Task Schedule_SkipsOccurrenceAfterPollingGap()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local));
        host.Clock.Advance(TimeSpan.FromSeconds(48));
        var trigger = CreateTrigger(host);
        (trigger.CatchUp, trigger.Cron) = (false, "1 4 * * *");
        var plan = await host.SavePlanAsync(triggers: trigger);
        var service = CreateService(host);
        await service.CheckAsync([plan]);
        host.Clock.Advance(TimeSpan.FromMinutes(10));
        await service.CheckAsync([plan]);

        Assert.Empty(host.Scheduler.GetUnfinished());
        Assert.Equal(PuloniaTaskTriggerOutcome.Missed, Assert.Single(service.GetStatuses()).Outcome);
        Assert.Equal(DateTimeOffset.Parse("2026-10-04T04:01:00+08:00"), Assert.Single(await ReadCursorsAsync(host)).LastOccurrenceUtc);
    }

    /// <summary>迟到判定：容差内准点；持续检查时上一轮之后到点的不算错过；首轮或空档后超过容差算错过。</summary>
    [Theory]
    [InlineData(3, null, false)]
    [InlineData(11, null, true)]
    [InlineData(11, -10, false)]
    [InlineData(11, 0, true)]
    [InlineData(11, 5, true)]
    public void IsMissedWithoutCatchUp_UsesPreviousObservation(int lateSeconds, int? observedOffsetSeconds, bool expected)
    {
        var due = DateTimeOffset.Parse("2026-10-04T04:01:00+08:00");
        DateTimeOffset? observedSince = observedOffsetSeconds is { } offset ? due.AddSeconds(offset) : null;
        Assert.Equal(expected, PlanTriggerService.IsMissedWithoutCatchUp(due, due.AddSeconds(lateSeconds), observedSince));
    }

    /// <summary>忙碌策略按账号判断，同一计划不会越排越多。</summary>
    [Theory]
    [InlineData(PuloniaTaskBusyPolicy.Skip, 1)]
    [InlineData(PuloniaTaskBusyPolicy.QueueOnce, 2)]
    public async Task BusyPolicy_IsBoundedPerAccount(PuloniaTaskBusyPolicy policy, int expected)
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Cloud));
        var trigger = CreateTrigger(host);
        (trigger.BusyPolicy, trigger.Cron, trigger.Accounts) = (policy, "* * * * *", [host.Id("大号"), host.Id("小号")]);
        var plan = await host.SavePlanAsync(triggers: trigger);
        await host.SubmitAsync(plan, ["大号"]);
        await RunScheduleTestHost.WaitAsync(() => host.Events.Contains("开始 大号"), "没有开始");
        var service = CreateService(host);
        for (var index = 0; index < 3; index++)
        {
            await service.CheckAsync([plan]);
            await RunScheduleTestHost.WaitAsync(() => host.Events.Contains("开始 小号"), "没有开始");
            host.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var runs = host.Scheduler.GetUnfinished();
        Assert.Equal(expected, runs.Count(run => run.AccountId == host.Id("大号")));
        Assert.Equal(expected, runs.Count(run => run.AccountId == host.Id("小号")));
    }

    /// <summary>轮到时再次检查：已经超过时限或已经停用的不再开始，并留下执行记录。</summary>
    [Theory]
    [InlineData(false, PuloniaTaskRunStatus.Expired)]
    [InlineData(true, PuloniaTaskRunStatus.Cancelled)]
    public async Task QueuedRun_IsCheckedAgainBeforeStarting(bool disables, PuloniaTaskRunStatus expected)
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local));
        await host.SubmitAsync(await host.SavePlanAsync("前面的"), ["大号"]);
        await RunScheduleTestHost.WaitAsync(() => host.Events.Length == 1, "没有开始");
        var plan = await host.SavePlanAsync(triggers: CreateTrigger(host));
        await CreateService(host).CheckAsync([plan]);
        var queued = host.Scheduler.GetUnfinished().Single(run => run.PlanId == plan.Id).RunId;

        if (disables)
        {
            plan.Triggers[0].Enabled = false;
            await host.Store.SavePlanAsync(plan);
        }
        else
        {
            host.Clock.Advance(TimeSpan.FromHours(7));
        }

        await host.FinishAsync("大号");
        var record = await host.WaitForRecordAsync(queued);
        Assert.Equal((expected, plan.Triggers[0].Id), (record.Status, record.Request.TriggerId));
        Assert.Null(record.StartedAt);
    }

    /// <summary>快捷键没有指定账号时为眼前的游戏运行；连按只算一次，按单调计时去抖，时钟回拨后仍能再次触发。</summary>
    [Fact]
    public async Task Hotkey_RunsForFocusedAccountOnce()
    {
        await using var host = await RunScheduleTestHost.CreateAsync(("大号", GamePlace.Local), ("小号", GamePlace.Cloud));
        var trigger = CreateTrigger(host);
        trigger.Kind = PuloniaTaskTriggerKind.Hotkey;
        var plan = await host.SavePlanAsync(triggers: trigger);
        var service = CreateService(host);

        await service.FireHotkeyAsync(plan.Id, trigger.Id, host.Id("小号"));
        await service.FireHotkeyAsync(plan.Id, trigger.Id, host.Id("大号"));
        var run = Assert.Single(host.Scheduler.GetUnfinished());
        Assert.Equal(host.Id("小号"), run.AccountId);
        await host.FinishAsync("小号");
        await host.WaitForRecordAsync(run.RunId);

        host.Clock.Advance(TimeSpan.FromMinutes(-20));
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        await service.FireHotkeyAsync(plan.Id, trigger.Id, host.Id("小号"));
        Assert.Single(host.Scheduler.GetUnfinished());
        Assert.Empty(await ReadCursorsAsync(host));
    }

    /// <summary>已启用、当前时刻刚到点的定时。</summary>
    private static PuloniaTaskTrigger CreateTrigger(RunScheduleTestHost host) => new()
    {
        Enabled = true, ActivatedAtUtc = host.Clock.GetUtcNow().AddHours(-1)
    };

    /// <summary>读取已经写盘的定时进度。</summary>
    private static async Task<IReadOnlyList<PuloniaTaskTriggerState>> ReadCursorsAsync(RunScheduleTestHost host)
        => (await host.Store.LoadRunScheduleAsync()).State!.Triggers;

    /// <summary>建立触发服务；执行记录从磁盘重新读取，与软件重新启动后相同。</summary>
    private static PlanTriggerService CreateService(RunScheduleTestHost host)
    {
        var tasks = new PuloniaTaskService(host.Store, new PuloniaTaskBuilder(host.Store), [new PuloniaTestTaskExecutor(new PuloniaTestTaskRegistry())],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance), accountService: host.Accounts);
        host.Services.Add(tasks);
        return new PlanTriggerService(host.Store, host.Scheduler, host.Accounts, tasks, host.Clock);
    }
}
