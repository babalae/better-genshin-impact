using System.Text;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Win32;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.Instance;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Serilog;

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
        Assert.Equal(flags is not ("" or "--no-power-action"), options.RequiresExclusiveInstance);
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
    [InlineData("--result result.json")]
    [InlineData("--cancel-event stop")]
    public void ExplicitClient_RejectsExclusiveRun(string flag)
    {
        var options = Parse(["--instance", "childsession", "--pulonia-run", "plan", .. flag.Split(' ')]);
        Assert.Throws<ArgumentException>(() => InstanceBootstrap.ValidateInstanceOptions(options));
    }

    /// <summary>接收端即使收到直接发来的 IPC 参数，也不能代写文件或监听取消事件。</summary>
    [Theory]
    [InlineData("--result result.json")]
    [InlineData("--cancel-event stop")]
    [InlineData("--exit-on-complete")]
    [InlineData("--no-forward")]
    public void ForwardedActivation_RejectsExclusiveOptions(string flags)
    {
        string[] args = ["BetterGI.exe", "--pulonia-run", "plan", .. flags.Split(' ')];
        Assert.Throws<ArgumentException>(() => InstanceService.ParseForwardedActivation(args, Parse()));
    }

    /// <summary>普通实例仍接收计划，自动退出的实例拒绝接收其他任务。</summary>
    [Fact]
    public void ForwardedActivation_RespectsHostLifetime()
    {
        string[] args = ["BetterGI.exe", "--pulonia-run", "other"];
        Assert.Equal("other", InstanceService.ParseForwardedActivation(args, Parse()).PuloniaPlanId);
        var startup = Parse("--pulonia-run", "plan", "--exit-on-complete");
        Assert.Throws<InvalidOperationException>(() => InstanceService.ParseForwardedActivation(args, startup));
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

    /// <summary>交互输出交给控制台文本写入器，重定向时只输出 UTF-8 字节，不带 BOM。</summary>
    [Fact]
    public void PlanOutput_UsesConsoleWriterOrRedirectedUtf8()
    {
        const string text = "每日计划";
        using var console = new StringWriter();
        using var output = new MemoryStream();
        ConsoleHelper.WriteCommandOutput(text, output, console);
        Assert.Equal(text + Environment.NewLine, console.ToString());
        Assert.Equal(0, output.Length);
        ConsoleHelper.WriteCommandOutput(text, output, null);
        Assert.Equal(Encoding.UTF8.GetBytes(text + Environment.NewLine), output.ToArray());
    }

    /// <summary>部分读取失败时保留原格式和可读条目，同时向启动入口报告失败文件。</summary>
    [Fact]
    public async Task Plans_ReportsUnreadableFileAfterWritingReadablePlans()
    {
        await SavePlanAsync();
        await File.WriteAllTextAsync(Path.Combine(_store.RootDirectory, "plans", "bad.json"), "{");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => PuloniaCliRunner.WritePlansAsync(_store, ResultPath));
        Assert.Contains("bad.json", error.Message);
        var result = ReadResult();
        Assert.Equal("plans", Assert.Single(result.Properties()).Name);
        Assert.Equal("plan", Assert.Single(result["plans"]!).Value<string>("id"));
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

    /// <summary>排队期间保留电源限制，状态和历史 JSON 均不增加旧版无法读取的字段。</summary>
    [Fact]
    public async Task NoPowerAction_SurvivesQueueOnlyInMemory()
    {
        await SavePlanAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var powerFlags = new List<bool>();
        await using var service = CreateService(async (_, _, ct) =>
        {
            powerFlags.Add(SystemControl.PowerActionsSuppressed);
            if (entered.TrySetResult()) await release.Task.WaitAsync(ct);
            return PuloniaTaskOutcome.Success("完成");
        });
        await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = "plan" });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var run = RunAsync(service, Parse("--pulonia-run", "plan", "--result", ResultPath, "--no-power-action"));
        var progress = await ReadProgressAsync(run);
        Assert.Equal("queued", progress.Value<string>("status"));
        var id = progress.Value<string>("runId")!;
        var state = await File.ReadAllTextAsync(_store.GetStatePath(PuloniaInstanceKey.Primary));
        Assert.Equal(id, Assert.Single(PuloniaTaskJson.ReadState(state).PendingRequests).RunId);
        Assert.DoesNotContain("no_power_action", state);
        release.SetResult();
        Assert.Equal(0, await run);
        Assert.Equal(new[] { false, true }, powerFlags);
        Assert.DoesNotContain("no_power_action", await File.ReadAllTextAsync(_store.GetHistoryPath("plan", id)));
    }

    /// <summary>取消等待不会取消运行或用提交失败覆盖快照。</summary>
    [Theory]
    [InlineData(false, 130)]
    [InlineData(true, 1)]
    public async Task WaitCancelled_PreservesSubmittedSnapshot(bool exitOnComplete, int code)
    {
        await SavePlanAsync();
        using var wait = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = CreateService(async (_, _, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return PuloniaTaskOutcome.Success("完成");
        });
        var run = RunAsync(service, Parse("--pulonia-run", "plan", "--result", ResultPath,
            exitOnComplete ? "--exit-on-complete" : "--no-forward"), wait.Token);
        var progress = await ReadProgressAsync(run);
        wait.Cancel();
        Assert.Equal(code, await run);
        Assert.True(JToken.DeepEquals(progress, ReadResult()));
        release.SetResult();
        var completed = await service.WaitForCompletionAsync(progress.Value<string>("runId")!).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, completed.Status);
    }

    /// <summary>占用结果文件阻止最终替换，CLI 应记录真实归档位置并以非零码返回。</summary>
    [Fact]
    public async Task DeliveryFailure_LogsRunIdAndHistoryWithoutReplacingSnapshot()
    {
        await SavePlanAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = CreateService(async (_, _, ct) =>
        {
            await release.Task.WaitAsync(ct);
            return PuloniaTaskOutcome.Success("完成");
        });
        var logPath = Path.Combine(_store.RootDirectory, "delivery.log");
        using (var log = new LoggerConfiguration().WriteTo.File(logPath, outputTemplate: "{Message:lj}{NewLine}").CreateLogger())
        using (var factory = LoggerFactory.Create(builder => builder.AddSerilog(log)))
        {
            var run = RunAsync(service, Parse("--pulonia-run", "plan", "--result", ResultPath),
                logger: factory.CreateLogger<PuloniaCliRunner>());
            var progress = await ReadProgressAsync(run);
            using var locked = File.OpenRead(ResultPath);
            release.SetResult();
            Assert.Equal(1, await run);
            Assert.True(JToken.DeepEquals(progress, ReadResult()));
        }
        var record = Assert.Single(await _store.ListHistoryAsync());
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, record.Status);
        Assert.Equal(record.RunId, ReadResult().Value<string>("runId"));
        var message = await File.ReadAllTextAsync(logPath);
        Assert.Contains(record.RunId, message);
        Assert.Contains(Path.GetRelativePath(Global.StartUpPath, _store.GetHistoryPath("plan", record.RunId)), message);
    }

    /// <summary>在状态提交回调内发起关闭，验证关闭等待本次写入释放状态门，之后不再接受修改。</summary>
    [Fact]
    public async Task Dispose_WaitsForStateCommitAndRejectsLateWrites()
    {
        var state = new PuloniaTaskRunStateStore(_store, PuloniaInstanceKey.Primary);
        Task? closing = null;
        await state.MutateAsync(_ => { }, CancellationToken.None, () =>
        {
            closing = state.DisposeAsync().AsTask();
            Assert.False(closing.IsCompleted);
        });
        await closing!.WaitAsync(TimeSpan.FromSeconds(15));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => state.MutateAsync(_ => { }, CancellationToken.None));
        Assert.Equal(1, (await _store.LoadStateAsync(PuloniaInstanceKey.Primary)).State.Sequence);
    }

    /// <summary>提交仍持有状态门时耗尽关闭预算，原写入应能正常释放状态门，后续写入被拒绝。</summary>
    [Fact]
    public async Task CloseTimeout_AllowsInFlightCommitToReleaseGate()
    {
        var state = new PuloniaTaskRunStateStore(_store, PuloniaInstanceKey.Primary);
        Task<bool>? closing = null;
        await state.MutateAsync(_ => { }, CancellationToken.None, () =>
        {
            closing = state.CloseAsync(TimeSpan.Zero);
            Assert.True(closing.IsCompletedSuccessfully);
        }).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(await closing!);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => state.MutateAsync(_ => { }, CancellationToken.None));
    }

    /// <summary>预置事件不得入队，运行中发出事件只取消本次运行，随后排队的请求正常结束。</summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public async Task Cancellation_OnlyStopsSubmittedRun(bool signaled, bool windowExit, bool exitOnComplete)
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
        var runner = new PuloniaCliRunner(service, _store, NullLogger<PuloniaCliRunner>.Instance);
        if (windowExit && signaled) runner.RequestExit();
        var options = Parse(["--result", ResultPath, "--pulonia-run", "plan", "--no-power-action",
            .. exitOnComplete ? new[] { "--exit-on-complete" } : Array.Empty<string>(),
            .. windowExit ? Array.Empty<string>() : new[] { "--cancel-event", name }]);
        var run = runner.RunAsync(options).WaitAsync(TimeSpan.FromSeconds(15));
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
            var initial = await ReadProgressAsync(run);
            Assert.Equal(id, initial.Value<string>("runId"));
            if (windowExit) runner.RequestExit();
            else cancel.Set();
            Assert.Equal(130, await run);
            Assert.Equal(id, ReadResult().Value<string>("runId"));
            Assert.Equal(Path.GetRelativePath(Global.StartUpPath, _store.GetHistoryPath("plan", id)),
                ReadResult().Value<string>("historyPath"));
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

    /// <summary>目标仍在排队时，取消事件或关窗只归档目标运行，不停止正在执行的另一次运行。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Cancellation_QueuedRunDoesNotStopCurrentRun(bool windowExit, bool exitOnComplete)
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
        var runner = new PuloniaCliRunner(service, _store, NullLogger<PuloniaCliRunner>.Instance);
        var options = Parse(["--pulonia-run", "plan", "--result", ResultPath,
            .. exitOnComplete ? new[] { "--exit-on-complete" } : Array.Empty<string>(),
            .. windowExit ? Array.Empty<string>() : new[] { "--cancel-event", name }]);
        var run = runner.RunAsync(options).WaitAsync(TimeSpan.FromSeconds(15));
        var target = await queued.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("queued", (await ReadProgressAsync(run)).Value<string>("status"));
        if (windowExit) runner.RequestExit();
        else cancel.Set();
        Assert.Equal(130, await run);
        var result = ReadResult();
        Assert.Equal("cancelled", result.Value<string>("status"));
        Assert.Equal(target, result.Value<string>("runId"));
        Assert.Equal(Path.GetRelativePath(Global.StartUpPath, _store.GetHistoryPath("plan", target)),
            result.Value<string>("historyPath"));
        Assert.Equal(PuloniaTaskRunStatus.Running, (await service.GetRunAsync(active)).Status);
        release.SetResult();
        var completed = await service.WaitForCompletionAsync(active).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, completed.Status);
    }

    /// <summary>已归档的运行收到迟到的退出请求时仍交付原始结果。</summary>
    [Fact]
    public async Task ExitAfterCompletion_PreservesOutcome()
    {
        await SavePlanAsync();
        var entered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = CreateService((context, _, _) =>
        {
            entered.SetResult(context.RunId);
            return Task.FromResult(PuloniaTaskOutcome.Success("完成"));
        });
        var runner = new PuloniaCliRunner(service, _store, NullLogger<PuloniaCliRunner>.Instance);
        var run = runner.RunAsync(Parse("--pulonia-run", "plan", "--result", ResultPath, "--exit-on-complete"));
        var id = await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await service.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(15));
        runner.RequestExit();
        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal("completed", ReadResult().Value<string>("status"));
        Assert.Equal(id, ReadResult().Value<string>("runId"));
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
    private Task<int> RunAsync(IPuloniaTaskService service, CommandLineOptions options, CancellationToken ct = default,
        ILogger<PuloniaCliRunner>? logger = null)
        => new PuloniaCliRunner(service, _store, logger ?? NullLogger<PuloniaCliRunner>.Instance)
            .RunAsync(options, ct).WaitAsync(TimeSpan.FromSeconds(15));

    /// <summary>执行器开始与初始快照发布是并行的，等快照可见后再触发测试操作。</summary>
    private async Task<JObject> ReadProgressAsync(Task<int> run)
    {
        while (!File.Exists(ResultPath) && !run.IsCompleted) await Task.Delay(10);
        var progress = ReadResult();
        Assert.Contains(progress.Value<string>("status"), new[] { "queued", "running" });
        return progress;
    }

    /// <summary>读取最近一次原子替换后的快照。</summary>
    private JObject ReadResult() => JObject.Parse(File.ReadAllText(ResultPath));

    /// <summary>清理本测试的独占存储。</summary>
    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_store.RootDirectory, recursive: true);
    }
}
