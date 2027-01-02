using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.Common.Resin;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.BgiVision;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recorder;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Notification;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using BetterGenshinImpact.View.Pages.SoloTaskSettings;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;

namespace BetterGenshinImpact.GameTask.AutoBoss;

/// <summary>
/// 自动首领讨伐独立任务，负责按配置前往 Boss、执行战斗策略、领取征讨之花奖励并处理重定位。
/// </summary>
[SoloTaskInfo(TaskId, "自动首领讨伐", Group = "树脂与战斗", Order = 220)]
[SoloTaskSettingsView(typeof(AutoBossSettingsView), typeof(AutoBossSettingsViewModel))]
public class AutoBossTask : ISoloTask<AutoBossParam, ResinClaimData>, IResinClaimTask
{
    /// <summary>本任务支持的树脂使用方式、种类、档位及默认设置。</summary>
    public static ResinUsageCapability ResinCapability => ResinCapabilities.Boss;

    /// <summary>首领讨伐支持的战斗策略与打法。</summary>
    public static CombatSetupCapability CombatCapability => CombatCapabilities.Boss;

    /// <summary>
    /// 任务稳定标识。
    /// </summary>
    public const string TaskId = "auto_boss";

    /// <summary>当前首领对应的传送锚点未解锁，无法通过冒险之证传送。</summary>
    public const string WaypointLockedReason = "boss_waypoint_locked";

    /// <summary>
    /// 日志与通知中使用的任务名称。
    /// </summary>
    private const string TaskName = "自动首领讨伐";

    /// <summary>冒险之证传送落地阈值：小地图位置与路线首个路径点的游戏坐标距离小于该值时判定到达。</summary>
    private const double RouteStartArriveDistance = 10;

    private readonly ILogger<AutoBossTask> _logger = App.GetLogger<AutoBossTask>();

    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根，由创建方传入
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 本次运行的任务参数，在 <see cref="RunAsync"/> 开头赋值
    /// </summary>
    private AutoBossParam _taskParam = null!;

    /// <summary>
    /// 本次运行的队伍、策略和打法，在 <see cref="Initialize"/> 中赋值
    /// </summary>
    private CombatSetup _combat = new();

    /// <summary>
    /// TXT 战斗策略解析结果；使用 JSON/键鼠策略时为 null
    /// </summary>
    private CombatScriptBag? _combatScriptBag;

    /// <summary>
    /// 由统一入口执行的 JSON/键鼠策略路径；文本策略时为 null
    /// </summary>
    private string? _entryCombatStrategyPath;
    private readonly ReturnMainUiTask _returnMainUiTask;
    private readonly Dictionary<string, int> _rewardSummary = new();
    private SwitchPartyTask? _switchPartyTask;
    private CancellationToken _ct;

    /// <summary>本次运行的视觉定位页面，绑定当前任务取消令牌。</summary>
    private BvPage _page = null!;
    /// <summary>首领领奖及战前补充的统一记账，领奖只记录原粹。</summary>
    private ResinClaimSelector _selector = null!;

    /// <inheritdoc />
    public ResinClaimSelector? Claims => _selector;
    /// <summary>本次结束原因，区分战前不足、领奖不足和未找到使用选项。</summary>
    private ResinStopReason _stopReason;
    /// <summary>是否已经开始首领战斗，首次预检不足时返回跳过；同时用于决定任务结束后是否执行终局传送。</summary>
    private bool _hasBattled;

    /// <summary>材料目标是否已全部达成。</summary>
    private bool _itemStopReached;

    /// <summary>冒险之证-讨伐页树脂图标区域。</summary>
    private Rect _resinIconRect;

    /// <summary>上一轮领奖后记录、在下次树脂检查通过后执行的下一轮就位动作。</summary>
    private enum PostRewardAction
    {
        /// <summary>无待执行动作。</summary>
        None,
        /// <summary>树脂检查通过后就近回到首领附近继续讨伐。</summary>
        RepositionAfterFight,
        /// <summary>树脂检查通过后返回七天神像，再通过冒险之证传送。</summary>
        ReturnToStatue
    }

    private static readonly TimeSpan OriginalResinRecoveryInterval = TimeSpan.FromMinutes(8);

    /// <summary>
    /// 本运行环境的素材缩放比例
    /// </summary>
    private double AssetScale => _runtime.SystemInfo.AssetScale;

    /// <summary>
    /// 按本运行环境的画面尺寸加载 AutoBoss 素材
    /// </summary>
    /// <param name="objectName">素材名称</param>
    private RecognitionObject LoadRecognitionObject(string objectName)
    {
        return LoadRecognitionObject("AutoBoss", objectName);
    }

    /// <summary>
    /// 按本运行环境的画面尺寸加载指定功能的素材
    /// </summary>
    /// <param name="taskName">素材所属功能</param>
    /// <param name="objectName">素材名称</param>
    private RecognitionObject LoadRecognitionObject(string taskName, string objectName)
    {
        var captureRect = _runtime.SystemInfo.ScaleMax1080PCaptureRect;
        return RecognitionAssets.Get(taskName, objectName, captureRect.Width, captureRect.Height);
    }

    /// <summary>
    /// 按当前捕获分辨率加载首领头像模板图片，由 <see cref="GameTaskManager"/> 处理分辨率目录回退和缩放。
    /// </summary>
    /// <param name="iconPath">相对 AutoBoss 图片资源目录的图标路径。</param>
    /// <returns>已按当前捕获分辨率缩放好的模板图片。</returns>
    private Mat LoadBossIconTemplate(string iconPath)
    {
        var captureRect = _runtime.SystemInfo.ScaleMax1080PCaptureRect;
        return GameTaskManager.LoadAssetImage("AutoBoss", iconPath, captureRect.Width, captureRect.Height);
    }

    /// <summary>
    /// 使用已加载的首领头像模板创建冒险之证列表中的头像模板识别对象。
    /// </summary>
    /// <param name="iconTemplate">已按当前捕获分辨率加载的首领头像模板图片。</param>
    /// <returns>首领头像模板识别对象。</returns>
    private RecognitionObject LoadBossIconRO(Mat iconTemplate)
    {
        var recognitionObject = RecognitionObject.TemplateMatch(iconTemplate);
        recognitionObject.RegionOfInterest = ScaleRect(430, 274, 504, 612);
        recognitionObject.Threshold = 0.8;
        return recognitionObject;
    }

    /// <summary>
    /// 按比例缩放首领头像模板，用于匹配选中放大的首领头像。
    /// </summary>
    /// <param name="iconTemplate">已按当前捕获分辨率加载的首领头像模板图片。</param>
    /// <param name="scale">缩放比例。</param>
    /// <returns>缩放后的模板图片，由调用方负责释放。</returns>
    private static Mat ResizeBossIconTemplate(Mat iconTemplate, double scale)
    {
        var size = new Size(
            (int)Math.Round(iconTemplate.Width * scale),
            (int)Math.Round(iconTemplate.Height * scale));
        var resized = new Mat();
        Cv2.Resize(iconTemplate, resized, size, 0, 0, InterpolationFlags.Linear);
        return resized;
    }

    /// <summary>
    /// 获取冒险之证中使用的首领显示名，未单独配置时回退到首领名称。
    /// </summary>
    /// <param name="entry">当前 Boss 的清单条目。</param>
    /// <returns>冒险之证中显示的首领名称。</returns>
    private static string GetBossAdventurerHandbookName(AutoBossRouteEntry entry)
    {
        return string.IsNullOrWhiteSpace(entry.HandbookName) ? entry.Name : entry.HandbookName;
    }

    private sealed record OriginalResinInfo(int Count, int Limit);

    /// <summary>首领战前补充选项；种类用于消耗记账，模板及面板流程沿用原实现。</summary>
    private sealed record SupplementalResinOption(ResinKind Kind, string Name, RecognitionObject Template);

    /// <summary>
    /// 创建自动首领讨伐任务。业务参数在 <see cref="RunAsync"/> 中传入。
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境。</param>
    /// <param name="config">配置根。</param>
    public AutoBossTask(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _config = config;
        _returnMainUiTask = new ReturnMainUiTask(runtime);
    }

    /// <summary>
    /// 运行自动首领讨伐任务，包含参数校验、分辨率校验、死亡重试和最终输入状态释放。
    /// 参数无效或策略不存在时返回失败结果；流程正常结束返回未确认结果并附带奖励汇总；取消时抛出 OperationCanceledException。
    /// </summary>
    /// <param name="param">自动首领讨伐参数，包含 Boss、队伍、战斗策略、讨伐次数和补充树脂开关。</param>
    /// <param name="ct">任务取消令牌。</param>
    /// <returns>任务结果，数据为本次识别到的奖励汇总。</returns>
    public async Task<SoloTaskResult<ResinClaimData>> RunAsync(AutoBossParam param, CancellationToken ct)
    {
        _taskParam = param;
        _ct = ct;
        _page = new BvPage(_runtime, _ct);
        _rewardSummary.Clear();
        _itemStopReached = false;
        if (param.ResinUsage.Validate(ResinCapability) is { } problem)
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, problem);
        _selector = new ResinClaimSelector(param.ResinUsage, ResinCapability);
        _stopReason = ResinStopReason.NoUsableOption;
        _hasBattled = false;

        // 1. 业务参数校验，可预见的参数问题直接返回失败结果
        var failure = ValidateParam(param, _runtime) ?? Initialize(param);
        if (failure != null)
        {
            _logger.LogError("{Name}：{Msg}", TaskName, failure.Message);
            return failure;
        }

        if (_taskParam.TargetItems.Count > 0)
        {
            _logger.LogInformation("{Name}：材料目标 {Targets}，达到后提前结束", TaskName,
                string.Join("，", _taskParam.TargetItems.Select(x => $"{x.ItemName}×{x.TargetCount}")));
        }

        // 2. 运行环境校验：路线资源与分辨率
        ValidateRouteFiles();
        LogScreenResolution();

        Notify.Event("AutoBoss").Success($"{TaskName}启动");
        try
        {
            var retryCount = 0;
            while (true)
            {
                try
                {
                    await RunBossLoop();
                    break;
                }
                catch (SoloTaskAbortException e) when (e.Result.ReasonCode == WaypointLockedReason)
                {
                    return SoloTaskResult.Failed(WaypointLockedReason, e.Result.Message);
                }
                catch (RetryException e) when (retryCount < _taskParam.ReviveRetryCount)
                {
                    retryCount++;
                    _logger.LogWarning("{Name}：第 {Retry}/{MaxRetry} 次重试当前首领讨伐，原因：{Reason}", TaskName, retryCount, _taskParam.ReviveRetryCount, e.Message);
                    await _runtime.Delay(2000, _ct);
                }
                catch (RetryException e)
                {
                    _logger.LogWarning("{Name}：当前首领讨伐重试次数已达上限 {MaxRetry}，结束任务，原因：{Reason}", TaskName, _taskParam.ReviveRetryCount, e.Message);
                    throw;
                }
            }
        }
        finally
        {
            InputHub.ReleaseAll();
            InputHub.Foreground.Mouse.LeftButtonUp();
            Notify.Event("AutoBoss").Success($"{TaskName}结束");
        }

        // 讨伐次数或材料目标任一达成都按目标完成结算并返回成功；树脂不足等提前结束按未确认结束返回，并附带奖励汇总。
        return ResinClaimResults.Complete(_selector,
            _selector.IsTargetReached || _itemStopReached ? ResinStopReason.TargetReached : _stopReason,
            "首领讨伐流程已结束", _hasBattled, RewardSummary.From(_rewardSummary), _itemStopReached);
    }

    /// <summary>
    /// 按本次参数确定战斗设置，用 <see cref="CombatStrategyResolver"/> 解析策略并选择战斗引擎。
    /// </summary>
    /// <param name="param">本次运行的任务参数。</param>
    /// <returns>策略不存在或不受支持时返回失败结果；成功返回 null。</returns>
    private SoloTaskResult? Initialize(AutoBossParam param)
    {
        _combatScriptBag = null;
        _entryCombatStrategyPath = null;

        // 1. 确定战斗设置并按任务能力校验（例如首领讨伐不支持自动连招）
        _combat = param.ResolveCombat();
        if (_combat.Validate(CombatCapability) is { } problem)
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, problem);

        // 2. 解析策略：任务计划保存的是策略名，旧入口和 JS 传入的可能是路径
        var strategy = CombatStrategyResolver.Parse(_combat.Strategy);
        if (!strategy.Exists)
            return SoloTaskResult.Failed(SoloTaskReasons.StrategyNotFound, $"战斗策略不存在：{_combat.Strategy}");
        var strategyPath = strategy.Path;
        _logger.LogInformation("{Name}：{Combat}", TaskName, CombatSetupText.Summary(_combat));

        // 3. 按策略类型选择战斗引擎：统一入口（JSON、键鼠）/ TXT
        if (strategy.Kind is not (CombatStrategyKind.Txt or CombatStrategyKind.AutoSelect))
        {
            _entryCombatStrategyPath = strategyPath;
            _logger.LogInformation("自动首领讨伐：使用统一战斗入口执行所选策略");
        }
        else
        {
            _combatScriptBag = CombatScriptParser.ReadAndParse(strategyPath);
        }

        return null;
    }

    /// <summary>
    /// 执行完整讨伐循环
    /// </summary>
    private async Task RunBossLoop()
    {
        // 1. 准备：回到主界面并按配置切换队伍。
        await Prepare();

        // 记录上一轮领奖后待执行的下一轮就位动作，首轮没有待执行动作。
        var pendingAction = PostRewardAction.None;
        while (ShouldContinueBeforeRound())
        {
            _ct.ThrowIfCancellationRequested();
            _logger.LogInformation("{Name}：开始第 {Round} 次讨伐 {Boss}", TaskName, _selector.ClaimCount + 1, _taskParam.BossName);

            // 2. 通过冒险之证检查树脂；不足且补充失败时结束任务。
            await _returnMainUiTask.Start(_ct);
            if (!await EnsureResinInHandbookAsync())
            {
                _stopReason = ResinStopReason.ResinExhausted;
                _logger.LogInformation("{Name}：原粹树脂不足或补充失败，结束任务", TaskName);
                // 结束任务前退出冒险之证/补充面板，回到主界面。
                await _returnMainUiTask.Start(_ct);
                break;
            }

            // 3. 就位：根据上一轮领奖后记录的动作回到首领附近；此处只处理位置，不执行战斗。
            if (pendingAction == PostRewardAction.RepositionAfterFight)
            {
                // 3.1 关闭冒险之证，按战后重定位策略回到首领附近。
                await _returnMainUiTask.Start(_ct);
                await RepositionAfterFight();
            }
            else
            {
                if (pendingAction == PostRewardAction.ReturnToStatue)
                {
                    // 3.2 关闭冒险之证并返回七天神像，再重新打开冒险之证。
                    await _returnMainUiTask.Start(_ct);
                    _logger.LogInformation("{Name}：返回七天神像", TaskName);
                    await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, _ct).TpToStatueOfTheSeven();
                    await _runtime.Delay(3000, _ct);
                    await _returnMainUiTask.Start(_ct);
                    await OpenHandbookAsync();
                }

                // 3.3 冒险之证已打开（首轮、补充树脂后或刚从七天神像返回），传送并执行路线寻路。
                await SelectBossAndTeleportAsync();
                await RunApproach(GetBossRouteEntry());
            }

            //4.开始战斗
            _hasBattled = true;
            await RunAutoFight();

            //5.寻路到征讨之花
            await NavigateToReward();

            //6.交互征讨之花
            var rewardSuccess = await TakeReward();
            if (!rewardSuccess)
            {
                _logger.LogInformation("{Name}：原粹树脂不足或无法领取奖励，结束任务", TaskName);
                break;
            }

            _taskParam.RewardClaimedCallback?.Invoke();

            // 7. 战后是否回七天神像
            pendingAction = _taskParam.ReturnToStatueAfterEachRound
                ? PostRewardAction.ReturnToStatue
                : PostRewardAction.RepositionAfterFight;
        }

        // 仅当本次运行已进入过战斗、角色可能停在首领附近时才做终局传送；
        // 首次树脂预检不足等未发生战斗的情况无需传送。
        if (_hasBattled)
        {
            try
            {
                await TeleportToBossAtEndAsync();
            }
            catch (Exception e) when (e is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogWarning(e, "{Name}：任务结束后传送失败，不影响本次任务结果", TaskName);
            }
        }
    }

    /// <summary>
    /// 任务正常结束时通过冒险之证传送到当前首领附近传送点。
    /// </summary>
    private async Task TeleportToBossAtEndAsync()
    {
        await _returnMainUiTask.Start(_ct);
        await OpenHandbookAsync();
        await SelectBossAndTeleportAsync();
        _logger.LogInformation("{Name}：任务结束，传送到附近传送点", TaskName);
    }

    /// <summary>
    /// 判断本轮开始前是否还有继续讨伐的次数：树脂设置目标未达成且材料目标未达成时继续。
    /// </summary>
    private bool ShouldContinueBeforeRound()
    {
        return !_selector.IsTargetReached && !_itemStopReached;
    }

    /// <summary>
    /// 打开冒险之证并切到讨伐页，等待右上角树脂图标出现。
    /// </summary>
    private async Task OpenHandbookAsync()
    {
        var handbookLocator = _page.Locator(LoadRecognitionObject("AdventurerHandbook"));
        var resinLocator = _page.Locator(LoadRecognitionObject("AdventurerHandbookResin"));
        // 未识别到冒险之证时每 1 秒按一次 F1，打开后停止按键并切换到讨伐页。
        await _page.Flow()
            .Do((Action)(() => InputHub.Foreground.SimulateAction(GIActions.OpenAdventurerHandbook)))
            .WithRetryInterval(1000)
            .Until(handbookLocator)
            .Click(294, 539)// 点击讨伐标签页
            .Until(resinLocator)
            .Run();
    }

    /// <summary>
    /// 通过冒险之证预检原粹树脂；不足时最多补充一个树脂，成功后保持冒险之证打开直接继续。
    /// </summary>
    /// <returns>树脂足够（或预检失败交由领奖兜底）时返回 true；确认不足且补充失败时返回 false。</returns>
    private async Task<bool> EnsureResinInHandbookAsync()
    {
        OriginalResinInfo resin;
        try
        {
            await OpenHandbookAsync();

            var resinLocator = _page.Locator(LoadRecognitionObject("AdventurerHandbookResin"));
            var resinRegions = await resinLocator.WaitFor();
            var resinRegion = resinRegions[0];
            _resinIconRect = new Rect(resinRegion.X, resinRegion.Y, resinRegion.Width, resinRegion.Height);
            var detailRect = GetResinDetailRect(_resinIconRect);
            await _page.Flow()
                .WaitUntil(resinLocator)
                .Click()
                .UntilAnyText(new[] { "全部恢复", "原粹树脂已完全恢复" }, detailRect)
                .Run();

            resin = ReadOriginalResinInfoFromHandbookDetail();
        }
        catch (Exception e) when (e is not OperationCanceledException and not NormalEndException)
        {
            _logger.LogWarning("{Name}：战前原粹树脂预检失败，将继续通过领奖界面兜底，原因：{Reason}", TaskName, e.Message);
            return true;
        }

        if (resin.Count >= 40)
        {
            return true;
        }

        _logger.LogInformation("{Name}：当前原粹树脂 {Count}/{Limit}，不足以领取首领奖励", TaskName, resin.Count, resin.Limit);
        if (_selector.ReplenishKinds.Count == 0)
        {
            _logger.LogInformation("{Name}：未开启可用的补充树脂，停止讨伐", TaskName);
            return false;
        }

        if (await TryUseSupplementalResinOnce())
        {
            return true;
        }

        _logger.LogInformation("{Name}：补充树脂未成功，停止讨伐", TaskName);
        return false;
    }

    /// <summary>
    /// 读取当前冒险之证树脂详情弹窗并反推当前原粹树脂。
    /// </summary>
    /// <returns>当前树脂与上限。</returns>
    /// <exception cref="FormatException">树脂数量或全部恢复时间 OCR 失败时抛出。</exception>
    private OriginalResinInfo ReadOriginalResinInfoFromHandbookDetail()
    {
        var detailRect = GetResinDetailRect(_resinIconRect);
        using var capture = _runtime.CaptureToRectArea();
        var resinLimit = RecognizeOriginalResinLimit(capture, _resinIconRect);
        var fullRecoveryTime = RecognizeFullRecoveryTime(capture, detailRect);
        var missingResin = (int)Math.Ceiling(fullRecoveryTime.TotalSeconds / OriginalResinRecoveryInterval.TotalSeconds);
        if (missingResin > resinLimit)
        {
            throw new InvalidOperationException($"计算缺失树脂 {missingResin} 超过树脂上限 {resinLimit}");
        }

        var originalResin = new OriginalResinInfo(resinLimit - missingResin, resinLimit);
        _logger.LogInformation("{Name}：剩余树脂 {Count}", TaskName, originalResin.Count);
        return originalResin;
    }

    /// <summary>
    /// 根据冒险之证树脂图标位置计算详情弹窗的 OCR 区域。
    /// </summary>
    /// <param name="resinIconRect">树脂图标区域。</param>
    /// <returns>详情弹窗区域。</returns>
    private Rect GetResinDetailRect(Rect resinIconRect)
    {
        return new Rect(
            resinIconRect.Left - ScaleX(13),
            resinIconRect.Bottom + ScaleY(29),
            ScaleX(220),
            ScaleY(150));
    }

    /// <summary>
    /// 按树脂图标右侧 OCR 区域读取当前/上限文本，并取数字串最后三位作为树脂上限。
    /// </summary>
    private int RecognizeOriginalResinLimit(ImageRegion capture, Rect resinIconRect)
    {
        // 数量文本位于树脂图标右侧，垂直方向与图标居中。
        var countHeight = ScaleY(24);
        var countTop = resinIconRect.Top + Math.Max(0, (resinIconRect.Height - countHeight) / 2);
        var countRect = new Rect(resinIconRect.Right + ScaleX(25), countTop, ScaleX(120), countHeight);
        using var countRegion = capture.DeriveCrop(countRect);
        var countText = OcrFactory.Paddle.OcrWithoutDetector(countRegion.SrcMat);
        var digits = Regex.Replace(StringUtils.ConvertFullWidthNumToHalfWidth(countText), @"\D", "");
        if (digits.Length < 3)
        {
            throw new FormatException($"原粹树脂上限 OCR 失败：{countText}");
        }

        var limitText = digits[^3..];
        if (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out var resinLimit) || resinLimit <= 0)
        {
            throw new FormatException($"原粹树脂上限解析失败：{countText}");
        }

        _logger.LogDebug("{Name}：原粹树脂上限 OCR：{Text} -> {Limit}", TaskName, countText, resinLimit);
        return resinLimit;
    }

    /// <summary>
    /// 读取树脂详情弹窗中的全部恢复时间；已完全恢复时返回零时长。
    /// </summary>
    private TimeSpan RecognizeFullRecoveryTime(ImageRegion capture, Rect detailRect)
    {
        using var detailRegion = capture.DeriveCrop(detailRect);
        var result = OcrFactory.Paddle.OcrResult(detailRegion.SrcMat);
        var text = string.Concat(result.Regions
            .OrderBy(region => region.Rect.Center.Y)
            .ThenBy(region => region.Rect.Center.X)
            .Select(region => region.Text));
        var normalizedText = NormalizeRecoveryText(text);
        _logger.LogDebug("{Name}：原粹树脂恢复详情 OCR：{Text}", TaskName, normalizedText);

        return ExtractFullRecoveryTime(normalizedText);
    }

    private static string NormalizeRecoveryText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var normalized = StringUtils.ConvertFullWidthNumToHalfWidth(text).Replace('：', ':');
        return Regex.Replace(normalized, @"\s+", "");
    }

    /// <summary>
    /// 从树脂详情 OCR 文本中提取“全部恢复”时间；已完全恢复时返回零时长。
    /// </summary>
    /// <param name="text">归一化后的树脂详情 OCR 文本。</param>
    /// <returns>全部恢复所需时长。</returns>
    private TimeSpan ExtractFullRecoveryTime(string text)
    {
        if (text.Contains("原粹树脂已完全恢复", StringComparison.Ordinal))
        {
            return TimeSpan.Zero;
        }

        var fullRecoveryMatch = Regex.Match(text, $"全部恢复(?<time>\\d{{1,3}}:\\d{{2}}:\\d{{2}})");
        if (fullRecoveryMatch.Success)
        {
            return ParseRecoveryTime(fullRecoveryMatch.Groups["time"].Value);
        }

        var timeMatches = Regex.Matches(text, @"\d{1,3}:\d{2}:\d{2}");
        if (timeMatches.Count == 0)
        {
            throw new FormatException($"未识别到全部恢复时间：{text}");
        }

        return ParseRecoveryTime(timeMatches[timeMatches.Count - 1].Value);
    }

    private static TimeSpan ParseRecoveryTime(string timeText)
    {
        var parts = timeText.Split(':');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || minutes < 0
            || minutes > 59
            || seconds < 0
            || seconds > 59)
        {
            throw new FormatException($"树脂恢复时间格式无效：{timeText}");
        }

        return new TimeSpan(hours, minutes, seconds);
    }

    /// <summary>
    /// 在当前冒险之证讨伐页尝试使用一个须臾或脆弱树脂补充原粹树脂，并记录消耗。
    /// </summary>
    /// <returns>成功使用一个补充树脂时返回 true；无法补充或使用失败时返回 false。</returns>
    private async Task<bool> TryUseSupplementalResinOnce()
    {
        if (!await TryOpenResinSupplementPane())
        {
            return false;
        }

        var unavailableResins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var resin in BuildSupplementalResinOptions())
        {
            if (unavailableResins.Contains(resin.Name))
            {
                continue;
            }

            if (!await TrySelectSupplementalResin(resin))
            {
                unavailableResins.Add(resin.Name);
                continue;
            }

            if (!await TryUseSelectedSupplementalResin(resin))
            {
                return false;
            }

            _selector.RecordConsumed(resin.Kind, 1);
            _logger.LogInformation("{Name}：已使用 1 个{ResinName}补充原粹树脂", TaskName, resin.Name);
            await _runtime.Delay(800, _ct);
            return true;
        }

        _logger.LogInformation("{Name}：未找到可用的须臾树脂或脆弱树脂", TaskName);
        return false;
    }

    /// <summary>按选择器提供的须臾、脆弱顺序建立战前补充选项，不将补充视为领奖。</summary>
    private List<SupplementalResinOption> BuildSupplementalResinOptions()
    {
        return _selector.ReplenishKinds.Select(kind => new SupplementalResinOption(kind,
            ResinUsageText.DisplayName(kind), LoadRecognitionObject(kind == ResinKind.Transient
                ? "TransientResinInSupplementPane" : "FragileResinInSupplementPane"))).ToList();
    }

    /// <summary>
    /// 打开“补充原粹树脂”面板；面板未打开时点击冒险之证顶栏的“+”按钮。
    /// </summary>
    /// <returns>成功打开补充面板时返回 true。</returns>
    private async Task<bool> TryOpenResinSupplementPane()
    {
        var titleRect = ScaleRect(834, 247, 256, 60);
        var titleLocator = _page.Locator("补充原粹树脂", titleRect).WithRetryInterval(300);
        if ((await titleLocator.TryWaitFor(500)).Count > 0)
        {
            return true;
        }

        var openButtonLocator = _page.Locator(LoadRecognitionObject("OpenResinSupplementPaneButton"))
            // 冒险之证顶栏的树脂显示区含原粹树脂图标、数量与追加补充的“+”按钮
            .WithRoi(ScaleRect(1288, 177, 315, 52))
            .WithRetryInterval(300);

        try
        {
            await titleLocator
                .WithRetryAction(_ =>
                {
                    var buttons = openButtonLocator.FindAll();
                    if (buttons.Count > 0)
                    {
                        buttons[0].Click();
                    }
                })
                .WaitFor(5000);
            return true;
        }
        catch (TimeoutException e)
        {
            _logger.LogWarning("{Name}：未能打开补充原粹树脂面板，原因：{Reason}", TaskName, e.Message);
            return false;
        }
    }

    /// <summary>
    /// 在补充树脂面板中选择指定树脂并等待选中文本出现。
    /// </summary>
    /// <param name="resin">待选择的树脂选项。</param>
    /// <returns>成功选中该树脂时返回 true。</returns>
    private async Task<bool> TrySelectSupplementalResin(SupplementalResinOption resin)
    {
        var iconLocator = _page.Locator(resin.Template)
            .WithRoi(ScaleRect(644, 378, 620, 192))
            .WithRetryInterval(300);

        var icons = await iconLocator.TryWaitFor(1500);
        if (icons.Count == 0)
        {
            _logger.LogInformation("{Name}：补充面板未找到{ResinName}图标，视为不可用", TaskName, resin.Name);
            return false;
        }

        icons[0].Click();
        try
        {
            await _page.Locator(resin.Name, ScaleRect(906, 587, 110, 31))
                .WithRetryInterval(300)
                .WithRetryAction(_ =>
                {
                    var currentIcons = iconLocator.FindAll();
                    if (currentIcons.Count > 0)
                    {
                        currentIcons[0].Click();
                    }
                })
                .WaitFor(3000);
            return true;
        }
        catch (TimeoutException e)
        {
            _logger.LogWarning("{Name}：未能确认已选中{ResinName}，原因：{Reason}", TaskName, resin.Name, e.Message);
            return false;
        }
    }

    /// <summary>
    /// 通过 OCR 定位补充面板与快捷使用面板中的“使用”按钮并点击，直到出现“获得”弹窗并点击关闭。
    /// 快捷使用面板默认数量即为 1，不 OCR 或调整数量。
    /// </summary>
    /// <param name="resin">待使用的补充树脂选项。</param>
    /// <returns>成功使用一个补充树脂时返回 true。</returns>
    private async Task<bool> TryUseSelectedSupplementalResin(SupplementalResinOption resin)
    {
        var useRect = ScaleRect(1120, 700, 140, 160); //补充原粹树脂与快捷使用面板中的“使用”按钮共用ROI
        var quickUseRect = ScaleRect(875, 269, 184, 63); //快捷使用面板中的“快捷使用”标题ROI
        var obtainRect = ScaleRect(850, 240, 200, 100); //获得体力弹窗中的“获得”文字ROI
        try
        {
            await _page.Flow()
                .WaitUntilText("使用", useRect)
                .Click()
                .UntilText("快捷使用", quickUseRect)
                .WaitUntilText("使用", useRect)
                .Click()
                .UntilText("获得", obtainRect)
                .Click()
                .UntilDisappear(_page.Locator("获得", obtainRect))
                .Run();
        }
        catch (InvalidOperationException e) when (e.InnerException is TimeoutException)
        {
            _logger.LogWarning("{Name}：补充{ResinName}失败，原因：{Reason}", TaskName, resin.Name, e.InnerException.Message);
            return false;
        }

        await _runtime.Delay(500, _ct);
        return true;
    }

    /// <summary>
    /// 根据当前队伍匹配战斗脚本，并切换到脚本中的首个角色。
    /// </summary>
    /// <param name="combatScenes">已初始化的战斗场景。</param>
    /// <returns>匹配到的战斗指令列表。</returns>
    /// <exception cref="Exception">没有可用战斗脚本时抛出。</exception>
    private List<CombatCommand> FindCombatScriptAndSwitchAvatar(CombatScenes combatScenes)
    {
        var combatCommands = _combatScriptBag.FindCombatScript(combatScenes.GetAvatars());
        if (combatCommands.Count == 0)
        {
            throw new Exception("没有可用战斗脚本");
        }

        var avatar = combatScenes.SelectAvatar(combatCommands[0].Name);
        avatar?.SwitchWithoutCts();
        _runtime.Sleep(200, _ct);
        return combatCommands;
    }

    /// <summary>
    /// 使用所选自动战斗策略执行首领战斗，并复用自动战斗的结束检测。
    /// </summary>
    private async Task RunAutoFight()
    {
        _logger.LogInformation("{Name}：执行战斗策略", TaskName);

        if (_entryCombatStrategyPath != null)
        {
            await StartEntryFight();
        }
        else
        {
            var combatScenes = CombatScenes.GetCombatScenesWithRetry(_runtime, _config);
            FindCombatScriptAndSwitchAvatar(combatScenes);

            var taskParam = BuildAutoFightParamForBoss();
            SoloTaskResult<NoData>? fightResult = null;
            try
            {
                // 组合调用使用 RunAsync，保留子任务异常向外传播的语义
                fightResult = await new AutoFightEntryTask(_runtime, _config).RunAsync(taskParam, _ct);
            }
            catch (NormalEndException e)
            {
                _logger.LogInformation("战斗操作中断：{Msg}", e.Message);
            }
            finally
            {
                combatScenes.AfterTask();
            }

            // 原来战斗任务的业务失败以异常形式中断首领讨伐，现在以结果返回，同样中断并携带子任务的失败原因
            if (fightResult is { Kind: SoloTaskResultKind.Failed })
            {
                _logger.LogWarning("{Name}：战斗任务失败：{Msg}", TaskName, fightResult.Message);
                throw new SoloTaskAbortException(new SoloTaskResult(fightResult.Kind, fightResult.Message, fightResult.ReasonCode));
            }
        }
    }

    /// <summary>
    /// JSON/键鼠策略战斗入口：委托给AutoFightEntryTask，由其自身处理战斗结束检测，
    /// 抑制战后拾取逻辑。
    /// </summary>
    private async Task StartEntryFight()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ct);

        var jsonParam = BuildAutoFightParamForBoss();

        var jsonTask = new AutoFightEntryTask(_runtime, _config);

        try
        {
            // 组合调用使用 RunAsync；JSON 战斗原来吞掉异常只记日志，失败结果同样只记日志
            var result = await jsonTask.RunAsync(jsonParam, cts.Token);
            if (result.Kind == SoloTaskResultKind.Failed)
            {
                _logger.LogWarning("JSON/键鼠战斗任务失败：{Msg}", result.Message);
            }
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested) { throw; }
        catch (RetryException) { throw; }
        catch (NormalEndException e)
        {
            _logger.LogInformation("战斗操作中断：{Msg}", e.Message);
        }
        catch (Exception e)
        {
            _logger.LogWarning("JSON/键鼠战斗任务异常：{Msg}", e.Message);
        }
    }

    /// <summary>
    /// 构造 AutoBoss 专用自动战斗参数：复用战斗检测配置，但不执行任何战后拾取；全部策略类型共用。
    /// </summary>
    private AutoFightParam BuildAutoFightParamForBoss()
    {
        // 参数显式提供战斗配置时使用它，否则沿用全局自动战斗配置
        return AutoFightParamFactory.Create(_combat, _taskParam.FightConfig ?? _config.AutoFightConfig,
            CombatFinishMode.SelfDetect, _taskParam.Timeout);
    }

    /// <summary>
    /// 校验自动首领讨伐的业务参数：Boss、讨伐次数、补充树脂开关、重试次数和战斗超时。
    /// </summary>
    /// <param name="param">本次运行的任务参数。</param>
    /// <returns>参数无效时返回失败结果；有效时返回 null。</returns>
    private static SoloTaskResult? ValidateParam(AutoBossParam param, GameRuntime runtime)
    {
        if (string.IsNullOrWhiteSpace(param.BossName))
        {
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, "请选择首领。");
        }

        if (!AutoBossData.IsSupportedBoss(param.BossName))
        {
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, $"暂不支持首领：{param.BossName}");
        }

        if (param.ReviveRetryCount < 0)
        {
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, "角色死亡后重试次数不能小于 0");
        }

        // 树脂方式、次数和补充开关由任务入口按能力统一校验。

        if (param.Timeout < 1)
        {
            return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, "战斗超时必须大于 0 秒");
        }

        if (param.TargetItems.Count > 0)
        {
            if (!TargetItemCatalog.Instance.TryGetBossProfile(param.BossName, out var profile))
            {
                return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, $"当前首领没有奖励数据：{param.BossName}");
            }

            try
            {
                TargetItemCatalog.Instance.ValidateBossSettings(profile, param.TargetItems);
                RewardResultRecognizer.Instance.EnsureSupported(runtime);
            }
            catch (Exception e) when (e is TargetItemConfigurationException or InvalidOperationException)
            {
                return SoloTaskResult.Failed(SoloTaskReasons.InvalidParameter, e.Message);
            }
        }

        return null;
    }

    /// <summary>
    /// 校验当前首领启动任务前必须存在的路线文件。
    /// </summary>
    /// <exception cref="FileNotFoundException">必需路线文件不存在时抛出。</exception>
    private void ValidateRouteFiles()
    {
        var entry = GetBossRouteEntry();
        try
        {
            using var _ = LoadBossIconTemplate(entry.Icon);
        }
        catch (FileNotFoundException e)
        {
            throw new FileNotFoundException($"未找到冒险之证首领图标：{entry.Icon}", e);
        }

        try
        {
            _ = LoadRecognitionObject("BossSelectionArrow");
        }
        catch (FileNotFoundException e)
        {
            throw new FileNotFoundException("未找到冒险之证选中箭头模板：boss_selection_arrow.png", e);
        }

        foreach (var route in AutoBossRouteCatalog.EnumerateRouteFiles(entry))
        {
            if (!AutoBossAssets.Exists(route))
            {
                throw new FileNotFoundException($"未找到首领路线文件：{route}", AutoBossAssets.ResolvePath(route));
            }
        }
    }

    /// <summary>
    /// 校验当前游戏窗口是否满足自动首领讨伐所需的 16:9 分辨率。
    /// </summary>
    /// <exception cref="Exception">游戏窗口不是 16:9 时抛出。</exception>
    private void LogScreenResolution()
    {
        var gameScreenSize = _runtime.Window.Viewport;
        if (gameScreenSize.Width * 9 != gameScreenSize.Height * 16)
        {
            _logger.LogError("游戏窗口分辨率不是 16:9 ！当前分辨率为 {Width}x{Height}", gameScreenSize.Width, gameScreenSize.Height);
            throw new Exception("游戏窗口分辨率不是 16:9");
        }

        if (gameScreenSize.Width < 1920 || gameScreenSize.Height < 1080)
        {
            Logger.LogWarning("游戏窗口分辨率小于 1920x1080 ！当前分辨率为 {Width}x{Height} , 小于 1920x1080 的分辨率的游戏可能无法正常使用自动首领功能 !",
                gameScreenSize.Width, gameScreenSize.Height);
        }
    }

    /// <summary>
    /// 回到主界面并按配置尝试切换到指定队伍。
    /// </summary>
    private async Task Prepare()
    {
        await _returnMainUiTask.Start(_ct);

        if (string.IsNullOrWhiteSpace(_combat.PartyName))
        {
            return;
        }

        _logger.LogInformation("{Name}：切换队伍 {TeamName}", TaskName, _combat.PartyName);
        _switchPartyTask ??= new SwitchPartyTask(_runtime);
        var success = await _switchPartyTask.Start(_combat.PartyName, _ct);
        if (!success)
        {
            throw new InvalidOperationException($"切换队伍失败：{_combat.PartyName}");
        }
    }

    /// <summary>
    /// 在冒险之证讨伐页选择当前首领并传送，等待传送落地。
    /// </summary>
    private async Task SelectBossAndTeleportAsync()
    {
        if (!IsTargetBossSelected())
        {
            //讨伐页下拉菜单ROI
            var optionRect = ScaleRect(393, 227, 78, 284);

            // 打开讨伐页下拉栏点击“首领”选项，再长按首领列表顶部重置列表。
            await _page.Flow()
                .Click(423, 202)
                .UntilText("首领", optionRect)
                .Click()
                .UntilDisappear(_page.Locator("首领", optionRect))
                .KeepPress(959, 282, 1500)
                .Wait(200)
                .Run();
            await FindAndClickBossIconAsync();
        }

        //大地图BOSS菜单操作按钮ROI
        var teleportRect = ScaleRect(1500, 980, 370, 60);
        await _page.Flow()
            .DoubleClick(1402, 835) //讨伐页“前往”按钮，避免已在追踪状态单击不会跳转大地图，所以使用双击
            .UntilAnyText(new[] { "传送并追踪", "追踪", "停止追踪" }, teleportRect)
            .Do((Action)(() => HandleBossMapButtonState(teleportRect)))
            .WithRetryInterval(300)
            .UntilText("传送并追踪", teleportRect)
            .Click()
            .UntilDisappear(_page.Locator("传送并追踪", teleportRect))
            .Run();

        await WaitForHandbookTeleportArrivalAsync();
    }

    /// <summary>
    /// 处理大地图首领操作按钮的过渡状态：停止追踪时点击一次，仅追踪时判定传送锚点未解锁。
    /// </summary>
    /// <param name="teleportRect">按钮区域。</param>
    private void HandleBossMapButtonState(Rect teleportRect)
    {
        // 三个按钮文案都包含“追踪”，单次定位结果用于区分当前状态。
        var button = _page.Locator("追踪", teleportRect).FindAll().FirstOrDefault();
        if (button == null)
        {
            return;
        }

        if (button.Text.Contains("停止追踪", StringComparison.Ordinal))
        {
            button.Click();
            return;
        }

        if (string.Equals(button.Text, "追踪", StringComparison.Ordinal))
        {
            var bossName = GetBossAdventurerHandbookName(GetBossRouteEntry());
            var message = $"首领「{bossName}」对应的传送锚点未解锁，无法传送";
            _logger.LogError("{Name}：{Msg}", TaskName, message);
            throw new SoloTaskAbortException(SoloTaskResult.Failed(WaypointLockedReason, message));
        }
    }

    /// <summary>
    /// 在首领列表中查找目标首领图标，点击并确认选中。
    /// </summary>
    /// <exception cref="RetryException">5 秒内未识别到选中箭头时抛出。</exception>
    private async Task FindAndClickBossIconAsync()
    {
        var entry = GetBossRouteEntry();
        var handbookName = GetBossAdventurerHandbookName(entry);
        //尝试滚动页数 = 首领总数/每页12，向上取整
        var maxScrollAttempts =
            (AutoBossRouteCatalog.SupportedBossNames.Count + 3 + 12 - 1) / 12;
        using var iconTemplate = LoadBossIconTemplate(entry.Icon);
        // 选中的首领头像会放大约 1.1 倍，使用常规与放大两套模板依次匹配两种状态。
        using var enlargedIconTemplate = ResizeBossIconTemplate(iconTemplate, 1.1);
        var bossIconRO = LoadBossIconRO(iconTemplate);
        var bossIconEnlargedRO = LoadBossIconRO(enlargedIconTemplate);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                _ct.ThrowIfCancellationRequested();
                using var capture = _runtime.CaptureToRectArea();
                using var region = FindBossIcon(capture, bossIconRO, bossIconEnlargedRO);
                if (region.IsExist())
                {
                    // 点击首领图标后等待其头像上方出现选中箭头，确认点击已生效；超时则视为失败。
                    var selectionStopwatch = Stopwatch.StartNew();
                    while (selectionStopwatch.ElapsedMilliseconds < 5000)
                    {
                        _ct.ThrowIfCancellationRequested();
                        region.Click();
                        await _runtime.Delay(300, _ct);
                        if (IsBossSelectionArrowVisible(region))
                        {
                            _logger.LogDebug("{Name}：首领列表匹配到首领图标并确认选中 {Boss}", TaskName, handbookName);
                            return;
                        }
                    }

                    throw new RetryException($"5 秒内未识别到选中箭头，未能确认已选中首领 {handbookName}");
                }

                if (attempt >= maxScrollAttempts)
                {
                    throw new InvalidOperationException($"冒险之证首领列表中未找到首领 {handbookName}");
                }

                _logger.LogDebug("{Name}：首领列表未匹配到 {Boss}，第 {Attempt}/{Max} 次向下滚动",
                    TaskName, handbookName, attempt + 1, maxScrollAttempts);
                await ScrollBossListDownAsync();
                await _runtime.Delay(200, _ct);
            }
        }
        finally
        {
            // TemplateMatch 会额外生成灰度模板，需与原图一并释放。
            bossIconRO.TemplateImageGreyMat?.Dispose();
            bossIconEnlargedRO.TemplateImageGreyMat?.Dispose();
        }
    }

    /// <summary>
    /// 依次用常规比例与选中放大比例的首领图标模板查找首领图标。
    /// </summary>
    /// <param name="capture">当前游戏截图。</param>
    /// <param name="bossIconRO">常规比例的首领图标识别对象。</param>
    /// <param name="enlargedBossIconRO">选中放大比例的首领图标识别对象。</param>
    /// <returns>命中的首领图标区域；都未命中时返回不存在的区域。</returns>
    private static Region FindBossIcon(ImageRegion capture, RecognitionObject bossIconRO, RecognitionObject enlargedBossIconRO)
    {
        var region = capture.Find(bossIconRO);
        if (region.IsExist())
        {
            return region;
        }

        region.Dispose();
        return capture.Find(enlargedBossIconRO);
    }

    /// <summary>
    /// 将鼠标移到首领列表并向下滚动一页
    /// </summary>
    private async Task ScrollBossListDownAsync()
    {
        _runtime.GameRegion1080PPosMove(682, 580);
        await _runtime.Delay(50, _ct);
        for (var i = 0; i < 27; i++)
        {
            InputHub.Foreground.Mouse.VerticalScroll(-1);
            await _runtime.Delay(1, _ct);
        }

        _runtime.GameRegion1080PPosMove(1300, 500);
    }

    /// <summary>
    /// 计算被点击首领图标上方用于模板匹配选中箭头的局部区域。
    /// 箭头会在选中的首领头像上方上下浮动，因此横向左右各扩展 0.5 倍图标宽度，
    /// 纵向顶部向上扩展 3 倍图标高度、底部与图标底部对齐。
    /// </summary>
    /// <param name="bossIconRegion">已识别的首领图标位置。</param>
    /// <returns>选中箭头模板匹配区域；裁剪后无有效区域时返回空矩形。</returns>
    private Rect GetBossSelectionArrowRoi(Region bossIconRegion)
    {
        var captureRect = _runtime.SystemInfo.ScaleMax1080PCaptureRect;
        var left = (int)Math.Round(bossIconRegion.X - bossIconRegion.Width * 0.5);
        var right = (int)Math.Round(bossIconRegion.X + bossIconRegion.Width * 1.5);
        var top = bossIconRegion.Y - bossIconRegion.Height * 3;
        var bottom = bossIconRegion.Y + bossIconRegion.Height;
        left = Math.Max(0, left);
        top = Math.Max(0, top);
        right = Math.Min(captureRect.Width, right);
        bottom = Math.Min(captureRect.Height, bottom);
        var width = right - left;
        var height = bottom - top;
        return width > 0 && height > 0 ? new Rect(left, top, width, height) : default;
    }

    /// <summary>
    /// 判断被点击首领图标上方是否出现选中箭头。
    /// 选中箭头模板作为通用识别资源配置在 Recognition.json 中，仅 ROI 按首领图标位置动态设置。
    /// </summary>
    /// <param name="bossIconRegion">已识别的首领图标位置。</param>
    /// <returns>匹配到选中箭头时返回 true。</returns>
    private bool IsBossSelectionArrowVisible(Region bossIconRegion)
    {
        var arrowRoi = GetBossSelectionArrowRoi(bossIconRegion);      
        return _page.Locator(LoadRecognitionObject("BossSelectionArrow")).WithRoi(arrowRoi).IsExist();
    }

    /// <summary>
    /// 判断当前冒险之证已选中的首领是否为目标首领（仅用于筛选前的标题 OCR 精确校验）。
    /// </summary>
    private bool IsTargetBossSelected()
    {
        using var capture = _runtime.CaptureToRectArea();
        // 冒险之证讨伐页选中首领后，右侧该区域只显示首领名称，整块 ROI 做一次 OCR 即可。
        var roi = ScaleRect(1021, 244, 528, 63);
        using var title = capture.Find(RecognitionObject.Ocr(roi));
        return title.IsExist() && IsBossNameMatch(title.Text, GetBossAdventurerHandbookName(GetBossRouteEntry()));
    }

    /// <summary>
    /// 判断 OCR 文本与预期首领名归一化后是否精确相等。
    /// </summary>
    private static bool IsBossNameMatch(string ocrText, string expectedName)
    {
        var source = NormalizeBossName(ocrText);
        var target = NormalizeBossName(expectedName);
        return source.Length > 0 && string.Equals(source, target, StringComparison.Ordinal);
    }

    /// <summary>
    /// 只保留字母和数字，去除空白、标点、括号及其他符号。
    /// </summary>
    private static string NormalizeBossName(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return new string(text.Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>
    /// 等待冒险之证传送落地：主界面出现且小地图位置接近当前路线首个路径点；键鼠路线只要求回到主界面，因为落点无法正确识别位置采用的键鼠寻路。
    /// </summary>
    private async Task WaitForHandbookTeleportArrivalAsync()
    {
        var entry = GetBossRouteEntry();
        var isKeyMouseApproach = HasKeyMouseApproach(entry);
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < 30000)
        {
            _ct.ThrowIfCancellationRequested();
            using var capture = _runtime.CaptureToRectArea();
            if (!Bv.IsInMainUi(capture))
            {
                await _runtime.Delay(100, _ct);
                continue;
            }

            if (isKeyMouseApproach)
            {
                _logger.LogInformation("{Name}：传送完成", TaskName);
                return;
            }

            if (await WaitForRouteStartPositionAsync())
            {
                _logger.LogInformation("{Name}：传送完成且已接近路线起点", TaskName);
                return;
            }
        }

        throw new TimeoutException("等待冒险之证传送完成超时");
    }

    /// <summary>
    /// 判断当前首领是否为键鼠路线首领。
    /// </summary>
    private static bool HasKeyMouseApproach(AutoBossRouteEntry entry)
    {
        return entry.Approach.Any(step =>
            AutoBossStepType.KeyMouse.Equals(step.Type, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 等待小地图位置接近当前寻路路线的第一个路径点，最多等待 5 秒。
    /// </summary>
    private async Task<bool> WaitForRouteStartPositionAsync()
    {
        var routePath = GetBossRouteEntry().LastPathingFile();
        var pathingTask = AutoBossAssets.LoadPathingTask(routePath)
                          ?? throw new Exception($"路径文件解析失败：{routePath}");
        var firstPosition = pathingTask.Positions.FirstOrDefault()
                            ?? throw new Exception($"路径文件缺少路径点：{routePath}");
        var mapName = pathingTask.Info.MapName;
        var matchingMethod = pathingTask.Info.MapMatchMethod;
        var map = MapManager.GetMap(mapName, matchingMethod);
        Navigation.WarmUp(matchingMethod);
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < 5000)
        {
            _ct.ThrowIfCancellationRequested();
            await _runtime.Delay(150, _ct);
            using var capture = _runtime.CaptureToRectArea();
            if (!Bv.IsInMainUi(capture))
            {
                continue;
            }

            var position = Navigation.GetPositionStable(capture, mapName, matchingMethod);
            if (!IsValidMiniMapPosition(position))
            {
                continue;
            }

            var gamePosition = map.ConvertImageCoordinatesToGenshinMapCoordinates(position);
            if (gamePosition is not { } currentPosition)
            {
                continue;
            }

            var distance = Navigation.GetDistance(firstPosition, currentPosition);
            _logger.LogDebug("{Name}：小地图位置 ({X:F1},{Y:F1})，距离路线起点 {Distance:F1}", TaskName,
                currentPosition.X, currentPosition.Y, distance);
            if (distance < RouteStartArriveDistance)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 判断小地图坐标是否为有效非零坐标。
    /// </summary>
    private static bool IsValidMiniMapPosition(Point2f position)
    {
        return float.IsFinite(position.X)
               && float.IsFinite(position.Y)
               && (position.X != 0 || position.Y != 0);
    }

    /// <summary>
    /// 顺序执行清单中的前往步骤：地图追踪走寻路，键鼠步骤走宏回放。
    /// </summary>
    /// <param name="entry">当前 Boss 的清单条目。</param>
    private async Task RunApproach(AutoBossRouteEntry entry)
    {
        for (var i = 0; i < entry.Approach.Count; i++)
        {
            var step = entry.Approach[i];
            if (AutoBossStepType.Pathing.Equals(step.Type, StringComparison.OrdinalIgnoreCase))
            {
                await RunPathingFile(step.File);
            }
            else if (AutoBossStepType.KeyMouse.Equals(step.Type, StringComparison.OrdinalIgnoreCase))
            {
                await RunKeyMouseFile(step.File);
            }
            else
            {
                throw new Exception($"首领 {_taskParam.BossName} 的第 {i + 1} 个前往步骤类型无效：{step.Type}");
            }
        }
    }

    /// <summary>
    /// 取当前 Boss 的清单条目。
    /// </summary>
    /// <returns>当前 Boss 的清单条目。</returns>
    private AutoBossRouteEntry GetBossRouteEntry()
    {
        return AutoBossRouteCatalog.Find(_taskParam.BossName)!;
    }

    /// <summary>
    /// 加载并执行清单中的寻路路线。
    /// </summary>
    /// <param name="routePath">相对 AutoBoss 资源根目录的路线路径。</param>
    private async Task RunPathingFile(string routePath)
    {
        await _returnMainUiTask.Start(_ct);
        var task = AutoBossAssets.LoadPathingTask(routePath) ?? throw new Exception($"路径文件解析失败：{routePath}");
        await RunPathingTask(task);
    }

    /// <summary>
    /// 使用自动首领讨伐的队伍配置执行寻路任务。
    /// </summary>
    /// <param name="task">已经解析好的寻路任务。</param>
    private async Task RunPathingTask(PathingTask task)
    {
        var executor = new PathExecutor(_runtime, _config, _ct)
        {
            PartyConfig = BuildPathingPartyConfig()
        };
        // 首领流程保留原有后续识别和战斗判定，本次寻路结果不替代业务判断。
        _ = await executor.Pathing(task);
    }

    /// <summary>
    /// 构建首领路线执行时使用的队伍配置，禁止寻路过程自动切队和自动战斗。
    /// </summary>
    /// <returns>寻路任务队伍配置。</returns>
    private static PathingPartyConfig BuildPathingPartyConfig()
    {
        var partyConfig = PathingPartyConfig.BuildDefault();
        partyConfig.SkipPartySwitch = true;
        partyConfig.AutoFightEnabled = false;
        return partyConfig;
    }

    /// <summary>
    /// 执行清单中的键鼠宏路线文件。
    /// </summary>
    /// <param name="routePath">相对 AutoBoss 资源根目录的键鼠宏路径。</param>
    private async Task RunKeyMouseFile(string routePath)
    {
        await _returnMainUiTask.Start(_ct);
        var json = AutoBossAssets.ReadText(routePath);
        await KeyMouseMacroPlayer.PlayMacro(_runtime, json, _ct, false);
    }

    /// <summary>
    /// 战斗结束后通过模板和 OCR 寻找“接触征讨之花”，并控制角色移动到可交互范围。
    /// 寻花开始 3 秒内未发现征讨之花图标或交互提示时，视为战斗未成功并抛出 <see cref="RetryException"/>。
    /// </summary>
    /// <exception cref="TimeoutException">长时间无法找到或靠近征讨之花时抛出。</exception>
    /// <exception cref="RetryException">3 秒内未发现征讨之花迹象时抛出。</exception>
    private async Task NavigateToReward()
    {
        _logger.LogInformation("{Name}：开始寻找征讨之花", TaskName);

        using var navigationCts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var page = new BvPage(_runtime, navigationCts.Token);

        var navigationStopwatch = Stopwatch.StartNew();
        var navigationTimeout = TimeSpan.FromSeconds(20);
        // 转视角或提示监测任务发现征讨之花图标/交互提示后置位，用于 3 秒内判断战斗是否成功。
        var flowerDetected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adjustCameraTask = AdjustRewardCameraTask(page, navigationCts, flowerDetected);
        var moveToRewardTask = MoveToRewardTask(page, navigationCts);
        var monitorRewardPromptTask = MonitorRewardPromptTask(page, navigationCts, flowerDetected);

        try
        {
            while (true)
            {
                _ct.ThrowIfCancellationRequested();
                if (navigationStopwatch.Elapsed >= navigationTimeout)
                {
                    throw new TimeoutException("超时未找到征讨之花领奖界面");
                }

                var completedTask = await Task.WhenAny(Task.Delay(500, _ct),adjustCameraTask,moveToRewardTask,monitorRewardPromptTask);

                if (completedTask == monitorRewardPromptTask)
                {
                    await monitorRewardPromptTask;
                    _logger.LogInformation("{Name}：已进入征讨之花领奖界面", TaskName);
                    return;
                }

                if (completedTask == adjustCameraTask || completedTask == moveToRewardTask)
                {
                    navigationCts.Cancel();
                    await completedTask;
                    throw new TimeoutException("前往征讨之花任务异常结束");
                }

                // 前 3 秒内既没有征讨之花图标也没有交互/领奖提示，视为战斗未成功，交由外层重试当前首领。
                if (!flowerDetected.Task.IsCompleted && navigationStopwatch.Elapsed >= TimeSpan.FromSeconds(3))
                {
                    _logger.LogWarning("{Name}：寻花开始 3 秒内未发现征讨之花图标或交互提示，视为战斗未成功，重试当前首领讨伐", TaskName);
                    throw new RetryException("未识别到征讨之花，视为战斗未成功");
                }
            }
        }
        finally
        {
            navigationCts.Cancel();
            try
            {
                await Task.WhenAll(adjustCameraTask, moveToRewardTask, monitorRewardPromptTask);
            }
            catch
            {
                // The main loop observes task failures; shutdown also cancels background tasks.
            }

            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
            InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyUp);
            InputHub.Foreground.SimulateAction(GIActions.MoveRight, KeyType.KeyUp);
        }
    }

    private bool HasRewardInteractionPrompt(BvPage page)
    {
        var rewardRect = ScaleRect(1210, 300, 200, 400);
        return page.Ocr(rewardRect).Any(region => region.Text.Contains("接触征讨之花", StringComparison.Ordinal));
    }

    private bool HasRewardPanelPrompt(BvPage page)
    {
        var rewardPanelRect = ScaleRect(850, 740, 250, 35);
        return page.Ocr(rewardPanelRect).Any(region =>
            region.Text.Contains("使用原粹树脂", StringComparison.Ordinal)
            || region.Text.Contains("补充原粹树脂", StringComparison.Ordinal));
    }

    private async Task MonitorRewardPromptTask(BvPage page, CancellationTokenSource navigationCts, TaskCompletionSource<bool> flowerDetected)
    {
        var ct = navigationCts.Token;
        var lastInteractAt = DateTime.MinValue;

        while (!ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();

            if (HasRewardPanelPrompt(page))
            {
                flowerDetected.TrySetResult(true);
                return;
            }

            if (HasRewardInteractionPrompt(page))
            {
                flowerDetected.TrySetResult(true);
                if (DateTime.UtcNow - lastInteractAt >= TimeSpan.FromMilliseconds(300))
                {
                    InputHub.Foreground.SimulateAction(GIActions.PickUpOrInteract);
                    lastInteractAt = DateTime.UtcNow;
                }
            }

            await _runtime.Delay(300, ct);
        }
    }

    private async Task AdjustRewardCameraTask(BvPage page, CancellationTokenSource navigationCts, TaskCompletionSource<bool> flowerDetected)
    {
        var ct = navigationCts.Token;
        var captureRect = _runtime.SystemInfo.ScaleMax1080PCaptureRect;
        //将图标控制在屏幕中间，大约截图宽度的45%-55%之间
        var minTargetX = captureRect.Width * 0.45;
        var maxTargetX = captureRect.Width * 0.55;
        var centerX = captureRect.Width / 2.0;
        var halfHeight = captureRect.Height / 2.0;

        while (!ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            var boxRegions = page.Locator(LoadRecognitionObject("RewardBox")).FindAll();
            if (boxRegions.Count < 1)
            {
                _logger.LogWarning("{Name}：未找到征讨之花图标，调整视角重试", TaskName);
                InputHub.Foreground.Mouse.MoveMouseBy(ScaleX(200), 0);
                await _runtime.Delay(250, ct);
                continue;
            }

            flowerDetected.TrySetResult(true);
            var icon = boxRegions[0];

            if (icon.Y > halfHeight)
            {
                InputHub.Foreground.Mouse.MoveMouseBy(0, (int)Math.Round(halfHeight));
                await _runtime.Delay(125, ct);
                InputHub.Foreground.Mouse.MoveMouseBy((int)Math.Round(centerX), 0);
                await _runtime.Delay(125, ct);
                continue;
            }

            if (icon.X < minTargetX || icon.X > maxTargetX)
            {
                InputHub.Foreground.Mouse.MoveMouseBy((int)Math.Round(icon.X - centerX), 0);
            }

            await _runtime.Delay(250, ct);
        }
    }

    private async Task MoveToRewardTask(BvPage page, CancellationTokenSource navigationCts)
    {
        var ct = navigationCts.Token;
        var climbRect = ScaleRect(1686, 1030, 60, 23);
        var jumpCount = 0;
        var isMovingForward = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                if (page.Locator("Space", climbRect).IsExist())
                {
                    if (isMovingForward)
                    {
                        InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
                        isMovingForward = false;
                    }

                    _logger.LogInformation("{Name}：检测到攀爬状态，尝试脱离", TaskName);
                    InputHub.Foreground.SimulateAction(GIActions.Drop);
                    await _runtime.Delay(1000, ct);
                    InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyDown);
                    await _runtime.Delay(800, ct);
                    InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyUp);
                    continue;
                }

                if (!isMovingForward)
                {
                    InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
                    isMovingForward = true;
                }

                await _runtime.Delay(1000, ct);
                jumpCount++;
                if (jumpCount % 2 == 0)
                {
                    InputHub.Foreground.SimulateAction(GIActions.Jump);
                    await _runtime.Delay(100, ct);
                }

                InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
                isMovingForward = false;
                await _runtime.Delay(200, ct);
            }
        }
        finally
        {
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
            InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyUp);
        }
    }

    /// <summary>
    /// 与征讨之花交互，点击“使用原粹树脂”并处理领奖结果页。
    /// </summary>
    /// <returns>成功领取奖励并关闭领奖结果页时返回 true；树脂不足或无法领取时返回 false。</returns>
    private async Task<bool> TakeReward()
    {
        if (!await TryUseOriginalResinOnRewardPrompt())
        {
            await CloseResinSupplementPrompt();
            await _returnMainUiTask.Start(_ct);
            return false;
        }

        // 世界首领奖励只消耗原粹，补充记录与领奖记录分开。
        _selector.RecordClaim(ResinKind.Original, 40);
        await HandleRewardResultAsync();
        Notify.Event("AutoBoss").Success($"{TaskName}奖励领取");
        return true;
    }

    /// <summary>
    /// 处理领奖结果页：识别奖励并只点击 OCR 到的“点击空白区域继续”，直到提示消失。
    /// </summary>
    private async Task HandleRewardResultAsync()
    {
        var closeRect = ScaleRect(850, 960, 220, 35);
        // OCR 可能将提示拆成“点击空白”“区域继续”等片段，使用 AnyText 匹配避免依赖空格。
        string[] promptTexts = ["点击空白", "区域继续"];
        var promptLocator = _page.GetByAnyText(promptTexts, closeRect);
        var recognized = false;
        try
        {
            await _page.Flow()
                .WithDefaultTimeout(15000)
                .WaitUntilAnyText(promptTexts, closeRect)
                .Do((Action)(() =>
                {
                    if (!recognized)
                    {
                        recognized = true;
                        RecognizeRewardResultOnResultPage();
                    }
                }))
                .Click()
                .UntilDisappear(promptLocator)
                .Run();
        }
        catch (InvalidOperationException e) when (e.InnerException is TimeoutException && !recognized)
        {
            throw new TimeoutException("未识别到领奖结果页的“点击空白区域继续”", e.InnerException);
        }

        await _runtime.Delay(300, _ct);
        await _returnMainUiTask.Start(_ct);
    }

    /// <summary>
    /// 在领奖结果页执行奖励识别与材料目标进度计算。
    /// </summary>
    private void RecognizeRewardResultOnResultPage()
    {
        if (!_taskParam.RewardRecognitionEnabled && _taskParam.TargetItems.Count == 0)
        {
            return;
        }

        try
        {
            // 使用多页识别（自动检测是否需要翻页）
            _logger.LogInformation("{Name}：开始奖励识别", TaskName);
            var rewards = RewardResultRecognizer.Instance.RecognizeMultiPage(_runtime);

            if (rewards.Count == 0)
            {
                _logger.LogWarning("{Name}：本轮奖励识别结果为空", TaskName);
                return;
            }

            RewardResultRecognizer.MergeIntoSummary(_rewardSummary, rewards);
            _logger.LogInformation("{Name}：本轮奖励识别结果 {Rewards}", TaskName,
                string.Join(", ", rewards.Select(r => $"{r.Key} x{r.Value}")));

            if (_taskParam.TargetItems.Count > 0)
            {
                if (!TargetItemCatalog.Instance.TryGetBossProfile(_taskParam.BossName, out _))
                {
                    _logger.LogWarning("{Name}：当前首领没有奖励数据，跳过材料目标进度计算", TaskName);
                    return;
                }

                var progress = TargetItemCatalog.Instance.CalculateBoss(_taskParam.TargetItems, _rewardSummary);
                _itemStopReached = progress.AllSatisfied;
                LogTargetProgress("材料目标", progress);

                if (_itemStopReached)
                {
                    _logger.LogInformation("{Name}：材料目标已全部达成", TaskName);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "{Name}：奖励识别失败，已跳过本轮奖励汇总", TaskName);
        }
    }

    /// <summary>
    /// 打印一组材料目标的进度。
    /// </summary>
    private void LogTargetProgress(string label, TargetProgress progress)
    {
        _logger.LogInformation("{Name}：{Label}进度 {Targets}", TaskName, label,
            string.Join("，", progress.Targets.Select(x => $"{x.ItemName} {x.CountedCount}/{x.TargetCount}")));
    }


    /// <summary>
    /// 在世界 Boss 领奖界面的固定区域点击“使用原粹树脂”。
    /// </summary>
    /// <returns>成功点击并等待使用按钮消失时返回 true；识别到补充原粹树脂或超时时返回 false。</returns>
    private async Task<bool> TryUseOriginalResinOnRewardPrompt()
    {
        var useRect = ScaleRect(850, 725, 250, 65);
        var useLocator = _page.Locator("使用原粹树脂", useRect);

        try
        {
            await _page.Flow()
                .WaitUntilText("使用原粹树脂", useRect)
                .Click()
                .UntilDisappear(useLocator)
                .Run();
            await _runtime.Delay(1000, _ct);
            return true;
        }
        catch (InvalidOperationException e) when (e.InnerException is TimeoutException)
        {
            var supplementRegions = await _page.Locator("补充原粹树脂", useRect).TryWaitFor(1000);
            if (supplementRegions.Count > 0)
            {
                _stopReason = ResinStopReason.ResinExhausted;
                _logger.LogInformation("{Name}：领奖界面提示补充原粹树脂，当前原粹树脂不足", TaskName);
            }
            else
            {
                _stopReason = ResinStopReason.NoUsableOption;
                _logger.LogWarning("{Name}：未能在世界 Boss 领奖界面点击“使用原粹树脂”，原因：{Reason}", TaskName, e.Message);
            }

            return false;
        }
    }

    /// <summary>
    /// 关闭补充原粹树脂提示
    /// </summary>
    private async Task CloseResinSupplementPrompt()
    {
        var supplementRect = ScaleRect(850, 730, 250, 60);

        for (var i = 0; i < 50; i++)
        {
            _ct.ThrowIfCancellationRequested();
            var promptExists = _page.Ocr(supplementRect).Any(region =>
                region.Text.Contains("补充原粹树脂", StringComparison.Ordinal)
                || region.Text.Contains("原粹树脂", StringComparison.Ordinal));
            if (!promptExists)
            {
                return;
            }

            _page.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
            await _page.Wait(300);
        }

        throw new TimeoutException("关闭补充原粹树脂提示超时");
    }

    /// <summary>
    /// 领奖后为下一轮讨伐重新定位：交互启动 Boss 走战后路线，特殊 Boss 重跑特殊路线，普通 Boss 回到路线终点；
    /// 键鼠路线先通过冒险之证重新传送，再执行完整前往步骤。
    /// </summary>
    private async Task RepositionAfterFight()
    {
        var entry = GetBossRouteEntry();
        var reposition = entry.Reposition;
        if (AutoBossReposition.Route.Equals(reposition, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("{Name}：战后重新靠近交互点", TaskName);
            await RunPathingFile(entry.RepositionRoute);
            return;
        }

        if (AutoBossReposition.ReplayApproach.Equals(reposition, StringComparison.OrdinalIgnoreCase))
        {
            if (HasKeyMouseApproach(entry))
            {
                _logger.LogInformation("{Name}：通过冒险之证重新传送后执行键鼠路线", TaskName);
                await OpenHandbookAsync();
                await SelectBossAndTeleportAsync();
            }
            else
            {
                _logger.LogInformation("{Name}：重新执行完整前往步骤靠近首领", TaskName);
            }

            await RunApproach(entry);
            return;
        }

        if (!AutoBossReposition.LastPoint.Equals(reposition, StringComparison.OrdinalIgnoreCase))
        {
            throw new Exception($"首领 {_taskParam.BossName} 的战后重定位策略无效：{reposition}");
        }

        _logger.LogInformation("{Name}：重新靠近首领位置并等待 4 秒", TaskName);
        var normalRoute = entry.LastPathingFile();
        var originalTask = AutoBossAssets.LoadPathingTask(normalRoute)
                           ?? throw new Exception($"路径文件解析失败：{normalRoute}");
        var lastPosition = originalTask.Positions.LastOrDefault() ?? throw new Exception("路线文件缺少路径点");
        var repositionTask = new PathingTask
        {
            Info = originalTask.Info,
            Config = originalTask.Config,
            Positions = [lastPosition]
        };

        await RunPathingTask(repositionTask);
        await _runtime.Delay(4000, _ct);
    }

    /// <summary>
    /// 将 1080P 基准矩形缩放到当前资源比例。
    /// </summary>
    /// <param name="x">基准 X 坐标。</param>
    /// <param name="y">基准 Y 坐标。</param>
    /// <param name="width">基准宽度。</param>
    /// <param name="height">基准高度。</param>
    /// <returns>缩放后的矩形。</returns>
    private Rect ScaleRect(int x, int y, int width, int height)
    {
        return new Rect(ScaleX(x), ScaleY(y), ScaleX(width), ScaleY(height));
    }

    /// <summary>
    /// 将 1080P 基准 X 方向长度缩放到当前资源比例。
    /// </summary>
    /// <param name="value">基准长度或坐标。</param>
    /// <returns>缩放后的整数值。</returns>
    private int ScaleX(int value)
    {
        return (int)Math.Round(value * AssetScale);
    }

    /// <summary>
    /// 将 1080P 基准 Y 方向长度缩放到当前资源比例。
    /// </summary>
    /// <param name="value">基准长度或坐标。</param>
    /// <returns>缩放后的整数值。</returns>
    private int ScaleY(int value)
    {
        return (int)Math.Round(value * AssetScale);
    }

}
