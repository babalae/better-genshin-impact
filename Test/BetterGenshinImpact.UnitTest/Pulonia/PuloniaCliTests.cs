using System.Text;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>使用真实队列、归档和 Windows 事件验证命令行控制，不启动应用或游戏。</summary>
public sealed class PuloniaCliTests : IDisposable
{
    /// <summary>每个用例独占的存储。</summary>
    private readonly PuloniaTaskStore _store = new(Directory.CreateTempSubdirectory("bgi-cli-").FullName);

    /// <summary>带空格的结果路径。</summary>
    private string ResultPath => Path.Combine(_store.RootDirectory, "run result.json");

    /// <summary>按真实入口提供程序名。</summary>
    private static CommandLineOptions Parse(params string[] args) => CommandLineOptions.Parse(["BetterGI.exe", .. args]);

    /// <summary>不带开关时维持原有提交路径，单独指定任意开关均可用。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("--exit-on-complete")]
    [InlineData("--result result.json")]
    [InlineData("--cancel-event Local\\test")]
    [InlineData("--no-forward")]
    [InlineData("--no-power-action")]
    public void Parse_RunOptionsAreIndependent(string flags)
    {
        var options = Parse(["--pulonia-run", "plan_1", .. flags.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        Assert.Equal(CommandLineAction.PuloniaRun, options.Action);
        Assert.Equal("plan_1", options.PuloniaPlanId);
        Assert.True(options.ShouldDeferGameStart);
        Assert.Equal(flags != "", options.IsManagedPuloniaRun);
        Assert.Equal(flags == "--exit-on-complete", options.ExitOnComplete);
        Assert.Equal(flags.StartsWith("--result") ? "result.json" : null, options.ResultPath);
        Assert.Equal(flags.StartsWith("--cancel-event") ? @"Local\test" : null, options.CancelEventName);
        Assert.Equal(flags == "--no-forward", options.NoForward);
        Assert.Equal(flags is "--no-forward" or "--exit-on-complete", options.RequiresExclusiveInstance);
        Assert.Equal(flags == "--no-power-action", options.NoPowerAction);
    }

    /// <summary>拒绝缺值、重复、未知、混用参数与非法 ID。</summary>
    [Theory]
    [InlineData("--pulonia-run")]
    [InlineData("--pulonia-run id extra")]
    [InlineData("--pulonia-run id --unknown")]
    [InlineData("--unknown --pulonia-run id")]
    [InlineData("--pulonia-run id --result")]
    [InlineData("--pulonia-run id --cancel-event --no-forward")]
    [InlineData("--pulonia-run id --no-forward --NO-FORWARD")]
    [InlineData("--pulonia-run id --json")]
    [InlineData("--pulonia-run id --instance --exit-on-complete")]
    [InlineData("--pulonia-run id --instance-name --no-power-action")]
    [InlineData("--pulonia-run id --restart-from-pid --no-forward")]
    [InlineData("--instance unknown --pulonia-run id")]
    [InlineData("--instance primary --pulonia-run id --INSTANCE childsession")]
    [InlineData("--instance-name first --pulonia-run id --instance-name second")]
    [InlineData("--pulonia-run id --instance")]
    [InlineData("--instance-name --pulonia-plans --json")]
    [InlineData("--pulonia-plans --json --instance-name")]
    [InlineData("--pulonia-plans --json --restart-from-pid")]
    [InlineData("--pulonia-plans --json --restart-from-pid 0")]
    [InlineData("--pulonia-run id --restart-from-pid invalid")]
    [InlineData("--pulonia-plans --json --out")]
    [InlineData("--pulonia-plans")]
    [InlineData("--pulonia-plans --json --exit-on-complete")]
    [InlineData("--pulonia-plans --json --pulonia-run id")]
    [InlineData("--exit-on-complete")]
    public void Parse_RejectsInvalidArguments(string args)
        => Assert.Throws<ArgumentException>(() => Parse(args.Split(' ')));

    /// <summary>显式客户端不能绕过独占检查，验证时不创建实例管道。</summary>
    [Theory]
    [InlineData("--exit-on-complete")]
    [InlineData("--no-forward")]
    public void ExplicitClient_RejectsExclusiveRun(string flag)
    {
        var options = Parse("--instance", "childsession", "--pulonia-run", "plan", flag);
        Assert.Throws<ArgumentException>(() => InstanceBootstrap.ValidateInstanceOptions(options));
    }

    /// <summary>显式 primary 仍是主实例，可以独占启动。</summary>
    [Fact]
    public void ExplicitPrimary_AllowsExclusiveRun()
    {
        var options = Parse("--instance", "primary", "--pulonia-run", "plan", "--exit-on-complete");
        Assert.Equal(BetterGiInstanceType.Primary, options.InstanceType);
        InstanceBootstrap.ValidateInstanceOptions(options);
    }

    /// <summary>新增开关不允许将计划 ID 替换成文件路径。</summary>
    [Fact]
    public void Parse_RejectsPlanPath()
    {
        string[] args = ["BetterGI.exe", "--pulonia-run", "../plan", "--no-forward", "--result", ResultPath];
        var error = Assert.Throws<PuloniaTaskValidationException>(() => CommandLineOptions.Parse(args));
        Assert.Equal(1, PuloniaCliRunner.ReportInvalidArguments(args, error));
        Assert.Equal("failed", ReadResult().Value<string>("status"));
    }

    /// <summary>只列举公开元数据，遵循已保存的手动排序与修订号。</summary>
    [Fact]
    public async Task Plans_ListsOnlyMetadataInStoreOrder()
    {
        var stdout = Parse("--pulonia-plans", "--json");
        Assert.Equal(CommandLineAction.PuloniaPlans, stdout.Action);
        Assert.Null(stdout.OutputPath);
        var options = Parse("--pulonia-plans", "--out", ResultPath, "--json");
        await _store.SavePlanAsync(new PuloniaTaskPlan { Id = "a", Name = "甲" });
        var plan = await _store.SavePlanAsync(new PuloniaTaskPlan { Id = "b", Name = "乙" });
        await _store.SavePlanAsync(plan);
        await _store.SavePlanOrderAsync(["b", "a"]);
        await PuloniaCliRunner.WritePlansAsync(_store, options.OutputPath);
        var actual = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(ResultPath));
        Assert.True(JToken.DeepEquals(JObject.Parse("""
            {"plans":[{"id":"b","name":"乙","revision":2},{"id":"a","name":"甲","revision":1}]}
            """), JObject.Parse(actual)));
    }

    /// <summary>用同一节点重试两次，摘要只统计终态，并核对历史中的 ID 和错误。</summary>
    [Theory]
    [InlineData("completed", 0)]
    [InlineData("skipped", 0)]
    [InlineData("failed", 1)]
    public async Task Run_ReportsArchivedOutcome(string outcome, int code)
    {
        await SavePlanAsync(retries: 1);
        await using var service = CreateService((context, _, _) => Task.FromResult(outcome switch
        {
            "skipped" => new PuloniaTaskOutcome(PuloniaTaskOutcomeKind.Skipped, "无需执行"),
            "completed" when context.Attempt == 2 => PuloniaTaskOutcome.Success("成功"),
            _ => PuloniaTaskOutcome.Failure("执行失败")
        }));
        var options = Parse("--no-forward", "--pulonia-run", "plan", "--result", ResultPath, "--exit-on-complete");
        Assert.True(options.NoForward);
        Assert.Equal(code, await RunAsync(service, options));
        var result = ReadResult();
        var record = Assert.Single(await _store.ListHistoryAsync());
        Assert.Equal("cli", record.Request.Source);
        Assert.Equal("plan", result.Value<string>("planId"));
        Assert.Equal(record.RunId, result.Value<string>("runId"));
        Assert.Equal(_store.GetHistoryPath("plan", record.RunId),
            Path.GetFullPath(result.Value<string>("historyPath")!, Global.StartUpPath));
        Assert.Equal(code == 0 ? "completed" : "failed", result.Value<string>("status"));
        Assert.Equal(code == 0 ? null : record.NodeResults.Last().TaskAddress, result.Value<string>("failedNodeId"));
        Assert.Equal(code == 0 ? null : record.Message, result.Value<string>("error"));
        var summary = result["nodeSummary"]!;
        Assert.Equal(1, summary.Value<int>("total"));
        Assert.Equal(1, summary.Value<int>(outcome == "completed" ? "succeeded" : outcome));
        Assert.Equal(code, summary.Value<int>("failed"));
    }

    /// <summary>找不到计划或命名事件时不执行节点，失败文件可替换旧结果。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_ReportsSubmissionFailure(bool missingEvent)
    {
        await SavePlanAsync();
        await using var service = CreateService((_, _, _) => throw new InvalidOperationException());
        File.WriteAllText(ResultPath, "old");
        var options = missingEvent
            ? Parse("--pulonia-run", "plan", "--cancel-event", Guid.NewGuid().ToString(), "--result", ResultPath)
            : Parse("--pulonia-run", "missing", "--result", ResultPath);
        Assert.Equal(1, await RunAsync(service, options));
        var result = ReadResult();
        Assert.Equal("failed", result.Value<string>("status"));
        Assert.NotEmpty(result.Value<string>("error")!);
        Assert.Equal(JTokenType.Null, result["runId"]!.Type);
        Assert.Empty(await service.ListRunsAsync());
    }

    /// <summary>预置事件不得入队，运行中发出事件只取消本次运行，随后排队的请求正常结束。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelEvent_OnlyStopsSubmittedRun(bool signaled)
    {
        var name = $@"Local\bgi-cli-{Guid.NewGuid():N}";
        using var cancel = new EventWaitHandle(signaled, EventResetMode.AutoReset, name);
        await SavePlanAsync();
        var entered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var powerFlags = new List<bool>();
        await using var service = CreateService(async (context, _, ct) =>
        {
            powerFlags.Add(SystemControl.PowerActionsSuppressed);
            if (entered.TrySetResult(context.RunId))
                await Task.Delay(Timeout.Infinite, ct);
            return PuloniaTaskOutcome.Success("完成");
        });
        var run = RunAsync(service, Parse("--result", ResultPath, "--pulonia-run", "plan",
            "--no-power-action", "--cancel-event", name, "--exit-on-complete"));
        if (signaled)
        {
            Assert.Equal(130, await run);
            Assert.Empty(await service.ListRunsAsync());
            Assert.False(entered.Task.IsCompleted);
            Assert.Equal(JTokenType.Null, ReadResult()["runId"]!.Type);
        }
        else
        {
            var id = await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var other = await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = "plan" });
            // 执行器开始与初始快照发布是并行的，等快照可见后再发出取消信号。
            while (!File.Exists(ResultPath) && !run.IsCompleted) await Task.Delay(10);
            var initial = ReadResult();
            Assert.Equal(id, initial.Value<string>("runId"));
            Assert.Contains(initial.Value<string>("status"), new[] { "queued", "running" });
            cancel.Set();
            Assert.Equal(130, await run);
            Assert.Equal(id, ReadResult().Value<string>("runId"));
            Assert.Equal(1, ReadResult()["nodeSummary"]!.Value<int>("cancelled"));
            var next = await service.WaitForCompletionAsync(other).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(PuloniaTaskRunStatus.Succeeded, next.Status);
            Assert.Equal(new[] { true, false }, powerFlags);
        }
        Assert.Equal("cancelled", ReadResult().Value<string>("status"));
    }

    /// <summary>执行器的取消回调抛错后，仍须等待执行器退出并按原运行 ID 写入归档结果。</summary>
    [Fact]
    public async Task CancelEvent_ThrowingCallbackStillWaitsForCompletion()
    {
        await SavePlanAsync();
        var name = $@"Local\bgi-cli-{Guid.NewGuid():N}";
        using var cancel = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        var entered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = CreateService(async (context, _, ct) =>
        {
            using var registration = ct.Register(() =>
            {
                cancelling.TrySetResult();
                throw new InvalidOperationException("模拟取消回调失败");
            });
            entered.SetResult(context.RunId);
            await release.Task;
            ct.ThrowIfCancellationRequested();
            return PuloniaTaskOutcome.Success("完成");
        });

        var run = RunAsync(service, Parse("--pulonia-run", "plan", "--cancel-event", name, "--result", ResultPath,
            "--exit-on-complete"));
        string id;
        try
        {
            id = await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            cancel.Set();
            await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(run.IsCompleted);
        }
        finally { release.TrySetResult(); }

        Assert.Equal(130, await run);
        var result = ReadResult();
        Assert.Equal(id, result.Value<string>("runId"));
        Assert.Equal("cancelled", result.Value<string>("status"));
        Assert.Equal(id, Assert.Single(await _store.ListHistoryAsync()).RunId);
    }

    /// <summary>目标仍在排队时，取消事件不得停止正在执行的另一次运行。</summary>
    [Fact]
    public async Task CancelEvent_QueuedRunDoesNotStopCurrentRun()
    {
        await SavePlanAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = CreateService(async (_, _, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return PuloniaTaskOutcome.Success("完成");
        });
        var active = await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = "plan" });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var queued = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.RunChanged += (_, e) => queued.TrySetResult(e.RunId);
        var name = $@"Local\bgi-cli-{Guid.NewGuid():N}";
        using var cancel = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var run = RunAsync(service, Parse("--pulonia-run", "plan", "--cancel-event", name, "--result", ResultPath));
        var target = await queued.Task.WaitAsync(TimeSpan.FromSeconds(15));
        cancel.Set();
        Assert.Equal(130, await run);
        Assert.Equal(target, ReadResult().Value<string>("runId"));
        Assert.Equal(PuloniaTaskRunStatus.Running, (await service.GetRunAsync(active)).Status);
        release.SetResult();
        var completed = await service.WaitForCompletionAsync(active).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, completed.Status);
    }

    /// <summary>单个纯计算节点的测试计划。</summary>
    private Task<PuloniaTaskPlan> SavePlanAsync(int retries = 0) => _store.SavePlanAsync(new PuloniaTaskPlan
    {
        Id = "plan",
        RootTask = new PuloniaTask
        {
            Name = "根",
            Children = [new PuloniaTask
            {
                Name = "执行", TaskType = PuloniaTestTaskExecutor.TaskType,
                Parameters = new JObject { ["operation"] = "test.cli" },
                Policy = new PuloniaTaskPolicy { MaxRetries = retries }
            }]
        }
    });

    /// <summary>复用现有测试执行器，运行与归档走生产服务。</summary>
    private PuloniaTaskService CreateService(PuloniaTestTaskHandler handler)
    {
        var registry = new PuloniaTestTaskRegistry();
        registry.Register("test.cli", handler);
        return new PuloniaTaskService(_store, new PuloniaTaskBuilder(_store), [new PuloniaTestTaskExecutor(registry)],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance));
    }

    /// <summary>限定测试等待时间，取消信号漏送时测试可正常结束。</summary>
    private Task<int> RunAsync(IPuloniaTaskService service, CommandLineOptions options)
        => new PuloniaCliRunner(service, _store, NullLogger<PuloniaCliRunner>.Instance)
            .RunAsync(options).WaitAsync(TimeSpan.FromSeconds(15));

    /// <summary>读取最近一次原子替换后的快照。</summary>
    private JObject ReadResult() => JObject.Parse(File.ReadAllText(ResultPath));

    /// <summary>清理本测试的独占存储。</summary>
    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_store.RootDirectory, recursive: true);
    }
}
