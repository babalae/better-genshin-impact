using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>运行没有总时限，只能由用户停止；不访问游戏或 UI。</summary>
public sealed class PuloniaTaskRunStopTests : IDisposable
{
    /// <summary>每个测试独占的状态与历史目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>用户停止运行后执行器完成清理，运行归档为已取消。</summary>
    [Fact]
    public async Task UserStop_WaitsForCleanupAndArchivesAsCancelled()
    {
        using var store = new PuloniaTaskStore(_directory);
        var registry = new PuloniaTestTaskRegistry();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleaned = false;
        registry.Register("test.wait", async (_, _, ct) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return PuloniaTaskOutcome.Success("不应自然结束");
            }
            finally { cleaned = true; }
        });
        await using var service = CreateService(store, registry);
        var plan = await store.SavePlanAsync(new PuloniaTaskPlan { Name = "停止", RootTask = new PuloniaTask
        { Name = "根", Children = [new PuloniaTask { Name = "等待", TaskType = PuloniaTestTaskExecutor.TaskType, Parameters = new JObject { ["operation"] = "test.wait" } }] } });
        var id = await service.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await service.CancelAsync(id).WaitAsync(TimeSpan.FromSeconds(15));
        var run = await service.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(cleaned);
        Assert.Equal(PuloniaTaskRunStatus.Cancelled, run.Status);
        Assert.Equal(PuloniaTaskRunStatus.Cancelled, Assert.Single(await store.ListHistoryAsync()).Status);
    }

    /// <summary>构建纯 C# 执行服务，不创建游戏会话。</summary>
    private static PuloniaTaskService CreateService(PuloniaTaskStore store, PuloniaTestTaskRegistry registry)
        => new(store, new PuloniaTaskBuilder(store), [new PuloniaTestTaskExecutor(registry)], new PuloniaGameTaskCoordinator(null!),
            new TaskStopService(NullLogger<TaskStopService>.Instance));

    /// <summary>只清理本测试的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
