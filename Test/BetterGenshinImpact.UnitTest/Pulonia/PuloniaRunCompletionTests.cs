using System.Collections.Concurrent;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>计划的“完成后”设置：何时通知、何时执行关闭操作，以及设置的保存与编辑。不发送通知，不关闭游戏或电脑。</summary>
public sealed class PuloniaRunCompletionTests : IDisposable
{
    /// <summary>本测试独占的临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>成功或有任务失败时都发送开始、结束通知，并在归档之后执行操作；用途决定通知类型。</summary>
    [Theory]
    [InlineData(false, PuloniaTaskPlanPurpose.OneDragon)]
    [InlineData(true, PuloniaTaskPlanPurpose.General)]
    public async Task FinishedRun_NotifiesThenRunsAction(bool fail, PuloniaTaskPlanPurpose purpose)
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using var service = CreateService(store, completion);
        var plan = CreatePlan("甲", PuloniaCompletionAction.CloseGame, fail);
        plan.Purpose = purpose;
        plan = await store.SavePlanAsync(plan);

        await RunAsync(service, plan);
        await completion.ActionRun.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal([$"开始 甲 {purpose}", $"结束 甲 {purpose} {!fail}", "操作 CloseGame"], completion.Events);
    }

    /// <summary>没有设置“完成后”的计划不通知也不执行操作。</summary>
    [Fact]
    public async Task DefaultPlan_DoesNothing()
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using (var service = CreateService(store, completion))
        {
            var plan = CreatePlan("甲", PuloniaCompletionAction.None);
            plan.Completion = new PuloniaPlanCompletion();
            await RunAsync(service, await store.SavePlanAsync(plan));
        }
        Assert.Empty(completion.Events);
    }

    /// <summary>手动停止不发送结束通知，也不执行操作，之前登记的操作一并取消。</summary>
    [Fact]
    public async Task StoppedRun_SkipsAction()
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using (var service = CreateService(store, completion))
        {
            // 第一个运行结束后登记操作，第二个运行已在排队，操作要等它结束
            var first = await store.SavePlanAsync(CreatePlan("甲", PuloniaCompletionAction.Shutdown, wait: true));
            var second = await store.SavePlanAsync(CreatePlan("乙", PuloniaCompletionAction.None, wait: true));
            var firstId = await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = first.Id });
            var secondId = await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = second.Id });
            completion.Gate("甲").SetResult();
            await service.WaitForCompletionAsync(firstId).WaitAsync(TimeSpan.FromSeconds(15));
            await completion.Entered("乙").Task.WaitAsync(TimeSpan.FromSeconds(15));
            await service.CancelAsync(secondId).WaitAsync(TimeSpan.FromSeconds(15));
            await service.WaitForCompletionAsync(secondId).WaitAsync(TimeSpan.FromSeconds(15));
            await Task.Delay(300);
        }
        Assert.DoesNotContain(completion.Events, item => item.StartsWith("操作"));
        Assert.DoesNotContain(completion.Events, item => item.StartsWith("结束 乙"));
    }

    /// <summary>后面还有排队的运行时先执行它们，全部结束后只执行一次操作。</summary>
    [Fact]
    public async Task QueuedRuns_DelayAction()
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using var service = CreateService(store, completion);
        var first = await store.SavePlanAsync(CreatePlan("甲", PuloniaCompletionAction.CloseGameAndApp, wait: true));
        var second = await store.SavePlanAsync(CreatePlan("乙", PuloniaCompletionAction.None));
        await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = first.Id });
        await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = second.Id });
        completion.Gate("甲").SetResult();
        await completion.ActionRun.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(["开始 甲 General", "结束 甲 General True", "开始 乙 General", "结束 乙 General True", "操作 CloseGameAndApp"],
            completion.Events);
    }

    /// <summary>
    /// 桌面分身中还有运行时，包含“关闭桌面分身”的操作等它结束；只关闭游戏时不等待。
    /// </summary>
    [Theory]
    [InlineData(PuloniaCompletionAction.CloseChildSession, true)]
    [InlineData(PuloniaCompletionAction.CloseGame | PuloniaCompletionAction.CloseChildSession, true)]
    [InlineData(PuloniaCompletionAction.CloseGame, false)]
    public async Task CloseChildSession_WaitsForItsRuns(PuloniaCompletionAction action, bool isWaiting)
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using var service = CreateService(store, completion);
        // 另一个任务服务扮演桌面分身：持有在线标记，并停在一个未放行的任务上
        using var childStore = new PuloniaTaskStore(_directory);
        var childCompletion = new FakeCompletion();
        await using var childService = CreateService(childStore, childCompletion, PuloniaInstanceKey.ChildSession);
        using var presence = childStore.TryAcquireInstancePresence(new PuloniaLockOwner { InstanceKey = PuloniaInstanceKey.ChildSession });
        var childPlan = await store.SavePlanAsync(CreatePlan("分身", PuloniaCompletionAction.None, wait: true));
        var childRunId = await childService.EnqueueAsync(new PuloniaTaskRequest { PlanId = childPlan.Id });
        await childCompletion.Entered("分身").Task.WaitAsync(TimeSpan.FromSeconds(15));

        await RunAsync(service, await store.SavePlanAsync(CreatePlan("甲", action)));
        await Task.Delay(500);
        Assert.Equal(!isWaiting, completion.ActionRun.Task.IsCompleted);

        childCompletion.Gate("分身").SetResult();
        await childService.WaitForCompletionAsync(childRunId).WaitAsync(TimeSpan.FromSeconds(15));
        await completion.ActionRun.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal($"操作 {action}", completion.Events[^1]);
    }

    /// <summary>只运行计划中的某个任务时不通知也不执行；从中间任务开始的运行照常执行。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialRun_OnlyStartFromTaskCompletes(bool isTargetOnly)
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using var service = CreateService(store, completion);
        var plan = await store.SavePlanAsync(CreatePlan("甲", PuloniaCompletionAction.CloseGame));
        var taskId = plan.RootTask.Children[0].Id;
        var request = isTargetOnly
            ? new PuloniaTaskRequest { PlanId = plan.Id, TargetTaskId = taskId }
            : new PuloniaTaskRequest { PlanId = plan.Id, StartTaskAddress = PuloniaTaskBuilder.FindTaskAddress(plan, taskId) };
        await service.WaitForCompletionAsync(await service.EnqueueAsync(request)).WaitAsync(TimeSpan.FromSeconds(15));

        if (isTargetOnly)
        {
            await Task.Delay(300);
            Assert.Empty(completion.Events);
            return;
        }
        await completion.ActionRun.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("操作 CloseGame", completion.Events[^1]);
    }

    /// <summary>被其他计划引用时，被引用计划的“完成后”不执行。</summary>
    [Fact]
    public async Task ReferencedPlan_CompletionIsIgnored()
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using (var service = CreateService(store, completion))
        {
            var inner = await store.SavePlanAsync(CreatePlan("内层", PuloniaCompletionAction.Shutdown));
            var outer = new PuloniaTaskPlan
            {
                Name = "外层",
                RootTask = new PuloniaTask
                {
                    Name = "根",
                    Children = [new PuloniaTask { Name = "引用", TaskType = "group", Source = new PuloniaTaskSource { Kind = "plan", PlanId = inner.Id } }]
                }
            };
            await RunAsync(service, await store.SavePlanAsync(outer));
            await Task.Delay(300);
        }
        Assert.Empty(completion.Events);
    }

    /// <summary>默认值不写入计划文件；有设置时用易读的名称保存并能读回，旧文件缺少该字段时按默认读取。</summary>
    [Fact]
    public void Completion_JsonRoundTrips()
    {
        var plan = CreatePlan("甲", PuloniaCompletionAction.CloseGameAndApp);
        var json = JObject.Parse(PuloniaTaskJson.Write(plan));
        Assert.Equal("close_game_and_app", json["completion"]!.Value<string>("action"));
        Assert.Equal(plan.Completion, PuloniaTaskJson.Read<PuloniaTaskPlan>(json.ToString()).Completion);

        // 多选的操作以逗号分隔保存
        plan.Completion = plan.Completion with { Action = PuloniaCompletionAction.CloseChildSession | PuloniaCompletionAction.Shutdown };
        Assert.Equal("shutdown, close_child_session", JObject.Parse(PuloniaTaskJson.Write(plan))["completion"]!.Value<string>("action"));
        Assert.Equal(plan.Completion, PuloniaTaskJson.Read<PuloniaTaskPlan>(PuloniaTaskJson.Write(plan)).Completion);

        json.Remove("completion");
        var old = PuloniaTaskJson.Read<PuloniaTaskPlan>(json.ToString());
        Assert.Equal(new PuloniaPlanCompletion(), old.Completion);
        Assert.DoesNotContain("\"completion\"", PuloniaTaskJson.Write(old));
    }

    /// <summary>界面修改写入计划并可撤销；切换计划和撤销后，选中项与摘要随之更新，不产生多余的撤销记录。</summary>
    [Fact]
    public void ViewModel_EditsAndUndoes()
    {
        var document = new PuloniaTaskPlanDocumentViewModel(CreatePlan("甲", PuloniaCompletionAction.None), [], new PuloniaTaskClipboardService(), isNew: false);
        var other = new PuloniaTaskPlanDocumentViewModel(CreatePlan("乙", PuloniaCompletionAction.Shutdown), [], new PuloniaTaskClipboardService(), isNew: false);
        var viewModel = new PuloniaPlanCompletionViewModel();
        Assert.Equal("不做其他操作", viewModel.Summary);

        viewModel.SetDocument(document);
        Assert.Equal("发送通知", viewModel.Summary);
        Assert.False(document.UndoCommand.CanExecute(null));
        viewModel.Actions.Single(option => option.Action == PuloniaCompletionAction.CloseGame).IsSelected = true;
        viewModel.Actions.Single(option => option.Action == PuloniaCompletionAction.CloseChildSession).IsSelected = true;
        Assert.Equal(PuloniaCompletionAction.CloseGame | PuloniaCompletionAction.CloseChildSession, document.Plan.Completion.Action);
        Assert.Equal("发送通知、关闭游戏、关闭桌面分身", viewModel.Summary);
        viewModel.Actions.Single(option => option.Action == PuloniaCompletionAction.CloseChildSession).IsSelected = false;
        viewModel.CheckRewards = true;
        Assert.Equal(new PuloniaPlanCompletion { Action = PuloniaCompletionAction.CloseGame, CheckRewards = true, Notify = true }, document.Plan.Completion);
        Assert.Equal("检查每日奖励、发送通知、关闭游戏", viewModel.Summary);

        document.UndoCommand.Execute(null);
        Assert.False(viewModel.CheckRewards);
        document.UndoCommand.Execute(null);
        Assert.Equal([PuloniaCompletionAction.CloseGame, PuloniaCompletionAction.CloseChildSession],
            viewModel.Actions.Where(option => option.IsSelected).Select(option => option.Action));
        document.UndoCommand.Execute(null);
        document.UndoCommand.Execute(null);
        Assert.DoesNotContain(viewModel.Actions, option => option.IsSelected);
        Assert.False(document.UndoCommand.CanExecute(null));

        viewModel.SetDocument(other);
        Assert.Equal(PuloniaCompletionAction.Shutdown, viewModel.Actions.Single(option => option.IsSelected).Action);
        Assert.True(viewModel.HasActionHint);
        Assert.Equal(PuloniaCompletionAction.None, document.Plan.Completion.Action);
        Assert.False(other.UndoCommand.CanExecute(null));
    }

    /// <summary>提交并等待运行结束。</summary>
    private static async Task RunAsync(PuloniaTaskService service, PuloniaTaskPlan plan)
        => await service.WaitForCompletionAsync(await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id }))
            .WaitAsync(TimeSpan.FromSeconds(15));

    /// <summary>建立任务服务；参数 <c>wait</c> 为 true 的任务等待放行，<c>fail</c> 为 true 的任务返回失败。</summary>
    private static PuloniaTaskService CreateService(PuloniaTaskStore store, FakeCompletion completion,
        string instanceKey = PuloniaInstanceKey.Primary)
    {
        var registry = new PuloniaTestTaskRegistry();
        registry.Register("test.completion", async (_, parameters, ct) =>
        {
            var label = parameters.Value<string>("label")!;
            completion.Entered(label).TrySetResult();
            if (parameters.Value<bool>("wait")) await completion.Gate(label).Task.WaitAsync(ct);
            return parameters.Value<bool>("fail") ? PuloniaTaskOutcome.Failure("测试失败") : PuloniaTaskOutcome.Success("已执行");
        });
        return new PuloniaTaskService(store, new PuloniaTaskBuilder(store), [new PuloniaTestTaskExecutor(registry)],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance),
            accountService: new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(instanceKey)), completion: completion)
        {
            CompletionRetryInterval = TimeSpan.FromMilliseconds(200)
        };
    }

    /// <summary>建立只有一个任务、开启通知的计划。</summary>
    private static PuloniaTaskPlan CreatePlan(string name, PuloniaCompletionAction action, bool fail = false, bool wait = false) => new()
    {
        Name = name,
        Completion = new PuloniaPlanCompletion { Action = action, Notify = true },
        RootTask = new PuloniaTask
        {
            Name = "根",
            Children =
            [
                new PuloniaTask
                {
                    Name = "任务", TaskType = PuloniaTestTaskExecutor.TaskType,
                    Parameters = new JObject { ["operation"] = "test.completion", ["label"] = name, ["fail"] = fail, ["wait"] = wait }
                }
            ]
        }
    };

    /// <summary>只清理本测试的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    /// <summary>只记录调用的“完成后”能力。</summary>
    private sealed class FakeCompletion : IPuloniaRunCompletion
    {
        /// <summary>按任务标签保存的放行信号与进入信号。</summary>
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _signals = new();

        /// <summary>按发生顺序记录的调用。</summary>
        public List<string> Events { get; } = [];

        /// <summary>执行操作后完成。</summary>
        public TaskCompletionSource ActionRun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>放行指定任务的信号。</summary>
        public TaskCompletionSource Gate(string label) => Signal("放行" + label);

        /// <summary>指定任务开始执行的信号。</summary>
        public TaskCompletionSource Entered(string label) => Signal("进入" + label);

        /// <summary>取得或建立信号。</summary>
        private TaskCompletionSource Signal(string key)
            => _signals.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        /// <inheritdoc />
        public void NotifyStarted(string planName, PuloniaTaskPlanPurpose purpose) => Events.Add($"开始 {planName} {purpose}");

        /// <inheritdoc />
        public Task NotifyFinishedAsync(string planName, PuloniaTaskPlanPurpose purpose, bool isSuccess, string summary)
        {
            Events.Add($"结束 {planName} {purpose} {isSuccess}");
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task CheckRewardsAsync(GameRuntime runtime, CancellationToken ct) => Task.CompletedTask;

        /// <inheritdoc />
        public Task RunActionAsync(PuloniaCompletionAction action)
        {
            Events.Add($"操作 {action}");
            ActionRun.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
