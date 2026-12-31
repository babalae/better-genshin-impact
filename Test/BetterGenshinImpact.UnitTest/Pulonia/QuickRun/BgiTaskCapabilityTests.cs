using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Models;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>外部访问暴露的普通计划与触发器能力：列表、详情、预览、运行、等待、停止与热键触发。</summary>
public sealed class BgiTaskCapabilityTests : IAsyncLifetime
{
    /// <summary>测试环境。</summary>
    private QuickRunTestEnvironment _environment = null!;

    /// <summary>被测能力。</summary>
    private BgiTaskCapability _capability = null!;

    /// <summary>本测试独占的路线文件目录。</summary>
    private readonly string _routes = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>建立环境，能力尚未读取任何计划。</summary>
    public async Task InitializeAsync()
    {
        _environment = await QuickRunTestEnvironment.CreateAsync();
        _capability = new BgiTaskCapability(_environment.Tasks, _environment.Store);
        Directory.CreateDirectory(_routes);
    }

    /// <summary>停止服务并清理临时目录。</summary>
    public async Task DisposeAsync()
    {
        await _environment.DisposeAsync();
        if (Directory.Exists(_routes)) Directory.Delete(_routes, true);
    }

    /// <summary>保存一份含两条路线任务和给定触发器的计划。</summary>
    private async Task<PuloniaTaskPlan> SavePlanAsync(string name = "每日计划", params PuloniaTaskTrigger[] triggers)
        => await _environment.Store.SavePlanAsync(new PuloniaTaskPlan
        {
            Name = name,
            Description = "计划说明",
            RootTask = new PuloniaTask
            {
                Name = "根分组",
                Children =
                [
                    new PuloniaTask { Name = "路线一", TaskType = "pathing", Path = CreateRoute(name + "-A.json") },
                    new PuloniaTask
                    {
                        Name = "子分组",
                        TaskType = "group",
                        Children = [new PuloniaTask { Name = "路线二", TaskType = "pathing", Path = CreateRoute(name + "-B.json") }]
                    }
                ]
            },
            Triggers = [.. triggers]
        });

    /// <summary>在临时目录生成本测试独占的路线文件，不运行真实地图追踪。</summary>
    private string CreateRoute(string name)
    {
        var path = Path.Combine(_routes, name);
        File.WriteAllText(path, "{}");
        return path;
    }

    /// <summary>计划列表与详情：返回名称、用途、叶子任务数量与触发器；缺失计划抛出找不到，非法 ID 抛出无效请求。</summary>
    [Fact]
    public async Task Plans_ListsAndDescribes()
    {
        var schedule = new PuloniaTaskTrigger { Kind = PuloniaTaskTriggerKind.Schedule, Enabled = true, Cron = "0 4 * * *" };
        var hotkey = new PuloniaTaskTrigger { Kind = PuloniaTaskTriggerKind.Hotkey, Enabled = false, Hotkey = "Ctrl + Alt + F8" };
        var plan = await SavePlanAsync("每日计划", schedule, hotkey);

        // 1. 列表包含计划概要、叶子任务数量与两个触发器
        var listed = Assert.Single(await _capability.ListPlansAsync(CancellationToken.None));
        Assert.Equal((plan.Id, "每日计划", "计划说明", "General", 2),
            (listed.Id, listed.Name, listed.Description, listed.Purpose, listed.TaskCount));
        Assert.Equal(2, listed.Triggers.Count);
        var scheduleDto = listed.Triggers.Single(trigger => trigger.Id == schedule.Id);
        Assert.Equal(("Schedule", true, "0 4 * * *"), (scheduleDto.Kind, scheduleDto.Enabled, scheduleDto.Cron));
        Assert.Null(scheduleDto.Hotkey);
        var hotkeyDto = listed.Triggers.Single(trigger => trigger.Id == hotkey.Id);
        Assert.Equal(("Hotkey", false, "Ctrl + Alt + F8"), (hotkeyDto.Kind, hotkeyDto.Enabled, hotkeyDto.Hotkey));
        Assert.Null(hotkeyDto.Cron);

        // 2. 详情与列表一致
        var detail = await _capability.GetPlanAsync(plan.Id, CancellationToken.None);
        Assert.Equal((plan.Id, 2), (detail.Id, detail.TaskCount));

        // 3. 缺失计划与非法 ID
        await AssertErrorAsync(() => _capability.GetPlanAsync("missing", CancellationToken.None), BgiExternalErrorCodes.PlanNotFound);
        await AssertErrorAsync(() => _capability.GetPlanAsync("BAD ID", CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
    }

    /// <summary>运行预览：按计划逐项预测叶子任务，可限定子分组，无效起始任务、账户或计划被拒绝。</summary>
    [Fact]
    public async Task Preview_PredictsTasksAndValidatesRequests()
    {
        var plan = await SavePlanAsync();

        // 1. 不传请求时预测整个计划，按“我的账户”的完成记录；临时路线不在已知材料目录下，刷新规则未识别
        var preview = await _capability.PreviewAsync(plan.Id, null, CancellationToken.None);
        Assert.Equal((plan.Name, "我的账户", 2, 0, 2),
            (preview.PlanName, preview.AccountName, preview.ExecuteCount, preview.CooldownSkipCount, preview.UnmatchedCount));
        Assert.Equal(["路线一", "路线二"], preview.Items.Select(item => item.Name).ToArray());
        Assert.All(preview.Items, item => Assert.Equal(("pathing", "Execute"), (item.TaskType, item.Outcome)));

        // 2. 限定子分组时只执行其中的叶子任务，范围外的节点仍列出但标记为禁用
        var limited = await _capability.PreviewAsync(plan.Id,
            new BgiPlanPreviewRequest { TargetTaskId = plan.RootTask.Children[1].Id }, CancellationToken.None);
        Assert.Equal(1, limited.ExecuteCount);
        Assert.Equal([("路线一", "Disabled"), ("路线二", "Execute")],
            limited.Items.Select(item => (item.Name, item.Outcome)).ToArray());

        // 3. 无效起始任务、账户与缺失计划
        var badStart = await AssertErrorAsync(() => _capability.PreviewAsync(plan.Id,
            new BgiPlanPreviewRequest { StartTaskAddress = "plan/missing" }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("起始任务", badStart.Message);
        var badAccount = await AssertErrorAsync(() => _capability.PreviewAsync(plan.Id,
            new BgiPlanPreviewRequest { AccountId = "acc_missing" }, CancellationToken.None), BgiExternalErrorCodes.InvalidRequest);
        Assert.Contains("账户", badAccount.Message);
        await AssertErrorAsync(() => _capability.PreviewAsync("missing", null, CancellationToken.None), BgiExternalErrorCodes.PlanNotFound);
    }

    /// <summary>提交运行：等待结束返回成功状态与节点结果；超时返回进行中的状态且不取消运行；缺失计划或运行抛出找不到。</summary>
    [Fact]
    public async Task Run_WaitsAndReportsNodes()
    {
        var plan = await SavePlanAsync();

        // 1. 提交并等待结束
        var started = await _capability.RunAsync(plan.Id, null, CancellationToken.None);
        Assert.Equal((plan.Id, plan.Name), (started.PlanId, started.Name));
        var completed = await _capability.WaitForRunAsync(started.RunId, 30, CancellationToken.None);
        Assert.Equal(("Succeeded", false, plan.Name, "external"), (completed.State, completed.IsActive, completed.PlanName, completed.Source));
        Assert.Equal(["路线一", "路线二"], completed.Nodes.Select(node => node.TaskName).ToArray());
        Assert.All(completed.Nodes, node => Assert.Equal("Succeeded", node.Status));

        // 2. 执行中等待超时返回当前状态，释放后继续等待到结束
        var gate = new TaskCompletionSource();
        _environment.Executor.Gate = gate.Task;
        var running = await _capability.RunAsync(plan.Id, null, CancellationToken.None);
        var timedOut = await _capability.WaitForRunAsync(running.RunId, 1, CancellationToken.None);
        Assert.Equal(("Running", true), (timedOut.State, timedOut.IsActive));
        var waiting = _capability.WaitForRunAsync(running.RunId, 30, CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        gate.SetResult();
        Assert.Equal("Succeeded", (await waiting).State);

        // 3. 缺失计划与运行
        await AssertErrorAsync(() => _capability.RunAsync("missing", null, CancellationToken.None), BgiExternalErrorCodes.PlanNotFound);
        await AssertErrorAsync(() => _capability.GetRunAsync("missing", CancellationToken.None), BgiExternalErrorCodes.RunNotFound);
        await AssertErrorAsync(() => _capability.WaitForRunAsync("missing", 1, CancellationToken.None), BgiExternalErrorCodes.RunNotFound);
    }

    /// <summary>停止运行：请求取消后执行器退出，运行状态为已取消；缺失运行抛出找不到。</summary>
    [Fact]
    public async Task Run_StopsActiveRun()
    {
        var plan = await SavePlanAsync();
        var gate = new TaskCompletionSource();
        _environment.Executor.Gate = gate.Task;
        var started = await _capability.RunAsync(plan.Id, null, CancellationToken.None);

        // 1. 等待进入执行中后请求停止
        var running = await _capability.WaitForRunAsync(started.RunId, 1, CancellationToken.None);
        Assert.True(running.IsActive);
        await _capability.StopRunAsync(started.RunId, CancellationToken.None);

        // 2. 执行器退出后运行被标记为已取消
        gate.SetResult();
        var stopped = await _capability.WaitForRunAsync(started.RunId, 30, CancellationToken.None);
        Assert.Equal(("Cancelled", false), (stopped.State, stopped.IsActive));

        // 3. 缺失运行
        await AssertErrorAsync(() => _capability.StopRunAsync("missing", CancellationToken.None), BgiExternalErrorCodes.RunNotFound);
    }

    /// <summary>热键触发：已启用的热键提交运行并记录状态；定时触发器、停用触发器与不存在的计划或触发器被拒绝。</summary>
    [Fact]
    public async Task Hotkey_FiresEnabledHotkeyAndRejectsInvalidTriggers()
    {
        var hotkey = new PuloniaTaskTrigger { Kind = PuloniaTaskTriggerKind.Hotkey, Enabled = true, Hotkey = "Ctrl + Alt + F8" };
        var disabled = new PuloniaTaskTrigger { Kind = PuloniaTaskTriggerKind.Hotkey, Enabled = false, Hotkey = "Ctrl + Alt + F9" };
        var schedule = new PuloniaTaskTrigger { Kind = PuloniaTaskTriggerKind.Schedule, Enabled = true, Cron = "0 4 * * *" };
        var plan = await SavePlanAsync("热键计划", hotkey, disabled, schedule);

        // 1. 触发热键提交运行并完成
        var fired = await _capability.FireHotkeyAsync(plan.Id, hotkey.Id, CancellationToken.None);
        Assert.Equal((plan.Id, hotkey.Id, "Submitted"), (fired.PlanId, fired.TriggerId, fired.Outcome));
        Assert.NotNull(fired.RunId);
        var run = await _capability.WaitForRunAsync(fired.RunId!, 30, CancellationToken.None);
        Assert.Equal(("Succeeded", "hotkey", hotkey.Id), (run.State, run.Source, run.TriggerId));

        // 2. 触发器状态记录关联运行与结果
        var status = (await _capability.GetTriggerStatusesAsync(CancellationToken.None)).Single(item => item.TriggerId == hotkey.Id);
        Assert.Equal((plan.Id, "Submitted", fired.RunId, "Succeeded"),
            (status.PlanId, status.Outcome, status.RunId, status.RunStatus));

        // 3. 定时触发器、停用触发器、缺失触发器与缺失计划
        var scheduled = await AssertErrorAsync(() =>
            _capability.FireHotkeyAsync(plan.Id, schedule.Id, CancellationToken.None), BgiExternalErrorCodes.TriggerNotHotkey);
        Assert.Contains("定时触发器", scheduled.Message);
        var stopped = await AssertErrorAsync(() =>
            _capability.FireHotkeyAsync(plan.Id, disabled.Id, CancellationToken.None), BgiExternalErrorCodes.TriggerDisabled);
        Assert.Contains("已停用", stopped.Message);
        await AssertErrorAsync(() => _capability.FireHotkeyAsync(plan.Id, "trg_missing", CancellationToken.None),
            BgiExternalErrorCodes.TriggerNotFound);
        await AssertErrorAsync(() => _capability.FireHotkeyAsync("missing", hotkey.Id, CancellationToken.None),
            BgiExternalErrorCodes.PlanNotFound);
    }

    /// <summary>断言抛出指定错误码的外部访问业务错误。</summary>
    private static async Task<BgiExternalException> AssertErrorAsync(Func<Task> action, string code)
    {
        var exception = await Assert.ThrowsAsync<BgiExternalException>(action);
        Assert.Equal(code, exception.Code);
        return exception;
    }
}
