using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>从指定任务开始运行：之前的任务跳过并记录原因，之后的任务使用计划的当前内容。不启动应用或游戏。</summary>
public sealed class PuloniaTaskStartFromTaskTests : IDisposable
{
    /// <summary>本测试独占的临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>从叶子开始：之前的任务记为“起始任务之前”，它自己和之后的任务正常执行；未启用的任务仍记为未启用。</summary>
    [Fact]
    public async Task StartFromLeaf_SkipsEarlierTasks()
    {
        var first = Operation("第一步");
        var disabled = Operation("停用");
        disabled.IsEnabled = false;
        var second = Operation("第二步");
        var third = Operation("第三步");

        var (run, executed) = await RunAsync(CreatePlan(first, disabled, second, third), second.Id);

        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal(["第二步", "第三步"], executed);
        Assert.Equal([PuloniaTaskRunClassifier.BeforeStartReason, PuloniaTaskRunClassifier.DisabledReason, null, null],
            run.NodeResults.Select(result => result.ReasonCode));
        Assert.EndsWith("/" + second.Id, run.StartTaskAddress);
    }

    /// <summary>从分组开始即从它的第一个任务开始，之后的分组照常执行；起点在重复分组内时从第一轮的该任务开始，后续轮次完整执行。</summary>
    [Theory]
    [InlineData(false, new[] { "甲", "乙", "甲", "乙", "收尾" })]
    [InlineData(true, new[] { "乙", "甲", "乙", "收尾" })]
    public async Task StartInsideRepeatedGroup_BeginsAtFirstRound(bool fromSecondChild, string[] expected)
    {
        var second = Operation("乙");
        var group = new PuloniaTask { Name = "分组", TaskType = "group", RepeatCount = 2, Children = [Operation("甲"), second] };

        var (run, executed) = await RunAsync(CreatePlan(Operation("开头"), group, Operation("收尾")),
            fromSecondChild ? second.Id : group.Id);

        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal(expected, executed);
    }

    /// <summary>从历史节点地址重新开始使用计划的当前内容：之前失败的任务修改后，以新参数执行。</summary>
    [Fact]
    public async Task StartFromHistoryAddress_UsesCurrentPlan()
    {
        using var store = new PuloniaTaskStore(_directory);
        var executed = new List<string>();
        await using var service = CreateService(store, executed);
        var failing = Operation("失败的任务");
        failing.Parameters["fail"] = true;
        var plan = await store.SavePlanAsync(CreatePlan(Operation("第一步"), failing));
        var failed = await WaitAsync(service, new PuloniaTaskRequest { PlanId = plan.Id });
        Assert.Equal(PuloniaTaskRunStatus.Failed, failed.Status);

        plan.RootTask.Children[1].Parameters["fail"] = false;
        await store.SavePlanAsync(plan);
        var address = failed.NodeResults.Last().TaskAddress;
        var restarted = await WaitAsync(service, new PuloniaTaskRequest { PlanId = plan.Id, StartTaskAddress = address });

        Assert.Equal(PuloniaTaskRunStatus.Succeeded, restarted.Status);
        Assert.Equal(["第一步", "失败的任务", "失败的任务"], executed);
    }

    /// <summary>起始任务已从计划中删除，或所选分组没有任务时拒绝提交，不从头运行。</summary>
    [Fact]
    public async Task MissingStart_IsRejected()
    {
        using var store = new PuloniaTaskStore(_directory);
        var executed = new List<string>();
        await using var service = CreateService(store, executed);
        var empty = new PuloniaTask { Name = "空分组", TaskType = "group" };
        var plan = await store.SavePlanAsync(CreatePlan(Operation("第一步"), empty));

        foreach (var address in new[] { $"{plan.Id}/{plan.RootTask.Id}/tsk_removed", PuloniaTaskBuilder.FindTaskAddress(plan, empty.Id)! })
        {
            var error = await Assert.ThrowsAsync<PuloniaTaskValidationException>(() => service.EnqueueAsync(
                new PuloniaTaskRequest { PlanId = plan.Id, StartTaskAddress = address }));
            Assert.Contains("找不到起始任务", error.Message);
        }
        Assert.Null(PuloniaTaskBuilder.FindTaskAddress(plan, "tsk_removed"));
        Assert.Empty(executed);
    }

    /// <summary>保存计划并从指定节点开始运行，返回运行结果和实际执行的任务名称。</summary>
    private async Task<(PuloniaTaskRunView Run, IReadOnlyList<string> Executed)> RunAsync(PuloniaTaskPlan plan, string startTaskId)
    {
        using var store = new PuloniaTaskStore(_directory);
        var executed = new List<string>();
        await using var service = CreateService(store, executed);
        plan = await store.SavePlanAsync(plan);
        var run = await WaitAsync(service, new PuloniaTaskRequest
        {
            PlanId = plan.Id, StartTaskAddress = PuloniaTaskBuilder.FindTaskAddress(plan, startTaskId)
        });
        return (run, executed);
    }

    /// <summary>提交并等待运行结束，避免无限等待。</summary>
    private static async Task<PuloniaTaskRunView> WaitAsync(PuloniaTaskService service, PuloniaTaskRequest request)
        => await service.WaitForCompletionAsync(await service.EnqueueAsync(request)).WaitAsync(TimeSpan.FromSeconds(20));

    /// <summary>建立记录执行顺序的任务服务；参数 <c>fail</c> 为 true 时返回失败。</summary>
    private static PuloniaTaskService CreateService(PuloniaTaskStore store, List<string> executed)
    {
        var registry = new PuloniaTestTaskRegistry();
        registry.Register("test.record", (_, parameters, _) =>
        {
            executed.Add(parameters.Value<string>("label")!);
            return Task.FromResult(parameters.Value<bool?>("fail") == true
                ? PuloniaTaskOutcome.Failure("测试失败") : PuloniaTaskOutcome.Success("已执行"));
        });
        return new PuloniaTaskService(store, new PuloniaTaskBuilder(store), [new PuloniaTestTaskExecutor(registry)],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance));
    }

    /// <summary>建立按顺序执行给定任务的计划。</summary>
    private static PuloniaTaskPlan CreatePlan(params PuloniaTask[] tasks)
        => new() { Name = "从任务开始", RootTask = new PuloniaTask { Name = "根", Children = [.. tasks] } };

    /// <summary>建立把自己的名称记入执行顺序的任务。</summary>
    private static PuloniaTask Operation(string name) => new()
    {
        Name = name, TaskType = PuloniaTestTaskExecutor.TaskType,
        Parameters = new JObject { ["operation"] = "test.record", ["label"] = name }
    };

    /// <summary>只清理本测试的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
