using System.Text.Json.Nodes;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>检查会修改计划、方案和设置的操作：Shell 限制、修订冲突、确认和整体校验。</summary>
public sealed class ExternalEditOperationTests : IDisposable
{
    /// <summary>计划目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-external-edit-" + Guid.NewGuid().ToString("N"));

    /// <summary>计划存储。</summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>记录是否保存过设置。</summary>
    private readonly FakeConfigService _configService = new();

    /// <summary>包含真实操作的注册表，错误码由它转换。</summary>
    private readonly ExternalOperationRegistry _registry;

    public ExternalEditOperationTests()
    {
        _store = new PuloniaTaskStore(_directory);
        // 预览之外的计划操作不使用任务服务
        _registry = new ExternalOperationRegistry(
            [new PlanOperations(_store, null!, ExternalInstanceIdentity.Primary), new TeamProfileOperations(_store), new SettingsOperations(_configService.Get(), _configService)],
            true, NullLogger<ExternalOperationRegistry>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    /// <summary>读取计划、修改后保存；用旧内容再次保存时返回修订冲突。</summary>
    [Fact]
    public async Task Plan_ShouldRoundTripAndDetectConflict()
    {
        var created = await InvokeAsync("plans.create", new JsonObject { ["document"] = CreateDocument("javascript") });
        var planId = (string)created["id"]!;
        Assert.Equal(1, (int)created["revision"]!);

        var document = created["document"]!.DeepClone();
        document["name"] = "新名称";
        var updated = await InvokeAsync("plans.update", new JsonObject { ["planId"] = planId, ["document"] = document.DeepClone() });
        Assert.Equal("新名称", (string?)updated["name"]);

        await AssertErrorAsync(ExternalErrorCodes.RevisionConflict, "plans.update",
            new JsonObject { ["planId"] = planId, ["document"] = document.DeepClone() });
        await AssertErrorAsync(ExternalErrorCodes.RevisionConflict, "plans.delete", new JsonObject { ["planId"] = planId, ["revision"] = 1 });
        await _registry.InvokeAsync("plans.delete", new JsonObject { ["planId"] = planId, ["revision"] = 2 });
        await AssertErrorAsync(ExternalErrorCodes.NotFound, "plans.get", new JsonObject { ["planId"] = planId });
    }

    /// <summary>不能新建含有 Shell 任务的计划。</summary>
    [Fact]
    public Task ShellTask_ShouldNotBeAdded()
        => AssertErrorAsync(ExternalErrorCodes.Forbidden, "plans.create", new JsonObject { ["document"] = CreateDocument("shell") });

    /// <summary>已保存的 Shell 任务只能原样保留，计划的其他内容仍可修改。</summary>
    [Fact]
    public async Task SavedShellTask_ShouldOnlyBeKept()
    {
        var saved = await _store.SavePlanAsync(PuloniaTaskJson.ReadPlan(CreateDocument("shell").ToJsonString()));
        var plan = await InvokeAsync("plans.get", new JsonObject { ["planId"] = saved.Id });
        var document = plan["document"]!.DeepClone();
        document["name"] = "只改名称";
        plan = await InvokeAsync("plans.update", new JsonObject { ["planId"] = saved.Id, ["document"] = document });
        Assert.Equal("只改名称", (string?)plan["name"]);

        document = plan["document"]!.DeepClone();
        document["root_task"]!["children"]![0]!["path"] = "calc.exe";
        await AssertErrorAsync(ExternalErrorCodes.Forbidden, "plans.update", new JsonObject { ["planId"] = saved.Id, ["document"] = document });
    }

    /// <summary>启用会停止其他任务的触发器需要确认。</summary>
    [Fact]
    public async Task Trigger_ShouldRequireConfirmation()
    {
        var plan = PuloniaTaskJson.ReadPlan(CreateDocument("javascript").ToJsonString());
        plan.Triggers.Add(new PuloniaTaskTrigger { BusyPolicy = PuloniaTaskBusyPolicy.StopCurrent });
        plan = await _store.SavePlanAsync(plan);
        var request = new JsonObject { ["planId"] = plan.Id, ["triggerId"] = plan.Triggers[0].Id, ["enabled"] = true };
        await AssertErrorAsync(ExternalErrorCodes.NeedsConfirm, "plans.updateTrigger", request);

        request["confirmed"] = true;
        var updated = await InvokeAsync("plans.updateTrigger", request);
        Assert.True((bool)updated["triggers"]![0]!["enabled"]!);
        Assert.True((await _store.LoadPlanAsync(plan.Id))!.Triggers[0].Enabled);
    }

    /// <summary>战斗队伍整体替换，旧修订被拒绝。</summary>
    [Fact]
    public async Task CombatTeams_ShouldDetectConflict()
    {
        var teams = await InvokeAsync("combatTeams.get", new JsonObject());
        var request = new JsonObject { ["document"] = teams.DeepClone() };
        await InvokeAsync("combatTeams.update", request);
        await AssertErrorAsync(ExternalErrorCodes.RevisionConflict, "combatTeams.update", request);
    }

    /// <summary>每个开放的设置分类都能读取。</summary>
    [Fact]
    public async Task Settings_ShouldReadEverySection()
    {
        var sections = (await InvokeAsync("settings.list", new JsonObject())).AsArray();
        Assert.NotEmpty(sections);
        foreach (var section in sections)
        {
            Assert.IsType<JsonObject>(await InvokeAsync("settings.get", new JsonObject { ["section"] = (string)section!["id"]! }));
        }
    }

    /// <summary>有一项不正确时全部不修改，也不保存。</summary>
    [Fact]
    public async Task Settings_ShouldUpdateAllOrNothing()
    {
        var config = _configService.Get().AutoPickConfig;
        var original = config.Enabled;
        foreach (var invalid in new[] { new JsonObject { ["enabled"] = !original, ["pickKey"] = 1 }, new JsonObject { ["enabled"] = !original, ["unknown"] = 1 } })
        {
            await AssertErrorAsync(ExternalErrorCodes.InvalidArgument, "settings.update", new JsonObject { ["section"] = "auto_pick", ["values"] = invalid });
        }

        Assert.Equal(original, config.Enabled);
        Assert.False(_configService.IsSaved);

        var updated = await InvokeAsync("settings.update",
            new JsonObject { ["section"] = "auto_pick", ["values"] = new JsonObject { ["enabled"] = !original } });
        Assert.Equal(!original, (bool)updated["enabled"]!);
        Assert.Equal(!original, config.Enabled);
        Assert.True(_configService.IsSaved);
        await AssertErrorAsync(ExternalErrorCodes.NotFound, "settings.get", new JsonObject { ["section"] = "notification" });
    }

    /// <summary>修改下级设置时没有写的保持不变，也不替换原来的对象；下级名称不正确时全部不修改。</summary>
    [Fact]
    public async Task NestedSettings_ShouldKeepOtherValues()
    {
        var config = _configService.Get();
        var section = config.AutoFightConfig;
        var finish = section.FinishDetectConfig;
        var (delay, isFast) = (finish.CheckEndDelay, finish.FastCheckEnabled);
        finish.CheckEndDelay = "3.5";

        await InvokeAsync("settings.update", new JsonObject
        {
            ["section"] = "auto_fight", ["values"] = new JsonObject { ["finishDetectConfig"] = new JsonObject { ["fastCheckEnabled"] = !isFast } }
        });
        Assert.Same(finish, section.FinishDetectConfig);
        Assert.Equal(("3.5", !isFast), (finish.CheckEndDelay, finish.FastCheckEnabled));

        await AssertErrorAsync(ExternalErrorCodes.InvalidArgument, "settings.update", new JsonObject
        {
            ["section"] = "auto_fight",
            ["values"] = new JsonObject { ["finishDetectConfig"] = new JsonObject { ["checkEndDelay"] = delay, ["unknown"] = 1 } }
        });
        Assert.Equal("3.5", finish.CheckEndDelay);
    }

    /// <summary>执行操作并转换为对外 JSON。</summary>
    private async Task<JsonNode> InvokeAsync(string id, JsonObject arguments)
    {
        var result = await _registry.InvokeAsync(id, arguments);
        return System.Text.Json.JsonSerializer.SerializeToNode(result, ExternalAccessJson.WriteOptions)!;
    }

    /// <summary>确认操作以指定错误码失败。</summary>
    private async Task AssertErrorAsync(string code, string id, JsonObject arguments)
        => Assert.Equal(code, (await Assert.ThrowsAsync<ExternalAccessException>(() => _registry.InvokeAsync(id, arguments))).Code);

    /// <summary>建立只含一个任务的计划内容。</summary>
    private static JsonObject CreateDocument(string taskType) => JsonNode.Parse(PuloniaTaskJson.Write(new PuloniaTaskPlan
    {
        Name = "测试计划",
        RootTask = new PuloniaTask { Name = "根", Children = [new PuloniaTask { Name = "任务", TaskType = taskType, Path = "script" }] }
    }))!.AsObject();

    /// <summary>只在内存中保存的配置服务。</summary>
    private sealed class FakeConfigService : IConfigService
    {
        /// <summary>配置根。</summary>
        private readonly AllConfig _config = new();

        /// <summary>是否保存过。</summary>
        public bool IsSaved { get; private set; }

        /// <inheritdoc />
        public AllConfig Get() => _config;

        /// <inheritdoc />
        public void Save() => IsSaved = true;

        /// <inheritdoc />
        public void Flush()
        {
        }

        /// <inheritdoc />
        public AllConfig Read() => _config;

        /// <inheritdoc />
        public void Write(AllConfig config)
        {
        }
    }
}
