using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>计划“完成后”设置中属于单次运行的部分：何时通知，以及设置的保存。关闭游戏和电脑由运行调度负责，见 AccountRunSchedulerTests。</summary>
public sealed class PuloniaRunCompletionTests : IDisposable
{
    /// <summary>本测试独占的临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>成功或有任务失败时都发送开始、结束通知，用途决定通知类型；有多个账号时带上账号名。</summary>
    [Theory]
    [InlineData(false, PuloniaTaskPlanPurpose.OneDragon, 1, "甲")]
    [InlineData(true, PuloniaTaskPlanPurpose.General, 2, "小号：甲")]
    public async Task FinishedRun_Notifies(bool fail, PuloniaTaskPlanPurpose purpose, int accounts, string name)
    {
        using var store = new PuloniaTaskStore(_directory);
        var settings = await store.LoadAccountSettingsAsync();
        settings.Accounts[0].Uid = "100000001";
        for (var index = 1; index < accounts; index++)
        {
            settings.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "小号", Uid = "100000002" });
        }

        settings = await store.SaveAccountSettingsAsync(settings);
        var completion = new FakeCompletion();
        await using (var service = CreateService(store, completion))
        {
            var plan = CreatePlan("甲", PuloniaCompletionAction.CloseGame, fail);
            plan.Purpose = purpose;
            await RunAsync(service, await store.SavePlanAsync(plan), settings.Accounts[^1].Id);
        }

        Assert.Equal([$"开始 {name} {purpose}", $"结束 {name} {purpose} {!fail}"], completion.Events);
    }

    /// <summary>没有开启通知的计划，以及只运行计划中某个任务时，都不通知。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutNotification_DoesNothing(bool isTargetOnly)
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using (var service = CreateService(store, completion))
        {
            var plan = CreatePlan("甲", PuloniaCompletionAction.None);
            plan.Completion = isTargetOnly ? plan.Completion : new PuloniaPlanCompletion();
            plan = await store.SavePlanAsync(plan);
            await service.WaitForCompletionAsync(await service.EnqueueAsync(new PuloniaTaskRequest
                { PlanId = plan.Id, TargetTaskId = isTargetOnly ? plan.RootTask.Children[0].Id : null })).WaitAsync(TimeSpan.FromSeconds(15));
        }

        Assert.Empty(completion.Events);
    }

    /// <summary>手动停止不发送结束通知。</summary>
    [Fact]
    public async Task StoppedRun_SkipsFinishedNotification()
    {
        using var store = new PuloniaTaskStore(_directory);
        var completion = new FakeCompletion();
        await using (var service = CreateService(store, completion))
        {
            var plan = await store.SavePlanAsync(CreatePlan("甲", PuloniaCompletionAction.Shutdown, wait: true));
            var id = await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id });
            await completion.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await service.CancelAsync(id).WaitAsync(TimeSpan.FromSeconds(15));
        }

        Assert.Equal(["开始 甲 General"], completion.Events);
    }

    /// <summary>被其他计划引用时，被引用计划的“完成后”不生效。</summary>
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

        // 多选的操作以逗号分隔保存；旧计划里的“关闭桌面分身”并入“关闭游戏”
        json["completion"]!["action"] = "shutdown, close_child_session";
        var merged = PuloniaTaskJson.Read<PuloniaTaskPlan>(json.ToString());
        Assert.Equal(PuloniaCompletionAction.CloseGame | PuloniaCompletionAction.Shutdown, merged.Completion.Action);
        Assert.Equal("close_game, shutdown", JObject.Parse(PuloniaTaskJson.Write(merged))["completion"]!.Value<string>("action"));

        json.Remove("completion");
        var old = PuloniaTaskJson.Read<PuloniaTaskPlan>(json.ToString());
        Assert.Equal(new PuloniaPlanCompletion(), old.Completion);
        Assert.DoesNotContain("\"completion\"", PuloniaTaskJson.Write(old));
    }

    /// <summary>提交并等待运行结束。</summary>
    private static async Task RunAsync(PuloniaTaskService service, PuloniaTaskPlan plan, string? accountId = null)
        => await service.WaitForCompletionAsync(await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id },
            new PuloniaRunContext { AccountId = accountId })).WaitAsync(TimeSpan.FromSeconds(15));

    /// <summary>建立任务服务；参数 <c>wait</c> 为 true 的任务一直等到被停止，<c>fail</c> 为 true 的任务返回失败。</summary>
    private static PuloniaTaskService CreateService(PuloniaTaskStore store, FakeCompletion completion)
    {
        var registry = new PuloniaTestTaskRegistry();
        registry.Register("test.completion", async (_, parameters, ct) =>
        {
            completion.Entered.TrySetResult();
            if (parameters.Value<bool>("wait")) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return parameters.Value<bool>("fail") ? PuloniaTaskOutcome.Failure("测试失败") : PuloniaTaskOutcome.Success("已执行");
        });
        return new PuloniaTaskService(store, new PuloniaTaskBuilder(store), [new PuloniaTestTaskExecutor(registry)],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance),
            accountService: new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary)), completion: completion);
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
                    Parameters = new JObject { ["operation"] = "test.completion", ["fail"] = fail, ["wait"] = wait }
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
        /// <summary>按发生顺序记录的调用。</summary>
        public List<string> Events { get; } = [];

        /// <summary>任务开始执行。</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public void NotifyStarted(string planName, PuloniaTaskPlanPurpose purpose) => Events.Add($"开始 {planName} {purpose}");

        /// <inheritdoc />
        public Task NotifyFinishedAsync(string planName, PuloniaTaskPlanPurpose purpose, bool isSuccess, string summary)
        {
            Events.Add($"结束 {planName} {purpose} {isSuccess}");
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void NotifyAttention(string message) => Events.Add("处理 " + message);

        /// <inheritdoc />
        public Task CheckRewardsAsync(GameRuntime runtime, CancellationToken ct) => Task.CompletedTask;
    }
}
