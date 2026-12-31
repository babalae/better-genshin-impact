using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 普通计划（Pulonia 计划）与触发器的对外能力：列出计划、运行预览、提交运行、查询或停止运行、查看触发器状态与手动触发热键。
/// </summary>
/// <param name="taskService">Pulonia 计划提交、状态查询与触发器处理入口。</param>
/// <param name="store">计划文件存储，用于读取计划与触发器配置。</param>
public sealed class BgiTaskCapability(IPuloniaTaskService taskService, PuloniaTaskStore store)
{
    /// <summary>
    /// 外部访问提交运行时的请求来源，写入运行记录便于区分。
    /// </summary>
    private const string ExternalSource = "external";

    /// <summary>
    /// 列出全部可读取的计划；损坏的计划文件被跳过。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按界面显示顺序排列的计划概要。</returns>
    public async Task<IReadOnlyList<BgiPlanDto>> ListPlansAsync(CancellationToken cancellationToken)
    {
        var plans = await store.ListPlansAsync(cancellationToken).ConfigureAwait(false);
        return plans.Select(ToDto).ToArray();
    }

    /// <summary>
    /// 读取一份计划的概要，包括任务数量与触发器。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>计划概要。</returns>
    /// <exception cref="BgiExternalException">计划不存在（plan_not_found），或计划 ID 不合法、文件无法读取（invalid_request）。</exception>
    public async Task<BgiPlanDto> GetPlanAsync(string planId, CancellationToken cancellationToken)
    {
        var plan = await LoadPlanOrThrowAsync(planId, cancellationToken).ConfigureAwait(false);
        return ToDto(plan);
    }

    /// <summary>
    /// 按计划当前配置预测一次运行；只读，不入队、不写运行状态。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="request">预览请求；为空时预测整个计划。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>逐项预测结果。</returns>
    /// <exception cref="BgiExternalException">计划不存在（plan_not_found），或请求不合法、计划无法准备（invalid_request）。</exception>
    public async Task<BgiPlanPreviewDto> PreviewAsync(string planId, BgiPlanPreviewRequest? request,
        CancellationToken cancellationToken)
    {
        await LoadPlanOrThrowAsync(planId, cancellationToken).ConfigureAwait(false);

        var preview = await RunValidationAsync(() => taskService.PreviewAsync(
            BuildRequest(planId, request?.TargetTaskId, request?.StartTaskAddress),
            Normalize(request?.AccountId), cancellationToken)).ConfigureAwait(false);
        return new BgiPlanPreviewDto
        {
            PlanName = preview.PlanName,
            AccountId = preview.AccountId,
            AccountName = preview.AccountName,
            AccountNotice = preview.AccountNotice,
            ServerUtcOffsetMinutes = preview.ServerUtcOffsetMinutes,
            PreparedAt = preview.PreparedAt,
            ExecuteCount = preview.ExecuteCount,
            CooldownSkipCount = preview.CooldownSkipCount,
            UnmatchedCount = preview.UnmatchedCount,
            Items = preview.Items.Select(item => new BgiPlanPreviewItemDto
            {
                TaskAddress = item.TaskAddress,
                Name = item.Name,
                TaskType = item.TaskType,
                Outcome = item.Outcome.ToString(),
                RepeatedTaskName = item.RepeatedTaskName
            }).ToArray()
        };
    }

    /// <summary>
    /// 提交一次计划运行并返回新运行 ID。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="request">运行请求；为空时运行整个计划。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新提交的运行 ID。</returns>
    /// <exception cref="BgiExternalException">计划不存在（plan_not_found），或请求不合法、计划无法准备（invalid_request）。</exception>
    public async Task<BgiPlanRunResultDto> RunAsync(string planId, BgiPlanRunRequest? request,
        CancellationToken cancellationToken)
    {
        var plan = await LoadPlanOrThrowAsync(planId, cancellationToken).ConfigureAwait(false);

        var runId = await RunValidationAsync(() => taskService.EnqueueAsync(
            BuildRequest(planId, request?.TargetTaskId, request?.StartTaskAddress), cancellationToken)).ConfigureAwait(false);
        return new BgiPlanRunResultDto
        {
            RunId = runId,
            PlanId = plan.Id,
            Name = plan.Name
        };
    }

    /// <summary>
    /// 查询一次计划运行的进度或结果。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行状态与节点结果。</returns>
    /// <exception cref="BgiExternalException">运行不存在（run_not_found）。</exception>
    public async Task<BgiTaskRunDto> GetRunAsync(string runId, CancellationToken cancellationToken)
    {
        try
        {
            return ToDto(await taskService.GetRunAsync(runId, cancellationToken).ConfigureAwait(false));
        }
        catch (KeyNotFoundException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.RunNotFound, ex.Message, ex);
        }
    }

    /// <summary>
    /// 等待一次计划运行进入最终状态；超时或取消时返回当前状态。等待只取消等待，不取消运行。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="timeoutSeconds">最长等待秒数，超出范围时按 1～300 截断。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行状态与节点结果。</returns>
    /// <exception cref="BgiExternalException">运行不存在（run_not_found）。</exception>
    public async Task<BgiTaskRunDto> WaitForRunAsync(string runId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        timeoutSeconds = Math.Clamp(timeoutSeconds, 1, 300);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            try
            {
                return ToDto(await taskService.WaitForCompletionAsync(runId, timeout.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 等待超时后返回当前状态，调用方可继续等待
                return ToDto(await taskService.GetRunAsync(runId, cancellationToken).ConfigureAwait(false));
            }
        }
        catch (KeyNotFoundException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.RunNotFound, ex.Message, ex);
        }
    }

    /// <summary>
    /// 请求停止一次计划运行：排队中的立即取消，执行中的发出取消请求，由执行器随后退出。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <exception cref="BgiExternalException">运行不存在（run_not_found）。</exception>
    public async Task StopRunAsync(string runId, CancellationToken cancellationToken)
    {
        try
        {
            await taskService.RequestCancelAsync(runId, cancellationToken).ConfigureAwait(false);
        }
        catch (KeyNotFoundException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.RunNotFound, ex.Message, ex);
        }
    }

    /// <summary>
    /// 查询各启用触发器最近一次处理结果。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>触发器处理结果。</returns>
    public Task<IReadOnlyList<BgiTaskTriggerStatusDto>> GetTriggerStatusesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<BgiTaskTriggerStatusDto> statuses = taskService.GetTriggerStatuses().Select(status => new BgiTaskTriggerStatusDto
        {
            PlanId = status.PlanId,
            TriggerId = status.TriggerId,
            TriggerActivatedAtUtc = status.TriggerActivatedAtUtc,
            Outcome = status.Outcome.ToString(),
            Message = status.Message,
            RunId = status.RunId,
            RunStatus = status.RunStatus?.ToString(),
            NextOccurrenceUtc = status.NextOccurrenceUtc
        }).ToArray();
        return Task.FromResult(statuses);
    }

    /// <summary>
    /// 手动触发一次计划热键；与真实按下热键使用相同的准入与忙碌策略。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="triggerId">热键触发器 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>触发处理结果。</returns>
    /// <exception cref="BgiExternalException">计划不存在（plan_not_found）、触发器不存在（trigger_not_found）、触发器不是热键（trigger_not_hotkey）或已停用（trigger_disabled）。</exception>
    public async Task<BgiPlanTriggerFireResultDto> FireHotkeyAsync(string planId, string triggerId,
        CancellationToken cancellationToken)
    {
        var plan = await LoadPlanOrThrowAsync(planId, cancellationToken).ConfigureAwait(false);

        // 1. 只允许触发已启用的热键触发器；定时触发器由日程自动提交，不能手动触发
        var trigger = plan.Triggers.FirstOrDefault(item => item.Id == triggerId)
                      ?? throw new BgiExternalException(BgiExternalErrorCodes.TriggerNotFound,
                          $"计划“{plan.Name}”没有触发器“{triggerId}”。");
        if (trigger.Kind != PuloniaTaskTriggerKind.Hotkey)
            throw new BgiExternalException(BgiExternalErrorCodes.TriggerNotHotkey,
                $"触发器“{trigger.DisplayText}”是定时触发器，由日程自动触发，不能手动触发。");
        if (!trigger.Enabled)
            throw new BgiExternalException(BgiExternalErrorCodes.TriggerDisabled,
                $"热键触发器“{trigger.Hotkey}”已停用，请先在 BetterGI 中启用。");

        // 2. 交给任务服务按忙碌策略提交；准备失败会记录在触发器状态中，不抛异常
        await taskService.FireHotkeyAsync(plan.Id, trigger.Id, cancellationToken).ConfigureAwait(false);

        // 3. 读取本次触发后的状态；配置版本不一致的旧反馈不返回
        var status = taskService.GetTriggerStatuses().FirstOrDefault(item =>
            item.PlanId == plan.Id && item.TriggerId == trigger.Id && item.TriggerActivatedAtUtc == trigger.ActivatedAtUtc);
        return new BgiPlanTriggerFireResultDto
        {
            PlanId = plan.Id,
            TriggerId = trigger.Id,
            Outcome = status?.Outcome.ToString(),
            Message = status?.Message,
            RunId = status?.RunId
        };
    }

    /// <summary>
    /// 读取计划；不存在时抛出找不到，ID 不合法或文件损坏时包装为可返回 400 的异常。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>计划。</returns>
    private async Task<PuloniaTaskPlan> LoadPlanOrThrowAsync(string planId, CancellationToken cancellationToken)
    {
        PuloniaTaskPlan? plan;
        try
        {
            plan = await store.LoadPlanAsync(planId, cancellationToken).ConfigureAwait(false);
        }
        catch (PuloniaTaskValidationException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, ex.Message, ex);
        }
        catch (JsonException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, $"计划“{planId}”的文件无法读取：{ex.Message}", ex);
        }
        return plan ?? throw new BgiExternalException(BgiExternalErrorCodes.PlanNotFound, $"计划“{planId}”不存在。");
    }

    /// <summary>
    /// 把任务服务抛出的计划校验错误转换为对外可读的无效请求异常。
    /// </summary>
    /// <typeparam name="T">返回类型。</typeparam>
    /// <param name="action">调用任务服务的操作。</param>
    /// <returns>操作结果。</returns>
    /// <exception cref="BgiExternalException">计划或请求校验失败（invalid_request）。</exception>
    private static async Task<T> RunValidationAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (PuloniaTaskValidationException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, ex.Message, ex);
        }
    }

    /// <summary>
    /// 构造提交或预览使用的任务请求；来源固定为外部访问。
    /// </summary>
    /// <param name="planId">计划 ID。</param>
    /// <param name="targetTaskId">可选的子树节点 ID。</param>
    /// <param name="startTaskAddress">可选的起始任务地址。</param>
    /// <returns>任务请求。</returns>
    private static PuloniaTaskRequest BuildRequest(string planId, string? targetTaskId, string? startTaskAddress) => new()
    {
        PlanId = planId,
        Source = ExternalSource,
        TargetTaskId = Normalize(targetTaskId),
        StartTaskAddress = Normalize(startTaskAddress)
    };

    /// <summary>
    /// 去除空白并把空白文字视为未填写。
    /// </summary>
    /// <param name="value">原始文字。</param>
    /// <returns>处理后的文字；未填写时为 null。</returns>
    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// 把计划整理成对外 DTO。
    /// </summary>
    /// <param name="plan">计划。</param>
    /// <returns>计划概要。</returns>
    private static BgiPlanDto ToDto(PuloniaTaskPlan plan) => new()
    {
        Id = plan.Id,
        Name = plan.Name,
        Description = plan.Description,
        Purpose = plan.Purpose.ToString(),
        Revision = plan.Revision,
        AccountId = plan.AccountId,
        CombatTeamId = plan.CombatTeamId,
        TaskCount = CountLeafTasks(plan.RootTask),
        Triggers = plan.Triggers.Select(trigger => new BgiPlanTriggerDto
        {
            Id = trigger.Id,
            Kind = trigger.Kind.ToString(),
            Enabled = trigger.Enabled,
            DisplayText = trigger.DisplayText,
            Cron = trigger.Kind == PuloniaTaskTriggerKind.Schedule ? trigger.Cron : null,
            Hotkey = trigger.Kind == PuloniaTaskTriggerKind.Hotkey ? trigger.Hotkey : null,
            TargetTaskId = trigger.TargetTaskId
        }).ToArray()
    };

    /// <summary>
    /// 统计计划内的叶子任务数量。
    /// </summary>
    /// <param name="task">任务树节点。</param>
    /// <returns>叶子任务数量。</returns>
    private static int CountLeafTasks(PuloniaTask task)
        => task.Children.Count == 0 ? 1 : task.Children.Sum(CountLeafTasks);

    /// <summary>
    /// 把运行视图整理成对外 DTO。
    /// </summary>
    /// <param name="view">运行视图。</param>
    /// <returns>运行状态与节点结果。</returns>
    private static BgiTaskRunDto ToDto(PuloniaTaskRunView view) => new()
    {
        RunId = view.RunId,
        PlanId = view.PlanId,
        PlanName = view.PlanName,
        Source = view.Source,
        TriggerId = view.TriggerId,
        TargetTaskId = view.TargetTaskId,
        StartTaskAddress = view.StartTaskAddress,
        State = view.Status.ToString(),
        IsActive = PuloniaTaskRunClassifier.IsActive(view.Status),
        Message = view.Message,
        CurrentTaskAddress = view.CurrentTaskAddress,
        AccountId = view.AccountId,
        SubmittedAt = view.SubmittedAt,
        StartedAt = view.StartedAt,
        FinishedAt = view.FinishedAt,
        Nodes = view.NodeResults.Select(node => new BgiTaskNodeResultDto
        {
            TaskAddress = node.TaskAddress,
            TaskName = node.TaskName,
            TaskType = node.TaskType,
            Attempt = node.Attempt,
            Status = node.Status.ToString(),
            Message = node.Message,
            StartedAt = node.StartedAt,
            FinishedAt = node.FinishedAt
        }).ToArray()
    };
}
