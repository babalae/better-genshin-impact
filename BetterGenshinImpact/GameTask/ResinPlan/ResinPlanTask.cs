using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.ResinPlan.Calendar;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.View.Pages.SoloTaskSettings;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;
using Microsoft.Extensions.Logging;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.ResinPlan;

/// <summary>
/// 体力计划：在一次运行中按固定顺序调度合成浓缩树脂、首领、秘境与剩余树脂承接，并汇总本次全部奖励。
/// 步骤由 <see cref="ResinPlanSchedule"/> 列出，与设置页的预览共用同一套规则；这里负责读取游戏状态、执行和记录。
/// 秘境默认沿用自动秘境的“根据提升指南选择秘境”，需求以游戏内养成计划为准；账号由一条龙负责。
/// </summary>
[SoloTaskInfo(TaskId, "体力计划", Description = "按体力用量依次调度合成浓缩、首领、提升指南养成与剩余树脂任务，并汇总本次全部奖励。",
    Group = "树脂与战斗", Order = 200, Scopes = SoloTaskScopes.Plan, OneDragonOrder = 2)]
[SoloTaskSettingsView(typeof(ResinPlanSettingsView), typeof(ResinPlanSettingsViewModel))]
public sealed class ResinPlanTask : ISoloTask<ResinPlanParam, ResinPlanData>
{
    /// <summary>独立任务稳定标识。</summary>
    public const string TaskId = "resin_plan";

    /// <summary>日志中使用的任务名。</summary>
    private const string TaskName = "体力计划";

    /// <summary>本次运行使用的运行环境。</summary>
    private readonly GameRuntime _runtime;

    /// <summary>配置根，传给各子任务。</summary>
    private readonly AllConfig _config;

    /// <summary>体力计划使用的服务器时间；调试时可以是模拟时间。</summary>
    private readonly ResinPlanClock _clock;

    /// <summary>活动日历；只在使用模拟时间时代替游戏活动页。</summary>
    private readonly ResinEventCalendarService _calendar;

    /// <summary>创建体力计划任务。</summary>
    /// <param name="runtime">本次运行使用的运行环境。</param>
    /// <param name="config">配置根。</param>
    /// <param name="clock">体力计划使用的服务器时间。</param>
    /// <param name="calendar">活动日历。</param>
    public ResinPlanTask(GameRuntime runtime, AllConfig config, ResinPlanClock clock, ResinEventCalendarService calendar)
    {
        _runtime = runtime;
        _config = config;
        _clock = clock;
        _calendar = calendar;
    }

    /// <summary>
    /// 按顺序执行各阶段并汇总结果。子任务失败或抛出业务异常时记录该阶段失败，回到主界面后继续后续阶段；
    /// 取消与运行环境停止直接向外抛出。
    /// </summary>
    /// <param name="param">体力计划参数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>参数无效或读不到树脂时返回失败；其余按阶段结果汇总，并附带全部奖励与阶段记录。</returns>
    public async Task<SoloTaskResult<ResinPlanData>> RunAsync(ResinPlanParam param, CancellationToken ct)
    {
        // 0. 参数校验：任何游戏操作之前确认参数可用
        if (Validate(param) is { } problem)
        {
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, problem);
        }

        var run = new ResinPlanRun(param.MaxResin);
        Logger.LogInformation("→ {Name} 开始：{Budget}", TaskName,
            param.MaxResin > 0 ? $"本次最多消耗 {param.MaxResin} 点树脂" : "使用全部原粹与浓缩树脂");

        // 1. 读取开始时的树脂；读不到时不消耗任何树脂
        var stock = await ReadStockAsync(ct);
        if (stock is null)
        {
            return ResinPlanResults.Failed(run.Data, ResinPlanReasons.ResinUnknown, "未能读取当前树脂数量，体力计划没有消耗树脂。");
        }

        run.Start(stock);

        // 2. 识别活动，结束后回到主界面；识别失败按没有活动处理
        run.Data.Events = await ReadEventsAsync(param, ct);
        var events = run.Data.Events is { Recognized: true } recognized ? recognized : null;
        if (!param.EventPriority && events?.Overflows.Count > 0)
        {
            Logger.LogInformation("{Name}：未开启优先满足活动，移涌活动不单独领取", TaskName);
        }

        // 3. 按排程依次执行：合成浓缩 → 活动 → 首领 → 秘境 → 剩余树脂
        var pauseTraining = false;
        foreach (var item in ResinPlanSchedule.Build(ResinPlanOptions.From(param), events))
        {
            if (item.OnlyWhenResinLeft && !HasResinLeft(run))
            {
                continue;
            }

            var step = run.AddStep(item);
            if (pauseTraining && item.PausedByBurst)
            {
                Skip(step, ResinPlanReasons.StygianBurst, ResinPlanReasons.BurstMessage(item.Name));
            }
            else if (item.SkipCode is { } skipCode)
            {
                Skip(step, skipCode, item.SkipMessage);
            }
            else if (item.Stage == ResinPlanStage.Craft)
            {
                await RunCraftAsync(param, run, step, item, ct);
            }
            else if (await PlanUsageAsync(run, step, item, ct) is { } usage)
            {
                await RunItemAsync(param, run, step, item, usage, ct);
                // 紊乱爆发期优先用掉体力后，暂停首领与秘境
                pauseTraining |= item is { Stage: ResinPlanStage.Event, Overflow: null } && !ShouldResumeAfterBurst(step);
            }
        }

        // 4. 汇总奖励与消耗
        var result = ResinPlanResults.Complete(run.Data);
        Logger.LogInformation("→ {Name} 结束：{Message}", TaskName, result.Message);
        return result;
    }

    /// <summary>校验参数取值范围。</summary>
    /// <param name="param">体力计划参数。</param>
    /// <returns>错误说明；合法时返回 null。</returns>
    internal static string? Validate(ResinPlanParam param)
    {
        if (param.MaxResin < 0)
        {
            return "体力用量不能为负数；0 表示使用全部树脂。";
        }

        if (param.CraftCondensedFirst && string.IsNullOrWhiteSpace(param.Craft.Country))
        {
            return "已开启优先合成浓缩树脂，但未选择合成台所在地区。";
        }

        return null;
    }

    /// <summary>
    /// 识别移涌活动与紊乱爆发期。开启优先满足活动时用于调度；危战开启时用于判断爆发期是否已结束；两者都关闭时不打开活动页。
    /// 调试时设置了模拟时间，游戏活动页不会跟着变化，因此改用活动日历。
    /// </summary>
    /// <param name="param">体力计划参数。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>活动识别结果；不需要识别时为 null。</returns>
    private async Task<ResinPlanEventReport?> ReadEventsAsync(ResinPlanParam param, CancellationToken ct)
    {
        if (!param.EventPriority && !param.Stygian.Enabled)
        {
            return null;
        }

        if (_clock.SimulatedTime is { } simulated)
        {
            Logger.LogWarning("{Name}：正在使用模拟时间 {Time:yyyy-MM-dd HH:mm}，活动按日历判断，不读取游戏活动页", TaskName, simulated);
            return (await _calendar.LoadAsync(ct)).CreateReport(simulated);
        }

        var report = await new ResinPlanEventDetector(_runtime).DetectAsync(ct);
        await SafeReturnMainUiAsync(ct);
        return report;
    }

    /// <summary>预算未用完，且最近一次读取仍能领奖；用于决定是否提示剩余树脂保留，树脂用完后不追加多余说明。</summary>
    /// <param name="run">运行状态。</param>
    /// <returns>还有可用树脂时返回 true。</returns>
    private static bool HasResinLeft(ResinPlanRun run)
        => run.Remaining is not < ResinPlanBudget.MinClaimPoints && run.Stock?.CanClaim != false;

    /// <summary>
    /// 紊乱爆发期的危战结束后，首领与秘境是否照常执行：危战发现爆发期已结束、失败，或勋望达到目标时照常执行。
    /// </summary>
    /// <param name="step">危战的执行记录。</param>
    /// <returns>照常执行时返回 true。</returns>
    private static bool ShouldResumeAfterBurst(ResinPlanStep step)
        => step.Kind == SoloTaskResultKind.Failed
           || step is { Kind: SoloTaskResultKind.Skipped, ReasonCode: AutoStygianOnslaughtTask.EventEndedReason }
           || step.Resin?.StopReason == ResinStopReason.TargetReached;

    /// <summary>按预算计算合成份数并合成浓缩树脂；合成是转换，不计入领奖消耗。</summary>
    /// <param name="param">体力计划参数。</param>
    /// <param name="run">运行状态。</param>
    /// <param name="step">本步记录。</param>
    /// <param name="item">合成步骤，包含为首领与移涌领取预留的原粹。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task RunCraftAsync(ResinPlanParam param, ResinPlanRun run, ResinPlanStep step, ResinPlanItem item, CancellationToken ct)
    {
        var stock = await GetStockAsync(run, ct);
        if (stock is null)
        {
            Skip(step, ResinPlanReasons.ResinUnknown, "未能读取当前树脂数量，不合成。");
            return;
        }

        if (stock.Condensed is null)
        {
            Skip(step, ResinPlanReasons.ResinUnknown, "浓缩树脂数量未识别，不合成。");
            return;
        }

        var count = ResinPlanBudget.CraftCount(run.Remaining, stock, item.OriginalReserve);
        if (count == 0)
        {
            Skip(step, ResinPlanReasons.CraftNotNeeded, ResinPlanReasons.CraftNotNeededMessage);
            return;
        }

        var craft = Clone(param.Craft);
        craft.CraftCount = count;
        craft.MinResinToKeep = 0;
        await ExecuteAsync(run, step, () => new GoToCraftingBenchTask(_runtime, _config), craft, ct);
    }

    /// <summary>按步骤调用对应的子任务。</summary>
    /// <param name="param">体力计划参数，提供子任务的队伍、策略等设置。</param>
    /// <param name="run">运行状态。</param>
    /// <param name="step">本步记录。</param>
    /// <param name="item">排程步骤。</param>
    /// <param name="usage">本步树脂设置。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task RunItemAsync(ResinPlanParam param, ResinPlanRun run, ResinPlanStep step, ResinPlanItem item,
        ResinUsage usage, CancellationToken ct)
    {
        switch (item.TaskId)
        {
            // 1. 首领：次数已按首领设置、剩余预算和原粹算好；不使用须臾、脆弱补充
            case AutoBossTask.TaskId:
            {
                var boss = Clone(param.Boss.Param);
                boss.ResinUsage = usage;
                boss.RewardRecognitionEnabled = true;
                boss.TargetItems = [];
                await ExecuteAsync(run, step, () => new AutoBossTask(_runtime, _config), boss, ct);
                return;
            }

            // 2. 幽境危战：紊乱爆发期与剩余树脂共用
            case AutoStygianOnslaughtTask.TaskId:
            {
                var stygian = BuildStygianParam(param.Stygian.Param, usage);
                if (item.Stage == ResinPlanStage.Event)
                {
                    // 勋望达到目标即停止，剩余预算回到首领与秘境；识别实现前不会提前停止
                    stygian.DirePrestigeTarget = StygianDirePrestigeReader.CommendationPrestige;
                }

                await ExecuteAsync(run, step, () => new AutoStygianOnslaughtTask(_runtime, _config), stygian, ct);
                return;
            }

            // 3. 地脉花：地脉移涌与剩余树脂共用
            case AutoLeyLineOutcropTask.TaskId:
            {
                var leyLine = BuildLeyLineParam(param.LeyLine.Param, usage);
                await ExecuteAsync(run, step, () => new AutoLeyLineOutcropTask(_runtime, _config), leyLine, ct);
                return;
            }

            // 4. 秘境：跟随培养计划时由提升指南选择，其余为指定秘境
            case AutoDomainTask.TaskId:
            {
                var domainName = item.DomainName;
                if (domainName.Length == 0 && item.Overflow?.Event == ResinPlanOverflowEvent.BlessingOverflow)
                {
                    // 祝圣移涌跟随培养计划：刷养成角色推荐圣遗物所在的秘境；确认有树脂可领后才读取提升指南，避免白跑一趟
                    domainName = await FindTrainingPlanArtifactDomainAsync(ct);
                    if (domainName.Length == 0)
                    {
                        Skip(step, ResinPlanReasons.EventDomainMissing,
                            "祝圣移涌跟随培养计划，但提升指南中没有圣遗物秘境：请先在游戏内把要培养圣遗物的角色加入养成计划，或在“活动双倍”中指定祝圣移涌秘境。");
                        return;
                    }

                    step.Target = domainName;
                }

                var domain = domainName.Length == 0
                    ? BuildTrainingDomainParam(param.Domain.Param, usage)
                    : BuildManualDomainParam(param.Domain.Param, domainName, item.DomainSunday, usage);
                await ExecuteAsync(run, step, () => new AutoDomainTask(_runtime, _config), domain, ct);
                return;
            }

            default:
                throw new InvalidOperationException($"体力计划没有对应的子任务：{item.TaskId}");
        }
    }

    /// <summary>
    /// 读取提升指南，取列表中第一个祝圣秘境（养成计划角色推荐圣遗物所在的秘境）；没有或读取失败时返回空字符串。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>祝圣秘境名；没有时为空字符串。</returns>
    private async Task<string> FindTrainingPlanArtifactDomainAsync(CancellationToken ct)
    {
        try
        {
            var domains = await new AutoDomainTask(_runtime, _config).ScanTrainingGuideArtifactDomainsAsync(ct);
            return domains.FirstOrDefault(ResinPlanSchedule.IsBlessDomain) ?? string.Empty;
        }
        catch (Exception e) when (e is not NormalEndException and not OperationCanceledException)
        {
            // 提升指南识别失败按“没有圣遗物秘境”处理，只跳过本次祝圣移涌
            Logger.LogWarning("{Name}：读取提升指南中的圣遗物秘境失败：{Message}", TaskName, e.Message);
            await SafeReturnMainUiAsync(ct);
            return string.Empty;
        }
    }

    /// <summary>生成提升指南养成的秘境参数：活动阶段的盛材移涌与秘境养成共用，只有树脂设置不同。</summary>
    /// <param name="source">节点中的自动秘境参数。</param>
    /// <param name="usage">本步树脂设置。</param>
    /// <returns>改写后的独立副本。</returns>
    private static AutoDomainParam BuildTrainingDomainParam(AutoDomainParam source, ResinUsage usage)
    {
        var domain = Clone(source);
        domain.DomainName = AutoDomainTask.TrainingGuideOption;
        domain.TrainingGuideCalculateRunsEnabled = true;
        domain.TrainingTargetsJson = null;
        // 备选秘境改到剩余树脂阶段执行，保证承接顺序固定
        domain.TrainingGuideFallbackDomainName = string.Empty;
        domain.TrainingGuideFallbackSundaySelectedValue = string.Empty;
        domain.RewardRecognitionEnabled = true;
        domain.TargetItems = [];
        domain.ResinUsage = usage;
        return domain;
    }

    /// <summary>生成指定秘境的参数：活动阶段指定的移涌活动秘境与剩余树脂的备选秘境共用，只有秘境与树脂设置不同。</summary>
    /// <param name="source">节点中的自动秘境参数。</param>
    /// <param name="domainName">要刷取的秘境名。</param>
    /// <param name="sundaySelectedValue">周日或限时全开时的奖励序号；空字符串表示使用游戏默认入口。</param>
    /// <param name="usage">本步树脂设置。</param>
    /// <returns>改写后的独立副本。</returns>
    private static AutoDomainParam BuildManualDomainParam(AutoDomainParam source, string domainName, string sundaySelectedValue,
        ResinUsage usage)
    {
        var domain = Clone(source);
        domain.DomainName = domainName;
        domain.SundaySelectedValue = sundaySelectedValue;
        domain.TrainingGuideCalculateRunsEnabled = false;
        domain.TrainingTargetsJson = null;
        domain.TrainingGuideFallbackDomainName = string.Empty;
        domain.RewardRecognitionEnabled = true;
        domain.TargetItems = [];
        domain.ResinUsage = usage;
        return domain;
    }

    /// <summary>生成地脉花参数：活动阶段的地脉移涌与剩余树脂的地脉花共用。</summary>
    /// <param name="source">节点中的地脉花参数。</param>
    /// <param name="usage">本步树脂设置。</param>
    /// <returns>改写后的独立副本。</returns>
    private static AutoLeyLineOutcropParam BuildLeyLineParam(AutoLeyLineOutcropParam source, ResinUsage usage)
    {
        var leyLine = Clone(source);
        leyLine.ResinUsage = usage;
        leyLine.TargetItems = [];
        return leyLine;
    }

    /// <summary>生成幽境危战参数：活动阶段的紊乱爆发期与剩余树脂的危战共用。</summary>
    /// <param name="source">节点中的幽境危战参数。</param>
    /// <param name="usage">本步树脂设置。</param>
    /// <returns>改写后的独立副本。</returns>
    private static AutoStygianOnslaughtParam BuildStygianParam(AutoStygianOnslaughtParam source, ResinUsage usage)
    {
        var stygian = Clone(source);
        stygian.ResinUsage = usage;
        return stygian;
    }

    /// <summary>
    /// 按剩余预算与最新持有量生成本步的树脂设置；不足领取一次时记录跳过原因并返回 null。
    /// </summary>
    /// <param name="run">运行状态。</param>
    /// <param name="step">本步记录。</param>
    /// <param name="item">排程步骤。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>树脂设置；本步跳过时为 null。</returns>
    private async Task<ResinUsage?> PlanUsageAsync(ResinPlanRun run, ResinPlanStep step, ResinPlanItem item, CancellationToken ct)
    {
        // 1. 预算已不足一次领取时不再读取树脂
        if (run.Remaining < item.RequiredPoints)
        {
            Skip(step, ResinPlanReasons.BudgetReached, ResinPlanReasons.BudgetReachedMessage);
            return null;
        }

        // 2. 子任务执行后重新读取持有量，避免按过期数量安排
        var stock = await GetStockAsync(run, ct);
        if (stock is null)
        {
            Skip(step, ResinPlanReasons.ResinUnknown, "未能读取当前树脂数量，跳过此步。");
            return null;
        }

        var usage = item.BuildUsage(run.Remaining, stock);
        if (usage is null)
        {
            // 读取持有量时可能补记了上一阶段用掉的点数，预算因此不足
            if (run.Remaining < item.RequiredPoints)
            {
                Skip(step, ResinPlanReasons.BudgetReached, ResinPlanReasons.BudgetReachedMessage);
            }
            else
            {
                Skip(step, SoloTaskReasons.ResinExhausted, ResinUsageText.Skipped);
            }

            return null;
        }

        if (item.Overflow is { } overflow)
        {
            Logger.LogInformation("{Name}：{Event}今日剩余双倍 {Doubles} 次，原粹 {Tier} 档领取 {Count} 次", TaskName,
                ResinPlanEventDetector.DisplayName(overflow.Event), ResinPlanSchedule.GetDoubles(overflow),
                usage.OriginalTier == OriginalResinTier.Only20 ? ResinPlanBudget.MinClaimPoints : ResinPlanBudget.OriginalHighTierPoints,
                usage.Counts.Original);
        }

        return usage;
    }

    /// <summary>
    /// 调用子任务并记录结果；子任务的业务异常记为本阶段失败并回到主界面，取消与运行环境停止向外抛出。
    /// 中途出错时，已经用掉的树脂照样计入预算。
    /// </summary>
    /// <param name="run">运行状态。</param>
    /// <param name="step">本阶段记录。</param>
    /// <param name="create">建立子任务；建立失败也按本阶段失败处理。</param>
    /// <param name="param">子任务参数。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task ExecuteAsync<TParam, TData>(ResinPlanRun run, ResinPlanStep step, Func<ISoloTask<TParam, TData>> create, TParam param,
        CancellationToken ct)
        where TParam : class, new()
        where TData : class
    {
        ISoloTask<TParam, TData>? task = null;
        step.Executed = true;
        run.MarkStockStale();
        Logger.LogInformation("{Name}：开始{Step}", TaskName, step.Name);
        try
        {
            task = create();
            var result = await task.ExecuteAsync(param, ct);
            step.Kind = result.Kind;
            step.ReasonCode = result.ReasonCode;
            step.Message = result.Message;
            switch (result.Data)
            {
                case ResinClaimData claim:
                    step.Resin = claim.Resin;
                    step.Rewards = claim.Rewards;
                    break;
                case CraftCondensedResinData craft:
                    step.CraftedCount = craft.CraftedCount;
                    break;
            }
        }
        catch (Exception e) when (e is not NormalEndException and not OperationCanceledException)
        {
            // 业务异常只结束本阶段；后续阶段从主界面重新开始
            step.Kind = SoloTaskResultKind.Failed;
            step.ReasonCode = ResinPlanReasons.TaskException;
            step.Message = e.Message;
            Logger.LogWarning("{Name}：{Step}异常结束：{Message}", TaskName, step.Name, e.Message);
            await SafeReturnMainUiAsync(ct);
        }

        // 没有带回报告的结束方式（异常、提前中止），从任务的记账中取得已经用掉的树脂
        if (step.Resin is null && task is IResinClaimTask { Claims: { HasConsumed: true } claims })
        {
            step.Resin = claims.BuildReport(ResinStopReason.Interrupted);
        }

        run.Complete(step);
        Logger.LogInformation("{Name}：{Step}结束：{Message}", TaskName, step.Name, step.Message);
    }

    /// <summary>标记阶段在开始前跳过。</summary>
    /// <param name="step">阶段记录。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="message">跳过原因。</param>
    private static void Skip(ResinPlanStep step, string reasonCode, string message)
    {
        step.Kind = SoloTaskResultKind.Skipped;
        step.ReasonCode = reasonCode;
        step.Message = message;
        Logger.LogInformation("{Name}：跳过{Step}：{Message}", TaskName, step.Name, message);
    }

    /// <summary>返回最新持有量；子任务执行后才重新读取。</summary>
    /// <param name="run">运行状态。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>持有量；读取失败时为 null。</returns>
    private async Task<ResinPlanStock?> GetStockAsync(ResinPlanRun run, CancellationToken ct)
    {
        if (!run.StockStale && run.Stock is { } cached)
        {
            return cached;
        }

        var stock = await ReadStockAsync(ct);
        if (stock is not null && run.UpdateStock(stock) is > 0 and var missing)
        {
            Logger.LogWarning("{Name}：上一步出错前还用掉了 {Points} 点树脂，已计入本次用量", TaskName, missing);
        }

        return stock;
    }

    /// <summary>
    /// 打开大地图读取顶栏的原粹与浓缩树脂，结束后回到主界面。
    /// 浓缩树脂为 0 时游戏不显示图标；只有图标已匹配但数量识别失败时，浓缩数量记为未知。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>持有量；原粹识别失败时为 null。</returns>
    private async Task<ResinPlanStock?> ReadStockAsync(CancellationToken ct)
    {
        try
        {
            await new ReturnMainUiTask(_runtime).Start(ct);
            await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct).OpenBigMapUi();
            // 打开地图后等待界面稳定再截图，避免读到切换过程中的旧帧
            await _runtime.Delay(300, ct);
            using var capture = _runtime.CaptureToRectArea();
            if (ResinRecognition.RecognizeInBigMapTopBar(capture) is not { } resin)
            {
                Logger.LogWarning("{Name}：大地图原粹树脂识别失败", TaskName);
                return null;
            }

            int? condensed = resin.Condensed ?? (resin.CondensedIconRect is null ? 0 : null);
            Logger.LogInformation("{Name}：原粹树脂 {Current}/{Max}，浓缩树脂 {Condensed}", TaskName,
                resin.Current, resin.Max, condensed?.ToString() ?? "数量未识别");
            return new ResinPlanStock(resin.Current, resin.Max, condensed);
        }
        catch (Exception e) when (e is not NormalEndException and not OperationCanceledException)
        {
            Logger.LogWarning("{Name}：读取树脂失败：{Message}", TaskName, e.Message);
            return null;
        }
        finally
        {
            await SafeReturnMainUiAsync(ct);
        }
    }

    /// <summary>回到主界面；失败只记录日志，不影响后续阶段的判断。</summary>
    /// <param name="ct">取消令牌。</param>
    private async Task SafeReturnMainUiAsync(CancellationToken ct)
    {
        try
        {
            await new ReturnMainUiTask(_runtime).Start(ct);
        }
        catch (Exception e) when (e is not NormalEndException and not OperationCanceledException)
        {
            Logger.LogDebug(e, "{Name}：回到主界面失败", TaskName);
        }
    }

    /// <summary>按统一 JSON 约定复制参数，子任务的改写不影响原参数。</summary>
    /// <param name="value">原参数。</param>
    /// <returns>独立副本。</returns>
    private static T Clone<T>(T value) where T : class => SoloTaskJson.Deserialize<T>(SoloTaskJson.Serialize(value));
}
