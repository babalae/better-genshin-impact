using System.Reflection;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.UnitTest.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>供网页显示的数据：运行进度、独立任务记录、任务类型、设置说明和变化通知。</summary>
public class ExternalReadModelTests
{
    /// <summary>进度只计算启用的任务，从指定任务开始运行时不含之前的；结束后没有进度。</summary>
    [Fact]
    public void RunProgress_ShouldCountEnabledTasks()
    {
        var root = Prepare("pln/root", "group", true, Prepare("pln/a", "pathing", true), Prepare("pln/b", "pathing", false),
            Prepare("pln/g", "group", true, Prepare("pln/g/c", "javascript", true), Prepare("pln/g/d", "pathing", true)));
        var snapshot = new PuloniaTaskSnapshot("pln", 1, DateTimeOffset.UtcNow, null, root, new Dictionary<string, string>()).ToJson();
        var reader = new RunReader();

        Assert.Equal(new RunProgressDto(null, null, 0, 3), reader.Read(CreateRun("run-1", snapshot, null)).Progress);
        Assert.Equal(new RunProgressDto("pln/g/c", "javascript", 2, 3), reader.Read(CreateRun("run-1", snapshot, "pln/g/c")).Progress);
        Assert.Equal(new RunProgressDto("pln/g/c", "javascript", 1, 2), reader.Read(CreateRun("run-2", snapshot, "pln/g/c", start: "pln/g")).Progress);
        Assert.Null(reader.Read(CreateRun("run-2", snapshot, "pln/g/d", PuloniaTaskRunStatus.Succeeded)).Progress);
    }

    /// <summary>独立任务从开始到结束都能查到，带有时间；结束后只出现一次。</summary>
    [Fact]
    public async Task SoloRunHistory_ShouldRecordStartAndResult()
    {
        var completion = new TaskCompletionSource<SoloTaskRunResult>();
        var execution = new SoloTaskExecutionService((_, _, _) => completion.Task, NullLogger<SoloTaskExecutionService>.Instance);
        var history = new SoloRunHistory(new SoloTaskRegistry([typeof(SoloTaskRegistry).Assembly]), execution);
        var finished = new TaskCompletionSource<SoloRunDto>();
        history.Changed += run =>
        {
            if (run.FinishedAt is not null)
            {
                finished.TrySetResult(run);
            }
        };

        await execution.StartAsync(new SoloTaskStartRequest { RunId = Guid.NewGuid(), TaskId = "auto_wood" });
        var active = Assert.Single(history.List());
        Assert.Equal(SoloRunStatus.Starting, active.Status);
        Assert.NotEqual("auto_wood", active.TaskName);
        Assert.NotNull(active.StartedAt);
        Assert.Null(active.FinishedAt);

        completion.SetResult(new SoloTaskRunResult { Outcome = SoloTaskRunOutcome.Faulted, ErrorMessage = "原因" });
        var result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((SoloRunStatus.Faulted, "原因", active.StartedAt), (result.Status, result.Message, result.StartedAt));
        Assert.Equal(result, Assert.Single(history.List()));
    }

    /// <summary>任务参数带有中文名、说明和可选内容，不提供 Shell 任务。</summary>
    [Fact]
    public async Task TaskTypes_ShouldDescribeParameters()
    {
        var operations = CreateTaskTypes();
        Assert.DoesNotContain(operations.List(), type => type.TaskType == "shell");
        var detail = await operations.GetAsync(new TaskTypeRequest("solo.auto_ley_line_outcrop"), default);
        var country = detail.ParameterSchema!["properties"]!.AsObject()
            .Single(property => string.Equals(property.Key, "country", StringComparison.OrdinalIgnoreCase)).Value!;
        Assert.Equal("国家", (string?)country["title"]);
        Assert.Contains("璃月", country["x-choices"]!.AsArray().Select(choice => (string?)choice));
        await AssertForbiddenAsync(() => operations.GetAsync(new TaskTypeRequest("shell"), default));
        await AssertForbiddenAsync(() => operations.CreateTaskAsync(new CreatePlanTaskRequest("shell"), default));
    }

    /// <summary>生成的任务可以直接放进计划；未知的共享设置会被拒绝。</summary>
    [Fact]
    public async Task CreatePlanTask_ShouldReturnUsableTask()
    {
        var operations = CreateTaskTypes();
        var task = await operations.CreateTaskAsync(new CreatePlanTaskRequest("solo.return_main_ui", "伐木"), default);
        var group = (await operations.CreateTaskAsync(new CreatePlanTaskRequest("group", "分组",
            Settings: new JsonObject { ["party.party_name"] = "队伍" }), default))!.AsObject();
        Assert.Equal("队伍", (string?)group["settings"]!["party.party_name"]);
        group["children"] = new JsonArray(task);

        var plan = PuloniaTaskJson.ReadPlan(new JsonObject
        {
            ["schema_version"] = PuloniaTaskPlan.CurrentSchemaVersion, ["id"] = PuloniaId.NewPlanId(), ["name"] = "计划", ["revision"] = 0, ["root_task"] = group
        }.ToJsonString());
        Assert.Equal(("伐木", "solo.return_main_ui"), (plan.RootTask.Children[0].Name, plan.RootTask.Children[0].TaskType));
        await Assert.ThrowsAsync<PuloniaTaskValidationException>(() => operations.CreateTaskAsync(
            new CreatePlanTaskRequest("group", Settings: new JsonObject { ["none"] = 1 }), default));
    }

    /// <summary>全部设置分类都能生成说明；大部分设置取得了设置页上的名称，页面改用新的写法导致漏取时这里会失败。</summary>
    [Fact]
    public async Task Settings_ShouldBeDescribed()
    {
        var operations = new SettingsOperations(new AllConfig(), null!);
        var fields = new List<(string Path, JsonNode Schema)>();
        foreach (var section in operations.List())
        {
            Collect(section.Id, (await operations.DescribeAsync(new SettingsRequest(section.Id), default))!, fields);
        }

        Assert.True(fields.Count >= 200, $"只有 {fields.Count} 项设置");
        var titled = fields.Count(field => field.Schema["title"] is not null);
        Assert.True(titled >= 150, $"{fields.Count} 项设置中只有 {titled} 项有名称");
        Assert.All(fields, field => Assert.True(field.Schema["type"] is not null || field.Schema["enum"] is not null || field.Schema["default"] is not null, field.Path));
        var pickKey = fields.Single(field => field.Path == "auto_pick.pickKey").Schema;
        Assert.Equal("F", (string?)pickKey["default"]);
        Assert.NotNull(pickKey["title"]);
    }

    /// <summary>短时间内的多次变化合并成一条，之后的变化会再次通知。</summary>
    [Fact]
    public async Task DataChanges_ShouldBeMerged()
    {
        var hub = new ExternalEventHub("primary");
        using var subscription = hub.Subscribe();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var changes = new ExternalDataChanges(hub);
        for (var round = 0; round < 2; round++)
        {
            changes.Mark(ExternalDataKind.Settings);
            changes.Mark(ExternalDataKind.Settings);
            var item = await subscription.Reader.ReadAsync(timeout.Token);
            Assert.Equal("data.changed", item.Type);
            Assert.Equal(new ExternalDataChangedDto(ExternalDataKind.Settings), item.Data);
            Assert.False(subscription.Reader.TryRead(out _));
        }
    }

    /// <summary>展开下级配置，收集全部设置。</summary>
    private static void Collect(string path, JsonNode schema, List<(string Path, JsonNode Schema)> fields)
    {
        foreach (var (name, property) in schema["properties"]!.AsObject())
        {
            if (property!["properties"] is not null)
            {
                Collect($"{path}.{name}", property, fields);
            }
            else
            {
                fields.Add(($"{path}.{name}", property));
            }
        }
    }

    /// <summary>检查操作因不允许而被拒绝。</summary>
    private static async Task AssertForbiddenAsync(Func<Task> action)
        => Assert.Equal(ExternalErrorCodes.Forbidden, (await Assert.ThrowsAsync<ExternalAccessException>(action)).Code);

    /// <summary>用真实的独立任务定义建立操作。</summary>
    private static TaskTypeOperations CreateTaskTypes()
    {
        var tasks = DispatchProxy.Create<IPuloniaTaskService, DefinitionsOnlyTaskService>();
        var catalog = new PuloniaTaskResourceCatalog();
        return new TaskTypeOperations(tasks, new ScriptFinder(tasks, catalog), new PuloniaTaskCreationService(catalog), new TaskParameterDescriber());
    }

    /// <summary>建立快照中的一个任务，名称与地址相同。</summary>
    private static PuloniaTaskPreparedTask Prepare(string address, string type, bool isEnabled, params PuloniaTaskPreparedTask[] children)
        => new("pln", address, address, address, address, type, isEnabled, null, new JObject(), new Dictionary<string, string>(),
            new PuloniaTaskPolicy(), children);

    /// <summary>建立运行视图。</summary>
    private static PuloniaTaskRunView CreateRun(string runId, string snapshot, string? current,
        PuloniaTaskRunStatus status = PuloniaTaskRunStatus.Running, string? start = null) => new(new PuloniaTaskRunRecord
    {
        RunId = runId, Instance = PuloniaInstanceKey.Primary, Request = new PuloniaTaskRequest { PlanId = "pln", StartTaskAddress = start },
        PlanName = "计划", SnapshotJson = snapshot, Status = status, SubmittedAt = DateTimeOffset.UtcNow, CurrentTaskAddress = current
    }, isHistorical: false);

    /// <summary>只提供任务定义的任务服务。</summary>
    public class DefinitionsOnlyTaskService : DispatchProxy
    {
        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name == "get_Definitions"
            ? PuloniaSoloTestDefinitions.OneDragonCandidates().Append(new PuloniaTaskDefinition { TaskType = "shell" }).ToArray()
            : throw new NotSupportedException(targetMethod?.Name);
    }
}
