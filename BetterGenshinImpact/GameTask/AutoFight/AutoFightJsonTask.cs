using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoFight.Assets;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using BetterGenshinImpact.GameTask.Common.Job;
using OpenCvSharp;
using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.AutoPathing.Handler;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.SoloTask;

namespace BetterGenshinImpact.GameTask.AutoFight;

/// <summary>
/// 自动战斗（JSON 策略实现）。不直接出现在任务菜单中，由 <see cref="AutoFightEntryTask"/> 或其他任务按策略类型选择调用
/// </summary>
public class AutoFightJsonTask : ISoloTask<AutoFightParam, NoData>
{
    /// <summary>
    /// 原因码：当前队伍没有可执行的 JSON 策略动作，战斗未执行
    /// </summary>
    public const string NoUsableActionReason = "no_usable_action";

    /// <summary>
    /// 本次运行的战斗参数，在 RunAsync 开头赋值
    /// </summary>
    private AutoFightParam _taskParam = null!;

    /// <summary>
    /// 按参数中的策略路径解析得到的 JSON 战斗策略，在 RunAsync 开头赋值
    /// </summary>
    private JsonCombatStrategy _strategy = null!;
    private CancellationToken _ct;

    private DateTime _lastFightFlagTime = DateTime.Now;
    private int _skipCheckCounter;

    /// <summary>
    /// 本次战斗所在的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根
    /// </summary>
    private readonly AllConfig _config;

    private readonly ReturnMainUiTask _returnMainUiTask;

    /// <summary>
    /// 构造时取的素材缩放比例快照，运行环境生命周期内不变
    /// </summary>
    private readonly double _assetScale;

    /// <summary>
    /// 构造时取的 DPI 快照，运行环境生命周期内不变
    /// </summary>
    private readonly double _dpi;

    private static readonly object PickLock = new object();

    /// <summary>
    /// 当前队伍中的角色名集合（用于过滤动作节点）
    /// </summary>
    private HashSet<string> _teamCharacterNames = new(StringComparer.OrdinalIgnoreCase);

    // 日志防刷：1秒内同一动作名至多输出一次日志
    private string _lastLoggedActionName = "";
    private DateTime _lastLogTime = DateTime.MinValue;

    // 低头后仅在关闭、异常或正常战后回正，不随动作边界重复操作。
    private bool _lastRedArrowAim;

    // 一场战斗共用一个索敌循环。首次启用时创建，off 时休眠，退出前统一收回。
    private RedArrowControl? _redArrow;
    private CancellationTokenSource? _redArrowCts;
    private Task? _redArrowTask;
    // 两种对准模式都独占视角，检查、切人和相邻动作之间也不让持续视觉索敌插入。
    private AvatarRecognition.SkipSeekScope? _redArrowScope;

    // 红箭头对准相关常量（真机标定后可调整，均未乘 dpi）
    private const int RedArrowLookDownPixels = 3000; // 首次及每个有效步进均拉向最低俯视
    private const int RedArrowPauseMs = 50;          // 低头 / 回正操作后的等待时间

    // 旋转循环参考恰斯卡特化：独立异步旋转环，步进间隔 100ms 一次，
    // 下压独立于水平旋转和箭头可见性。水平力度初始保守，
    // 之后按红箭头收敛效果乘法自适应调节（见 RedArrowAimLoopAsync），整体仍偏保守防越轴震荡
    private const int RedArrowStepIntervalMs = 100;   // 旋转环步进间隔（100ms 一次）
    private const double RedArrowInitialStepX = 30;   // 初始"每度像素"自适应力度
    private const double RedArrowMinStepX = 5;       // 每度像素下限（防过小空转）
    private const double RedArrowMaxStepX = 600;     // 每度像素上限
    private const double RedArrowTargetRatio = 0.33; // 目标每次旋转掉角度差值的 33%（剩 67% 下一帧继续，指数收敛）
    private const double RedArrowEmaNewWeight = 0.3; // EMA 新值权重：平滑后角度 = 0.7×旧 + 0.3×新（参考恰斯卡，抗单帧噪声）
    private const double RedArrowStepGain = 0.2;     // 每度力度乘法趋近步长指数：单步放大/缩小限制在 ±38%（Math.Pow(factor, 步长)）

    /// <summary>
    /// 当前操作的角色名（私有状态，不污染全局 CurrentAvatarName）
    /// </summary>
    private string _currentAvatarName = "";

    /// <summary>
    /// 展开后的优先级动作条目
    /// 每个 JsonAction 展开为 1+N 个条目（1个主条件 + N个 morePriorities）
    /// </summary>
    private class PrioritizedAction
    {
        public JsonAction Action { get; set; }
        public string Expression { get; set; }
        public int Priority { get; set; }
    }

    // 战斗点位
    public static WaypointForTrack? FightWaypoint { get; set; } = null;

    /// <summary>
    /// 由本次战斗参数换算得到的战斗结束检测配置，在 RunAsync 开头赋值
    /// </summary>
    private AutoFightTask.TaskFightFinishDetectConfig _finishDetectConfig = null!;

    /// <summary>
    /// 创建自动战斗任务（JSON 策略）
    /// </summary>
    /// <param name="runtime">本次战斗所在的运行环境</param>
    /// <param name="config">配置根</param>
    public AutoFightJsonTask(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _config = config;
        _returnMainUiTask = new ReturnMainUiTask(runtime);
        _assetScale = runtime.SystemInfo.AssetScale;
        _dpi = runtime.SystemInfo.DpiScale;
    }

    /// <summary>
    /// 依赖本次战斗参数的初始化：保存参数、读取并解析 JSON 策略文件、换算战斗结束检测配置
    /// </summary>
    /// <param name="param">本次战斗参数</param>
    private void Initialize(AutoFightParam param)
    {
        _taskParam = param;
        _strategy = JsonCombatStrategyParser.ParseFile(_taskParam.CombatStrategyPath);

        _finishDetectConfig = new AutoFightTask.TaskFightFinishDetectConfig(_taskParam);
    }

    /// <summary>
    /// 运行自动战斗（JSON策略模式）：按优先级循环求值并执行动作，直至检测到战斗结束或超时，随后按参数执行战后拾取。
    /// 战斗是否真正清场没有确认手段，正常结束时返回 Unverified；当前队伍没有可执行动作时返回 Skipped；取消时抛出 OperationCanceledException
    /// </summary>
    /// <param name="param">本次战斗参数</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>任务结果</returns>
    public async Task<SoloTaskResult<NoData>> RunAsync(AutoFightParam param, CancellationToken ct)
    {
        // 依赖参数的初始化必须在读取 _taskParam 之前完成
        Initialize(param);

        _ct = ct;
        AvatarRecognition.SetCurrentAutoFightParam(_taskParam);
        AvatarRecognition.ClearLegendaryBarTracker();
        CancellationTokenSource? cts2 = null;
        CancellationTokenRegistration cts2Registration = default;
        ExperienceDetector? expDetector = null;

        async Task StopExperienceDetectorAsync()
        {
            var detector = expDetector;
            if (detector == null) return;

            expDetector = null;
            try
            {
                await detector.StopAsync();
            }
            finally
            {
                detector.Dispose();
            }
        }

        try
        {
            LogScreenResolution();
            var combatScenes = CombatScenes.GetCombatScenesWithRetry(_runtime, _config);
            // 识别队伍时写入的是全局战技冷却秒数，换成调用方传入的值
            combatScenes.UpdateActionSchedulerByCd(_taskParam.ActionSchedulerByCd);
    
            // 收集当前队伍角色名
            foreach (var avatar in combatScenes.GetAvatars())
            {
                _teamCharacterNames.Add(avatar.Name);
            }
            Logger.LogInformation("JSON 策略：当前队伍角色：{Names}", string.Join(", ", _teamCharacterNames));
    
            // 过滤可用动作：Character 为空（通用）或在当前队伍中
            var filteredActions = _strategy.Actions
                .Where(a => string.IsNullOrEmpty(a.Character) || _teamCharacterNames.Contains(a.Character))
                .ToList();
    
            // 展开为优先级条目：每个动作产生 1个主条目 + N个 morePriorities 条目
            var validActions = new List<PrioritizedAction>();
            foreach (var action in filteredActions)
            {
                validActions.Add(new PrioritizedAction
                {
                    Action = action,
                    Expression = action.Condition.Expression,
                    Priority = action.Index
                });
    
                foreach (var morePriority in action.MorePriorities)
                {
                    validActions.Add(new PrioritizedAction
                    {
                        Action = action,
                        Expression = morePriority.Expression,
                        Priority = morePriority.Priority
                    });
                }
            }
    
            // 按优先级排序（LINQ OrderBy 为稳定排序）：同优先级条目保持策略中的出现顺序，
            // 即动作声明顺序（每个动作的主条件条目在前、morePriorities 紧随其后，添加顺序即出现顺序）
            validActions = validActions
                .OrderBy(p => p.Priority)
                .ToList();
    
            Logger.LogInformation("JSON 策略：共 {Total} 个动作，展开为 {Expanded} 个优先级条目",
                _strategy.Actions.Count, validActions.Count);
    
            if (validActions.Count == 0)
            {
                Logger.LogWarning("JSON 策略：没有可用的动作节点，跳过战斗");
                // 当前队伍与策略不匹配，战斗未执行
                return SoloTaskResult.Skipped(NoUsableActionReason, "JSON 策略：没有可用的动作节点，跳过战斗");
            }
    
            // 新的取消token
            cts2 = new CancellationTokenSource();
            cts2Registration = ct.Register(cts2.Cancel);
    
            combatScenes.BeforeTask(cts2.Token);
            // 设置初始当前角色名（用于无 Character 字段的通用 action 回退）
            _currentAvatarName = combatScenes.GetAvatars().FirstOrDefault()?.Name ?? _currentAvatarName;
            TimeSpan fightTimeout = TimeSpan.FromSeconds(_taskParam.Timeout);
            Stopwatch timeoutStopwatch = Stopwatch.StartNew();
    
            AutoFightSeek.RotationCount = 0;
            AutoFightTask.FightStatusFlag = true;
    
            _fightEndFlag = false;
            var fightEndFlag = false;
            var timeOutFlag = false;
            string lastFightName = "";
    
            // 初始化条件求值器（传入策略动作名，供条件词法按名称合并连字符）
            var evaluator = new ConditionEvaluator(combatScenes, () => _runtime.CaptureToRectArea(),
                _strategy.Actions.Where(a => !string.IsNullOrEmpty(a.Name)).Select(a => a.Name));
    
            // 基于经验值的战后拾取检测
            if (_taskParam.KazuhaPickupEnabled && _taskParam.ExpBasedPickupEnabled)
            {
                using var gameCaptureRegion = _runtime.CaptureToRectArea();
                var expRos = AutoFightAssets.Get(gameCaptureRegion).ExperienceRecognitionObjects;
                expDetector = new ExperienceDetector(_runtime, expRos, cts2.Token);
                expDetector.Start();
            }

            // 战斗前动作
            await RunPreActions(combatScenes, evaluator);
    
            // 战斗操作
            var fightTask = Task.Run(async () =>
            {
                try
                {
                    JsonAction? lastExecutedAction = null;
                    // 战斗开始时重置最近一次检查时间，供更快触发战斗结束检查判断间隔使用
                    AutoFightTask.LastFightFinishCheckTime = DateTime.Now;
                    // 记录开战时间，供"开战后一段时间阻断战斗结束检查"使用
                    AutoFightTask.FightStartTime = DateTime.Now;
                    // 每场新战斗重置"敌人可见时跳过战斗结束检查"的连续跳过计数
                    AutoFightTask.ResetSkipCheckCounter();
                    TimeSpan checkFightFinishTime = TimeSpan.FromSeconds(_finishDetectConfig.CheckTime); //检查战斗结束的超时时间

                    // 更快触发战斗结束检查（参照 txt 逻辑）：满足时间/人名条件时触发一次检查，无论是否发生换人；
                    // 未发生换人时没有切人动作提供后摇等待，因此仍需要应用前摇等待
                    // 返回是否检测到战斗结束
                    async Task<bool> FastCheckFightFinishAsync(string prevName, string actionName, bool afterSwitch = false)
                    {
                        if (_taskParam is not { FightFinishDetectEnabled: true } || !_finishDetectConfig.FastCheckEnabled)
                            return false;

                        // 本动作执行后的实际角色（无 Character 时沿用当前角色）
                        var checkAvatarName = string.IsNullOrEmpty(actionName) ? _currentAvatarName : actionName;

                        if ((_finishDetectConfig.CheckTime > 0 &&
                             (DateTime.Now - AutoFightTask.LastFightFinishCheckTime) > checkFightFinishTime)
                            || _finishDetectConfig.CheckNames.Contains(prevName))
                        {
                            // LastFightFinishCheckTime 由 CheckFightFinish 内部更新（动作中的 check 指令也会更新）
                            // 切人后检查：切人动作已包含上一个动作后摇的等待，前置延时缩短为 50ms，仅保留检测界面打开后的 DetectDelayTime；
                            // 若本动作未发生换人，则没有切人动作提供后摇等待，仍需应用前摇等待
                            int delayTime = _finishDetectConfig.DelayTime;
                            if (afterSwitch && checkAvatarName != prevName)
                            {
                                delayTime = 50;
                            }
                            else if (_finishDetectConfig.DelayTimes.TryGetValue(prevName, out var characterDelayTime))
                            {
                                delayTime = characterDelayTime;
                            }

                            using var commands = _redArrow is { Enabled: true } active
                                ? active.TrackCommands(_redArrowCts) : null;
                            using var checking = RedArrowControl.YieldToMovement();
                            var endFlag = await CheckFightFinishAsync(delayTime);
                            if (endFlag)
                            {
                                Logger.LogInformation("{Name} 检测到战斗结束", actionName);
                                return true;
                            }
                        }
                        return false;
                    }

                    while (!cts2.Token.IsCancellationRequested)
                    {
                        if (timeoutStopwatch.Elapsed > fightTimeout)
                        {
                            Logger.LogInformation("战斗超时结束");
                            fightEndFlag = true;
                            timeOutFlag = true;
                            break;
                        }
    
                        // 每次循环开始：截图一次，供所有条件求值复用
                        using var capture = _runtime.CaptureToRectArea();
                        evaluator.SetCachedCapture(capture);

                        var anyExecuted = false;

                        // 记录本轮循环开始时的角色，用于检测是否发生换人
                        var prevAvatarName = _currentAvatarName;

                        foreach (var prioritizedAction in validActions)
                            {
                                if (cts2.Token.IsCancellationRequested) break;
    
                                var action = prioritizedAction.Action;
    
                                // 求值条件表达式：当前动作序号（用于 since/last-exec/count 缺省指代本动作）传动作真实 Index，
                                // 不能传排序用的 Priority（MorePriority 条目的 Priority 与该动作 Index 不同，会导致缺省查询查不到记录）
                                var conditionMet = evaluator.Evaluate(
                                    prioritizedAction.Expression,
                                    action.Index,
                                    action.Character,
                                    action.Name);
    
                                if (!conditionMet)
                                {
                                    continue;
                                }

                                // 更快触发战斗结束检查（默认在切人前触发；开启"切人后再执行战斗结束检查"时改为切人后触发）
                                var fightEndDetected = false;

                                // 提前松开自动前进，覆盖切人前后的检查和切人重试。同角色连续动作不打断。
                                _redArrow?.PrepareForAvatarSwitch(prevAvatarName, action.Character);

                                // 切人前检查（默认时机）
                                if (!_finishDetectConfig.CheckAfterSwitchAvatar)
                                {
                                    fightEndDetected = await FastCheckFightFinishAsync(prevAvatarName, action.Character);
                                }

                                // 指定角色的动作：执行前确保切换到该角色（战斗已结束时跳过切人）
                                if (!fightEndDetected && !string.IsNullOrEmpty(action.Character))
                                {
                                    var avatar = combatScenes.SelectAvatar(action.Character);
                                    if (avatar == null) continue;

                                    // 切人中的脱困、复苏也要能接管上一个动作留下的索敌。
                                    using var switching = _redArrow is { Enabled: true } active
                                        ? active.TrackCommands(_redArrowCts) : null;
                                    avatar.SwitchCore(resumeForward: false);
                                    if (_redArrow?.Recovering == true) await StopRedArrowAsync();
                                    _currentAvatarName = action.Character;
                                }

                                // 切人后再执行战斗结束检查：复用切人等待上一个动作后摇的时间，检查无需再等待
                                if (_finishDetectConfig.CheckAfterSwitchAvatar)
                                {
                                    fightEndDetected = await FastCheckFightFinishAsync(prevAvatarName, action.Character, afterSwitch: true);
                                }

                                if (fightEndDetected)
                                {
                                    _fightEndFlag = true;
                                    // 战斗结束则跳过当前动作（切人、执行均不进行）
                                    break;
                                }
    
                                // 执行动作
                                await ExecuteAction(combatScenes, action);
    
                                // 确保E技能释放成功
                                if (action.EnsureCast && !_fightEndFlag)
                                {
                                    var characterName = string.IsNullOrEmpty(action.Character)
                                        ? _currentAvatarName
                                        : action.Character;
                                    var avatar = combatScenes.SelectAvatar(characterName);
                                    if (avatar != null)
                                    {
                                        var imageAfterAction = _runtime.CaptureToRectArea();
                                        try
                                        {
                                            var retry = 5;
                                            while (!(await AutoFightSkill.AvatarSkillAsync(_runtime, Logger, avatar, false, 1, _ct, imageAfterAction)) && retry > 0)
                                            {
                                                Logger.LogWarning("{Name} 未检测到技能冷却，重新执行", action.Name);
                                                // 防止在纳塔飞天或爬墙
                                                ReleaseActionKeys();
                                                InputHub.Foreground.SimulateAction(GIActions.NormalAttack);
                                                InputHub.Foreground.SimulateAction(GIActions.Drop);
                                                await _runtime.Delay(200, _ct);
                                                // 重新执行整个动作
                                                await ExecuteAction(combatScenes, action);
                                                if (_fightEndFlag) break;
                                                var previousImage = imageAfterAction;
                                                imageAfterAction = _runtime.CaptureToRectArea();
                                                previousImage.Dispose();
                                                await Task.Delay(30, _ct);
                                                retry--;
                                            }
                                        }
                                        finally
                                        {
                                            imageAfterAction.Dispose();
                                        }
                                    }
                                }
    
                                evaluator.UpdateLastExecTime(action.Index, action.Name);
                                lastExecutedAction = action;
                                anyExecuted = true;
                                lastFightName = action.Character ?? "";
    
                                if (_fightEndFlag) break;

                                // 执行完第一个满足条件的动作后重新判断
                                break;
                            }
    
                        if (fightEndFlag || _fightEndFlag) break;
    
                        if (!anyExecuted)
                        {
                            await _runtime.Delay(200, _ct);
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.WriteLine(e.Message);
                    Debug.WriteLine(e.StackTrace);
                    await StopRedArrowAsync();
                    // 动作间的截图等异常会跳过正常战后回正。只尝试一次，不等待恢复，不覆盖原异常。
                    if (_lastRedArrowAim && !_taskParam.EnableCombatTargeting &&
                        e is not (OperationCanceledException or RetryException or NormalEndException))
                    {
                        RestoreRedArrowViewOnError();
                    }
                    throw;
                }
                finally
                {
                    // 先禁止尚未返回的帧发键或转向，再结束循环，战后回正和拾取不能与之并发。
                    _redArrow?.SetMode("off");
                    AutoFightTask.FightStatusFlag = false;
                    await StopRedArrowAsync();
                    if (!_runtime.IsStopping) _runtime.Input.ReleaseAll();
                }
            }, cts2.Token);
    
            // 在持续索敌循环启动前标记战斗进行中，避免索敌循环因 FightStatusFlag 仍为 false 而立即退出
            AutoFightTask.FightStatusFlag = true;
    
            // 启动持续索敌循环（异步后台运行，与战斗任务并发）
            // 使用独立的 CancellationTokenSource，以便在战后独立取消索敌循环，不影响 cts2 关联的其他组件（如 expDetector）
            using var targetingCts = CancellationTokenSource.CreateLinkedTokenSource(cts2.Token);
            Task? targetingTask = null;
            if (_taskParam.EnableCombatTargeting)
            {
                targetingTask = Task.Run(async () =>
                {
                    try
                    {
                        await AvatarRecognition.ContinuousTargetingLoopAsync(_runtime, targetingCts.Token, () => !AutoFightTask.FightStatusFlag);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception e)
                    {
                        Logger.LogError(e, "持续索敌循环异常");
                    }
                }, targetingCts.Token);
            }
    
            try
            {
                await fightTask;
                // 持续索敌本身会在退出时回正，避免连点两次中键。仅在正常战后等待恢复。
                if (_lastRedArrowAim && !_taskParam.EnableCombatTargeting)
                {
                    using var viewCts = CancellationTokenSource.CreateLinkedTokenSource(_ct, _runtime.Stopping);
                    using var view = RedArrowControl.Create("off", _runtime, viewCts.Token);
                    await RestoreRedArrowViewAsync(view, viewCts.Token);
                }
            }
            finally
            {
                // 战斗结束后（无论正常/异常），停止并等待索敌循环完成清理（ReleaseAllKey / MiddleButtonClick），
                // 避免其 finally 在拾取/切人过程中释放按键，干扰万叶E吸怪等操作
                if (targetingTask != null)
                {
                    await targetingCts.CancelAsync();
                    try { await targetingTask; } catch (OperationCanceledException) { }
                }
                AutoFightTask.FightStatusFlag = false;
            }
    
            try
            {
                // 基于经验值检测结果的拾取判断
                if (_taskParam.KazuhaPickupEnabled && _taskParam.ExpBasedPickupEnabled && expDetector != null)
                {
                    if (!expDetector.HasDetectedExperience)
                    {
                        Logger.LogInformation("基于经验值判断：等待经验值检测结果");
                        var waitMs = 1100;
                        while (!expDetector.HasDetectedExperience && waitMs > 0)
                        {
                            await _runtime.Delay(100, _ct);
                            waitMs -= 100;
                        }
                    }
    
                    var shouldPickup = expDetector.HasDetectedExperience;
                    Logger.LogInformation("基于经验值判断：{Result} 战后拾取", shouldPickup ? "执行" : "不执行");
    
                    if (!shouldPickup)
                    {
                        if (_taskParam is { PickDropsAfterFightEnabled: true })
                        {
                            await new ScanPickTask(_runtime, _config).Start(_ct, _taskParam.PickDropsAfterFightSeconds);
                        }
                        return SoloTaskResult.Unverified("战斗结束，未检测到经验值，跳过万叶拾取");
                    }
                }
            }
            finally
            {
                await StopExperienceDetectorAsync();
            }
    
            // 战后拾取（完全参照 AutoFightTask）
            // 战后拾取复用公共逻辑，保留 JSON 读取队伍失败时直接结束的行为。
            await new FightPickupHelper(_runtime, _config, _taskParam)
                .RunAsync(combatScenes, timeOutFlag, lastFightName, _ct, stopOnPartyReadFailure: true);

            // 战斗与战后拾取流程正常走完；是否清场没有确认手段
            return SoloTaskResult.Unverified("战斗结束");
        }
        finally
        {
            // 取消或异常收尾不等待恢复，不把低头状态留到下一场。
            _lastRedArrowAim = false;
            // 战斗可能在创建 fightTask 前因复活/恢复异常退出，统一清理战斗状态。
            AutoFightTask.FightStatusFlag = false;
            AvatarRecognition.ClearCurrentAutoFightParam();
            try
            {
                await StopExperienceDetectorAsync();
            }
            catch (Exception e)
            {
                Logger.LogWarning(e, "停止 JSON 战斗经验检测时发生异常");
            }
            try
            {
                cts2?.Cancel();
            }
            catch (Exception e)
            {
                Logger.LogWarning(e, "取消 JSON 战斗令牌时发生异常");
            }
            finally
            {
                cts2Registration.Dispose();
                cts2?.Dispose();
            }
        }
    }

    private bool _fightEndFlag;

    /// <summary>脚本和自动检查都先让出前进键，包括开战阻断、可见敌人等提前返回路径。</summary>
    private async Task<bool> CheckFightFinishAsync(int delayTime)
    {
        bool finished = await AutoFightTask.CheckFightFinish(_runtime, _finishDetectConfig, _ct,
            delayTime, _finishDetectConfig.DetectDelayTime);
        // 先关闭再离开让键区间，不能在确认结束和清理之间按回前进键。
        if (finished) _redArrow?.SetMode("off");
        return finished;
    }

    /// <summary>动作只更新索敌状态。关闭时让回视角，再次开启时唤醒原循环。</summary>
    private async Task SetRedArrowModeAsync(string mode)
    {
        if (mode == "off")
        {
            _redArrow?.SetMode("off", beforeAction: true);
            _redArrowScope?.Dispose();
            _redArrowScope = null;
            if (!_lastRedArrowAim) return;
            using var viewCts = CancellationTokenSource.CreateLinkedTokenSource(_ct, _runtime.Stopping);
            using var view = RedArrowControl.Create("off", _runtime, viewCts.Token);
            await RestoreRedArrowViewAsync(view, viewCts.Token);
            await view.WaitForInputAsync(_runtime.Delay);
            return;
        }

        // 上一轮可能在动作之间取图失败，清理完成后才允许新动作重新启动。
        if (_redArrowTask?.IsCompleted == true) await StopRedArrowAsync();
        _redArrowScope ??= AvatarRecognition.BeginExclusiveOperation();
        _redArrowCts ??= CancellationTokenSource.CreateLinkedTokenSource(_ct, _runtime.Stopping);
        var token = _redArrowCts.Token;
        var control = _redArrow ??= RedArrowControl.Create(mode, _runtime, token);
        if (!_lastRedArrowAim)
        {
            await control.WaitForInputAsync(_runtime.Delay);
            _runtime.Input.Foreground.Mouse.MoveMouseBy(0, (int)(RedArrowLookDownPixels * _dpi));
            _lastRedArrowAim = true;
            await Task.Delay(RedArrowPauseMs, token);
        }

        // 低头等待期间可能暂停或切走窗口，首条宏也要等恢复。
        await control.WaitForInputAsync(_runtime.Delay);
        control.SetMode(mode, beforeAction: true);
        _redArrowTask ??= Task.Run(() => RedArrowAimLoopAsync(control, token), token);
    }

    /// <summary>停止本场索敌并等待后台归还按键。识别故障不代替前台异常，也不跳过战后流程。</summary>
    private async Task StopRedArrowAsync()
    {
        if (_redArrowCts == null && _redArrowScope == null) return;
        try
        {
            _redArrow?.SetMode("off");
            _redArrowCts?.Cancel();
            if (_redArrowTask != null)
            {
                try { await _redArrowTask; }
                catch (OperationCanceledException) { }
                catch (Exception e) { Logger.LogError(e, "自动战斗：红箭头索敌失败"); }
            }
            if (_redArrow != null) await _redArrow.FinishMovementAsync();
        }
        finally
        {
            if (_redArrow?.SuppressViewReset == true) _lastRedArrowAim = false;
            _redArrowCts?.Dispose();
            _redArrowScope?.Dispose();
            _redArrowCts = null;
            _redArrowScope = null;
            _redArrowTask = null;
            _redArrow = null;
        }
    }

    /// <summary>保留索敌持有的前进键，脚本遗留的其他按键仍按动作清理。</summary>
    private void ReleaseActionKeys()
    {
        if (_runtime.IsStopping) return;
        var backend = _runtime.Input;
        if (_redArrow is { Enabled: true } active) active.ReleaseActionKeys(backend);
        else backend.ReleaseAll();
    }

    /// <summary>执行单个 JSON 动作节点</summary>
    private async Task ExecuteAction(CombatScenes combatScenes, JsonAction action)
    {
        bool aim = action.RedArrowAim != "off";
        bool actionCompleted = false;
        try
        {
            var character = string.IsNullOrEmpty(action.Character)
                ? _currentAvatarName
                : action.Character;

            var commands = CombatScriptParser.ParseLinePart(action.Action, character);
            // 新动作以 check 开头时，不能在切人结束和首条检查之间短暂按回前进键。
            bool checkFirst = _taskParam.FightFinishDetectEnabled && commands.Count > 0 && commands[0].Method == Method.Check;
            if (checkFirst) _redArrow?.PauseForward();
            bool deferForward = checkFirst && action.RedArrowAim == "aimAndMove";
            await SetRedArrowModeAsync(deferForward ? "aim" : action.RedArrowAim);

            // 执行前输出日志
            LogActionOnce(action.Name);

            using var commandScope = aim ? _redArrow?.TrackCommands(_redArrowCts) : null;
            CombatCommand? lastSubCmd = null;
            for (int i = 0; i < commands.Count; i++)
            {
                if (_ct.IsCancellationRequested) break;
                var cmd = commands[i];

                // check 在命令分派时可能先切人。禁用检测时它不应打断前进。
                bool check = cmd.Method == Method.Check && _taskParam.FightFinishDetectEnabled;
                using var checking = check ? RedArrowControl.YieldToMovement() : null;
                cmd.Execute(combatScenes, lastSubCmd);
                lastSubCmd = cmd;

                if (_fightEndFlag) break;

                // 仅由 check 指令触发战斗结束检测
                if (check)
                {
                    _fightEndFlag = await CheckFightFinishAsync(_finishDetectConfig.DelayTime);
                    if (_fightEndFlag)
                    {
                        Logger.LogInformation("{Name} 检测到战斗结束", action.Name);
                        break;
                    }
                    if (deferForward && (i + 1 == commands.Count || commands[i + 1].Method != Method.Check))
                    {
                        _redArrow?.SetMode(action.RedArrowAim);
                        deferForward = false;
                    }
                }
            }

            // 更新当前角色名，供后续无指定角色动作使用
            _currentAvatarName = character;
            actionCompleted = true;
        }
        catch (RetryException)
        {
            // 复活/恢复信号必须传递给 PathExecutor，以便重跑当前路径段。
            throw;
        }
        catch (NormalEndException) when (aim || _redArrow != null || _lastRedArrowAim)
        {
            // 原运行环境在等待恢复时停止，不能把未分派的动作记为已执行。
            throw;
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested || _runtime.IsStopping)
        {
            throw;
        }
        catch (Exception e)
        {
            Logger.LogError("自动战斗：{Name} 执行失败：{Msg}", action.Name, e.Message);
        }
        finally
        {
            // 只收回当前脚本的按键和附属移动。正常动作结束不取消索敌或重置水平反馈。
            bool failed = false;
            if (!actionCompleted || _fightEndFlag || _redArrow?.Recovering == true || _redArrowTask?.IsCompleted == true)
            {
                // 取图可能在收尾期间才报错，等任务完全退出再判断是否需要异常回正。
                var tracking = _redArrowTask;
                await StopRedArrowAsync();
                failed = tracking?.IsFaulted == true;
            }
            else if (_redArrow != null)
                await _redArrow.FinishMovementAsync();
            ReleaseActionKeys();
            // 关闭时已尝试过回正，失败留给下次安全时机，不在同一次异常里重发。
            if (aim && (!actionCompleted || failed)) RestoreRedArrowViewOnError();
        }
    }

    /// <summary>回正失败不能覆盖原异常，也不能让战斗外层因同一次失败再发中键。</summary>
    private void RestoreRedArrowViewOnError()
    {
        try { RestoreRedArrowView(); }
        catch (Exception resetError) { Logger.LogWarning(resetError, "自动战斗：异常收尾时回正视角失败"); }
    }

    /// <summary>正常切换到普通动作或战后拾取前才等待恢复，暂停期间不丢失回正请求。</summary>
    private async Task RestoreRedArrowViewAsync(RedArrowControl control, CancellationToken token)
    {
        while (_lastRedArrowAim)
        {
            await control.WaitForInputAsync(_runtime.Delay);
            if (RestoreRedArrowView())
                await Task.Delay(RedArrowPauseMs, token);
        }
    }

    /// <summary>只回正本场实际拉低的视角。失焦、停止、暂停时不向其他界面发中键。</summary>
    private bool RestoreRedArrowView()
    {
        if (!_lastRedArrowAim || _ct.IsCancellationRequested || _runtime.IsStopping ||
            !RedArrowControl.WindowReady(_runtime.Window))
            return false;
        return ConsumeRedArrowReset(ref _lastRedArrowAim, RunnerContext.Instance.IsSuspend, _runtime.Input.Foreground.Mouse);
    }

    // 暂停只推迟回正，恢复后同一次低头只需回正一次。
    internal static bool ConsumeRedArrowReset(ref bool lowered, bool paused, IMouseInput mouse)
    {
        if (paused || !lowered) return false;
        mouse.MiddleButtonClick();
        lowered = false;
        return true;
    }

    /// <summary>
    /// 红箭头对准循环：战斗期间按当前模式持续旋转视角，使顶部（-90°）对准红箭头。
    /// 旋转逻辑参考恰斯卡特化：独立异步旋转环（每 100ms 一步）。
    /// 反馈指标为红箭头与顶部的夹角（不使用视角朝向）：
    ///   1. 每帧识别红箭头，始终以最接近顶部（-90°）的箭头作为目标；
    ///   2. 单次旋转目标角度 = 当前夹角的 33%（每次吃掉 33% 差异，剩 67% 下一帧继续，指数收敛逼近顶部）；
    ///   3. 单次旋转力度（px）= 目标角度 × 每度像素系数 stepX（自适应力度，随收敛效果乘法调节）；
    ///   4. 自适应用 EMA 逐步调节（参考恰斯卡平滑转动，不依赖最近一次、不跳变）：
    ///      a) 相邻帧箭头夹角差（≈本次实际旋转角）做指数移动平均平滑，抗单帧识别噪声；
    ///      b) 用 平滑后实际角 与 目标角（夹角的 33%）求比例因子 factor，
    ///         力度按 current×factor^步长 逐步趋近（单步受限）而非一次性跳变，向目标收敛；
    ///   5. 有无箭头均保持相同的下压力度，技能回正视角后也可在下个步进重新拉低。
    /// 注意：方向符号需真机标定（原神视角旋转方向与图像角度符号的关系无法静态确定）。
    /// </summary>
    private async Task RedArrowAimLoopAsync(RedArrowControl control, CancellationToken ct)
    {
        // 截图返回前也允许取消回调先释放前进键。
        using var movement = control;
        using var cancellation = control.ReleaseOnCancellation();
        // 直接取一帧，失败由索敌循环的取消令牌控制重试。
        Func<Mat?> captureFrame = () => CaptureGameImageNoRetry(_runtime.Capture);

        // 根据每次旋转后的角度变化调整下一步的水平移动量。
        double stepX = RedArrowInitialStepX;
        double? lastAngle = null; // 上一帧目标箭头角度，用于估算本次实际旋转角
        double emaActual = 0;     // 本次实际旋转角的指数移动平均（EMA 平滑，抗单帧识别噪声）

        int viewVersion = 0;
        int down = (int)(RedArrowLookDownPixels * _dpi);
        int pauseVersion = RunnerContext.Instance.PauseVersion;
        while (!ct.IsCancellationRequested)
        {
            int view = await control.BeginFrameAsync();
            if (view != viewVersion)
            {
                // 只有真正关闭过才重置力度；同模式短动作或检查保留原反馈。
                lastAngle = null;
                emaActual = 0;
                stepX = RedArrowInitialStepX;
                viewVersion = view;
            }
            int version = control.Version;
            var image = await control.CaptureFrameAsync(captureFrame, view);
            if (image == null) continue; // 取图期间切到过 off，重新等待有效模式。
            using (var capture = new CaptureContent(image, 0, 0, _runtime.SystemInfo))
            {
                int current = RunnerContext.Instance.PauseVersion;
                if (current != pauseVersion)
                {
                    lastAngle = null;
                    emaActual = 0;
                    pauseVersion = current;
                }
                var angles = AvatarRecognition.FindRedArrowAngles(capture.CaptureRectArea);
                control.Update(angles.Count > 0, version);
                if (angles.Count > 0)
                {
                    // 始终以最接近屏幕顶部（-90°）的箭头作为目标
                    double bestAngle = 0, bestDiff = double.MaxValue;
                    foreach (var a in angles)
                    {
                        double diff = Math.Abs(AngleDiffDeg(a, -90));
                        if (diff < bestDiff)
                        {
                            bestDiff = diff;
                            bestAngle = a;
                        }
                    }

                    // 当前夹角（红箭头与顶部的角度差）
                    double deviation = AngleDiffDeg(bestAngle, -90);
                    double absDev = Math.Abs(deviation);

                    // EMA 自适应调节（参考恰斯卡平滑转动）：逐步、平滑地调节每度力度，不依赖最近一次、不跳变
                    double nextStep = stepX;
                    if (lastAngle.HasValue && absDev > 0.5)
                    {
                        // 本次实际旋转角（相邻帧目标箭头角差，≈相机旋转给箭头带来的角度变化）
                        double actual = Math.Abs(AngleDiffDeg(bestAngle, lastAngle.Value));
                        nextStep = AdjustRedArrowStep(stepX, actual, absDev, ref emaActual);
                    }

                    // 单次旋转力度（px）= 目标角度（夹角的 33%）× 每度像素系数
                    double appliedStep = absDev * RedArrowTargetRatio * nextStep;
                    int dir = deviation >= 0 ? 1 : -1; // 顶部右侧（deviation>0）→ 右移视角使其回归顶部
                    if (!control.TryRotate((int)(appliedStep * dir * _dpi), down, view))
                    {
                        lastAngle = null;
                        emaActual = 0;
                        continue;
                    }
                    // 暂停或失焦导致本帧未转动时，不能让它改变下一帧的力度。
                    stepX = nextStep;
                    lastAngle = bestAngle;
                }
                else
                {
                    // 未识别到红箭头：仅重置角度反馈基准（lastAngle/emaActual），
                    // 力度 stepX 在连续索敌期间保留，不在此重置；
                    // 期间仅向下下压保持视角最低
                    lastAngle = null;
                    emaActual = 0;
                    if (!control.TryRotate(0, down, view))
                        continue;
                }
            }
            await Task.Delay(RedArrowStepIntervalMs, ct);
        }
    }

    /// <summary>只在有效角度变化时更新反馈，力度触底后也允许按后续反馈回升。</summary>
    internal static double AdjustRedArrowStep(double stepX, double actual, double absDev, ref double emaActual)
    {
        if (actual <= 0.5) return stepX;
        // a) 对实际旋转角做指数移动平均平滑（新值权重 RedArrowEmaNewWeight）
        emaActual = emaActual > 0 ? emaActual * (1 - RedArrowEmaNewWeight) + actual * RedArrowEmaNewWeight : actual;
        // b) 目标角 = 当前夹角的 33%
        double targetDeg = absDev * RedArrowTargetRatio;
        //    因子 = 目标角 / 平滑后实际角：实际角大于目标 → factor<1 → 逐步调小力度；反之逐步调大
        double factor = Math.Clamp(targetDeg / Math.Max(emaActual, 0.01), 0.2, 5.0);
        if (Math.Abs(factor - 1) > 0.1)
        {
            //    力度按 current×factor^步长 逐步趋近（单步受限，防跳变/震荡）
            stepX = Math.Clamp(stepX * Math.Pow(factor, RedArrowStepGain), RedArrowMinStepX, RedArrowMaxStepX);
        }
        return stepX;
    }

    /// <summary>
    /// 角度差归一化到 (-180, 180]（度）
    /// </summary>
    private static double AngleDiffDeg(double a, double b)
    {
        double d = a - b;
        while (d > 180) d -= 360;
        while (d <= -180) d += 360;
        return d;
    }

    /// <summary>日志防刷：同一动作名在1秒内至多输出一次日志</summary>
    private void LogActionOnce(string actionName)
    {
        if (actionName == _lastLoggedActionName && (DateTime.Now - _lastLogTime).TotalSeconds < 1)
        {
            return;
        }
        _lastLoggedActionName = actionName;
        _lastLogTime = DateTime.Now;
        Logger.LogInformation("自动战斗：{Name}", actionName);
    }

    /// <summary>执行战斗前动作</summary>
    private async Task RunPreActions(CombatScenes combatScenes, ConditionEvaluator evaluator)
    {
        if (_strategy.Info.PreActions == null || _strategy.Info.PreActions.Count == 0)
            return;

        Logger.LogInformation("JSON 策略：执行战斗前动作");
        using var capture = _runtime.CaptureToRectArea();
        evaluator.SetCachedCapture(capture);

        foreach (var preAction in _strategy.Info.PreActions)
        {
            if (_ct.IsCancellationRequested) break;

            var firstSpaceIndex = preAction.IndexOf(' ');
            var character = _currentAvatarName;
            var commands = preAction;
            if (firstSpaceIndex > 0)
            {
                character = preAction[..firstSpaceIndex];
                commands = preAction[(firstSpaceIndex + 1)..];
            }

            var cmdList = CombatScriptParser.ParseLineCommands(commands, character);
            var combatScript = new CombatScript([character], cmdList);

            try
            {
                await CombatScriptExecutor.ExecuteAsync(_runtime, combatScript, _ct, Logger, combatScenes);
            }
            catch (RetryException e)
            {
                Logger.LogWarning("战斗前动作要求中断当前战斗：{Msg}", e.Message);
                throw;
            }
            Logger.LogInformation("战斗前动作：{Action}", preAction);
            await _runtime.Delay(300, _ct);
        }
    }

    /// <summary>
    /// 检查并记录屏幕分辨率
    /// </summary>
    private void LogScreenResolution()
    {
        AssertUtils.CheckGameResolution(_runtime, "自动战斗");
    }
}
