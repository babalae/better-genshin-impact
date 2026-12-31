using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个计划。</summary>
/// <param name="PlanId">计划 ID。</param>
public sealed record PlanRequest([property: Description("计划 ID，取自 plans.list")] string PlanId);

/// <summary>计划摘要。</summary>
/// <param name="Id">计划 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Description">说明。</param>
/// <param name="Purpose">用途，一条龙配置也是任务计划。</param>
/// <param name="Revision">修订号。</param>
public sealed record PlanDto(string Id, string Name, string? Description, PuloniaTaskPlanPurpose Purpose, long Revision);

/// <summary>计划列表。</summary>
/// <param name="Plans">可以读取的计划。</param>
/// <param name="Failures">文件损坏而没有读取的计划。</param>
public sealed record PlanListDto(IReadOnlyList<PlanDto> Plans, IReadOnlyList<string> Failures);

/// <summary>计划的一个触发器。</summary>
/// <param name="Id">触发器 ID。</param>
/// <param name="Text">触发时间或快捷键的说明。</param>
/// <param name="Kind">触发器种类。</param>
/// <param name="Enabled">是否启用。</param>
public sealed record PlanTriggerDto(string Id, string Text, PuloniaTaskTriggerKind Kind, bool Enabled);

/// <summary>一个触发器的安排和最近一次处理结果。</summary>
/// <param name="PlanId">计划 ID。</param>
/// <param name="PlanName">计划名称。</param>
/// <param name="TriggerId">触发器 ID。</param>
/// <param name="Text">触发时间或快捷键的说明。</param>
/// <param name="Kind">触发器种类。</param>
/// <param name="Enabled">是否启用。</param>
/// <param name="Accounts">为谁运行：账号 ID，按运行顺序排列。为空时，定时为账号列表中的第一个账号运行，快捷键为眼前的游戏所属的账号运行。</param>
/// <param name="RunMode">为多个账号运行时，同时还是依次。</param>
/// <param name="NextAt">下次触发的时间。</param>
/// <param name="LastOutcome">最近一次的处理结果；<c>waiting</c> 表示启用后还没有到过时间。</param>
/// <param name="LastMessage">处理结果的说明，例如错过的原因。</param>
/// <param name="LastRunId">最近一次提交的运行 ID。</param>
/// <param name="LastRunStatus">最近一次提交的运行的状态。</param>
public sealed record PlanTriggerStatusDto(string PlanId, string PlanName, string TriggerId, string Text, PuloniaTaskTriggerKind Kind,
    bool Enabled, IReadOnlyList<string> Accounts, PuloniaAccountRunMode RunMode, DateTimeOffset? NextAt, PuloniaTaskTriggerOutcome? LastOutcome,
    string? LastMessage, string? LastRunId, PuloniaTaskRunStatus? LastRunStatus);

/// <summary>计划的完整内容。</summary>
/// <param name="Id">计划 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Revision">修订号，修改和删除时需要带上。</param>
/// <param name="Triggers">触发器。</param>
/// <param name="Document">计划文件的内容，字段名与计划文件一致。</param>
public sealed record PlanDetailDto(string Id, string Name, long Revision, IReadOnlyList<PlanTriggerDto> Triggers, JsonNode? Document)
{
    /// <summary>由计划转换。</summary>
    public static PlanDetailDto From(PuloniaTaskPlan plan) => new(plan.Id, plan.Name, plan.Revision,
        plan.Triggers.Select(trigger => new PlanTriggerDto(trigger.Id, trigger.DisplayText, trigger.Kind, trigger.Enabled)).ToArray(),
        JsonNode.Parse(PuloniaTaskJson.WritePlan(plan)));
}

/// <summary>对一次运行的预测。</summary>
/// <param name="AccountName">预测使用的账号。</param>
/// <param name="Notices">开始前需要知道的事，例如账号没有所选的战斗队伍、改用了默认队伍。</param>
/// <param name="ExecuteCount">会执行的任务数。</param>
/// <param name="SkipCount">因路线没有刷新而跳过的任务数。</param>
/// <param name="Tasks">按执行顺序排列的任务。</param>
public sealed record PlanPreviewDto(string AccountName, IReadOnlyList<string> Notices, int ExecuteCount, int SkipCount,
    IReadOnlyList<PlanPreviewTaskDto> Tasks);

/// <summary>预测中的一个任务。</summary>
/// <param name="TaskAddress">任务地址，可用于 runs.start 的 startTaskAddress。</param>
/// <param name="Name">名称。</param>
/// <param name="TaskType">任务类型。</param>
/// <param name="Outcome">预测结果。</param>
/// <param name="NextEligibleAt">路线下次刷新的时间。</param>
public sealed record PlanPreviewTaskDto(string TaskAddress, string Name, string TaskType, PuloniaTaskPreviewOutcome Outcome,
    DateTimeOffset? NextEligibleAt);

/// <summary>开关触发器的参数。</summary>
/// <param name="PlanId">计划 ID。</param>
/// <param name="TriggerId">触发器 ID。</param>
/// <param name="Enabled">是否启用。</param>
/// <param name="Confirmed">是否已确认。</param>
public sealed record UpdatePlanTriggerRequest([property: Description("计划 ID")] string PlanId,
    [property: Description("触发器 ID，取自 plans.get")] string TriggerId,
    [property: Description("是否启用")] bool Enabled,
    [property: Description("触发器会停止正在运行的任务时，确认后传 true")] bool Confirmed = false);

/// <summary>新建计划的参数。</summary>
/// <param name="Document">计划内容。</param>
public sealed record CreatePlanRequest(
    [property: Description("计划内容，格式与 plans.get 返回的 document 相同；计划 ID 和修订号由软件生成，不能包含 Shell 任务")] JsonObject Document);

/// <summary>修改计划的参数。</summary>
/// <param name="PlanId">计划 ID。</param>
/// <param name="Document">计划内容。</param>
public sealed record UpdatePlanRequest([property: Description("计划 ID")] string PlanId,
    [property: Description("修改后的完整计划，修订号必须是读取时的修订号；不能新增或修改 Shell 任务")] JsonObject Document);

/// <summary>删除计划的参数。</summary>
/// <param name="PlanId">计划 ID。</param>
/// <param name="Revision">读取时的修订号。</param>
public sealed record DeletePlanRequest([property: Description("计划 ID")] string PlanId,
    [property: Description("读取时的修订号")] long Revision);

/// <summary>任务计划的查询与编辑。</summary>
public sealed class PlanOperations(PuloniaTaskStore store, IPuloniaTaskService tasks, PlanTriggerService triggers) : IExternalOperations
{
    /// <summary>执行任意命令的任务类型，不能通过接口新增或修改。</summary>
    private const string ShellTaskType = "shell";

    /// <summary>列出计划。</summary>
    [ExternalOperation("plans.list", ExternalAccessLevel.Read, "列出已保存的任务计划；purpose 为 oneDragon 的是一条龙配置", Exposure = ExternalExposure.Public)]
    public async Task<PlanListDto> ListAsync(CancellationToken ct)
    {
        var result = await store.ListPlansWithFailuresAsync(ct).ConfigureAwait(false);
        return new PlanListDto(
            result.Items.Select(plan => new PlanDto(plan.Id, plan.Name, plan.Description, plan.Purpose, plan.Revision)).ToArray(),
            result.Failures.Select(failure => failure.ToString()).ToArray());
    }

    /// <summary>取得计划的完整内容。</summary>
    [ExternalOperation("plans.get", ExternalAccessLevel.Read, "取得一个任务计划的完整内容，包括任务树和触发器", Exposure = ExternalExposure.FirstParty)]
    public async Task<PlanDetailDto> GetAsync(PlanRequest request, CancellationToken ct)
        => PlanDetailDto.From(await LoadAsync(request.PlanId, ct).ConfigureAwait(false));

    /// <summary>预测一次运行。</summary>
    [ExternalOperation("plans.preview", ExternalAccessLevel.Read, "预测为账号运行一次计划时哪些任务会执行、哪些会跳过，不会实际运行", Exposure = ExternalExposure.FirstParty)]
    public async Task<PlanPreviewDto> PreviewAsync(PlanRequest request, ExternalAccount account, CancellationToken ct)
    {
        await LoadAsync(request.PlanId, ct).ConfigureAwait(false);
        var preview = await tasks.PreviewAsync(new PuloniaTaskRequest { PlanId = request.PlanId }, account.Id, ct).ConfigureAwait(false);
        return new PlanPreviewDto(preview.AccountName, preview.Notices, preview.ExecuteCount, preview.CooldownSkipCount,
            preview.Items.Select(item => new PlanPreviewTaskDto(item.TaskAddress, item.Name, item.TaskType, item.Outcome,
                item.Cooldown?.NextEligibleAt)).ToArray());
    }

    /// <summary>列出全部计划的触发器。</summary>
    [ExternalOperation("plans.listTriggers", ExternalAccessLevel.Read, "列出全部计划的定时和快捷键触发器：为谁运行，下次什么时候运行，上次是否按时运行", Exposure = ExternalExposure.FirstParty)]
    public async Task<IReadOnlyList<PlanTriggerStatusDto>> ListTriggersAsync(CancellationToken ct)
    {
        var plans = await store.ListPlansAsync(ct).ConfigureAwait(false);
        var statuses = triggers.GetStatuses();
        return (from plan in plans
            from trigger in plan.Triggers
            select CreateTriggerStatus(plan, trigger, statuses)).ToArray();
    }

    /// <summary>启用或停用触发器。</summary>
    [ExternalOperation("plans.updateTrigger", ExternalAccessLevel.Control, "启用或停用计划的一个定时或快捷键触发器", Exposure = ExternalExposure.FirstParty)]
    public async Task<PlanDetailDto> UpdateTriggerAsync(UpdatePlanTriggerRequest request, CancellationToken ct)
    {
        var plan = await LoadAsync(request.PlanId, ct).ConfigureAwait(false);
        var trigger = plan.Triggers.FirstOrDefault(item => item.Id == request.TriggerId)
                      ?? throw new KeyNotFoundException($"计划“{plan.Name}”没有触发器 {request.TriggerId}。");
        if (request.Enabled && trigger.BusyPolicy == PuloniaTaskBusyPolicy.StopCurrent && !request.Confirmed)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsConfirm,
                "该触发器会停止正在运行的任务，然后执行计划。确认后请带 confirmed=true 重试。");
        }

        trigger.Enabled = request.Enabled;
        // 从启用时开始计算，不补跑停用期间错过的时间
        trigger.ActivatedAtUtc = DateTimeOffset.UtcNow;
        return PlanDetailDto.From(await store.SavePlanAsync(plan, ct).ConfigureAwait(false));
    }

    /// <summary>新建计划。</summary>
    [ExternalOperation("plans.create", ExternalAccessLevel.Manage, "新建任务计划；最简单的做法是读取一个相近的计划，修改后提交", Exposure = ExternalExposure.FirstParty)]
    public async Task<PlanDetailDto> CreateAsync(CreatePlanRequest request, CancellationToken ct)
    {
        var plan = ReadDocument(request.Document, PuloniaId.NewPlanId(), revision: 0);
        CheckShellTasks(plan, null);
        return PlanDetailDto.From(await store.SavePlanAsync(plan, ct).ConfigureAwait(false));
    }

    /// <summary>修改计划。</summary>
    [ExternalOperation("plans.update", ExternalAccessLevel.Manage, "用完整内容替换一个任务计划", Exposure = ExternalExposure.FirstParty)]
    public async Task<PlanDetailDto> UpdateAsync(UpdatePlanRequest request, CancellationToken ct)
    {
        var saved = await LoadAsync(request.PlanId, ct).ConfigureAwait(false);
        var plan = ReadDocument(request.Document, request.PlanId, revision: null);
        CheckShellTasks(plan, saved);
        return PlanDetailDto.From(await store.SavePlanAsync(plan, ct).ConfigureAwait(false));
    }

    /// <summary>删除计划。</summary>
    [ExternalOperation("plans.delete", ExternalAccessLevel.Manage, "删除一个任务计划，保留执行记录；仍被其他计划引用时拒绝", Exposure = ExternalExposure.FirstParty)]
    public async Task DeleteAsync(DeletePlanRequest request, CancellationToken ct)
    {
        await LoadAsync(request.PlanId, ct).ConfigureAwait(false);
        await store.DeletePlanAsync(request.PlanId, request.Revision, ct).ConfigureAwait(false);
    }

    /// <summary>合并触发器的配置和最近的处理结果。</summary>
    private PlanTriggerStatusDto CreateTriggerStatus(PuloniaTaskPlan plan, PuloniaTaskTrigger trigger, IReadOnlyList<PuloniaTaskTriggerStatus> statuses)
    {
        // 修改触发器后，之前的处理结果不再适用
        var status = trigger.Enabled
            ? statuses.FirstOrDefault(item => item.PlanId == plan.Id && item.TriggerId == trigger.Id
                && item.TriggerActivatedAtUtc == trigger.ActivatedAtUtc)
            : null;
        return new PlanTriggerStatusDto(plan.Id, plan.Name, trigger.Id, trigger.DisplayText, trigger.Kind, trigger.Enabled,
            trigger.Accounts, trigger.RunMode, status?.NextOccurrenceUtc, status?.Outcome,
            string.IsNullOrEmpty(status?.Message) ? null : status.Message, status?.RunId, status?.RunStatus);
    }

    /// <summary>读取计划。</summary>
    private async Task<PuloniaTaskPlan> LoadAsync(string planId, CancellationToken ct)
        => await store.LoadPlanAsync(planId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException($"没有计划 {planId}。");

    /// <summary>读取并校验调用方提交的计划。</summary>
    /// <param name="document">计划内容。</param>
    /// <param name="planId">计划 ID，覆盖内容中的 ID。</param>
    /// <param name="revision">修订号；为 null 时使用内容中的修订号。</param>
    private static PuloniaTaskPlan ReadDocument(JsonObject document, string planId, long? revision)
    {
        var json = ExternalAccessJson.ToJObject(document);
        json["id"] = planId;
        json["schema_version"] ??= PuloniaTaskPlan.CurrentSchemaVersion;
        if (revision is { } value)
        {
            json["revision"] = value;
        }

        return PuloniaTaskJson.ReadPlan(json.ToString());
    }

    /// <summary>Shell 任务可以执行任意命令：只允许原样保留已保存的，不能新增或修改。</summary>
    /// <param name="plan">调用方提交的计划。</param>
    /// <param name="saved">已保存的计划；新建时为 null。</param>
    private static void CheckShellTasks(PuloniaTaskPlan plan, PuloniaTaskPlan? saved)
    {
        var allowed = saved is null ? [] : FindShellTasks(saved.RootTask).ToDictionary(task => task.Id, JToken.FromObject);
        foreach (var task in FindShellTasks(plan.RootTask))
        {
            if (!allowed.TryGetValue(task.Id, out var original) || !JToken.DeepEquals(original, JToken.FromObject(task)))
            {
                throw new ExternalAccessException(ExternalErrorCodes.Forbidden, $"不能通过接口新增或修改 Shell 任务“{task.Name}”，请在软件中操作。",
                    new { taskId = task.Id });
            }
        }
    }

    /// <summary>找出全部 Shell 任务。</summary>
    private static IEnumerable<PuloniaTask> FindShellTasks(PuloniaTask task)
        => new[] { task }.Where(item => item.TaskType == ShellTaskType || item.Source?.TaskType == ShellTaskType)
            .Concat(task.Children.SelectMany(FindShellTasks));
}
