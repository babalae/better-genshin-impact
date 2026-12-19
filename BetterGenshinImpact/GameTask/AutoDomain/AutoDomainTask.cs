using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;
using BetterGenshinImpact.GameTask.AutoFight.Assets;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.GameTask.AutoPathing.Suspend;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notification.Model;
using BetterGenshinImpact.Core.Mask;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.Service.Notification.Model.Enum;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using static Vanara.PInvoke.Kernel32;
using static Vanara.PInvoke.User32;
using BetterGenshinImpact.GameTask.I18n;
using System.Globalization;
using System.Text.RegularExpressions;
using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using System.Collections.ObjectModel;
using BetterGenshinImpact.Core.Script.Dependence;
using BetterGenshinImpact.GameTask.AutoDomain.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Reward;
using Compunet.YoloSharp;
using Microsoft.Extensions.DependencyInjection;
using BetterGenshinImpact.GameTask.AutoCombo;
using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.GameTask.AutoCombo.ComboRun;
using BetterGenshinImpact.GameTask.AutoFight;

namespace BetterGenshinImpact.GameTask.AutoDomain;

public partial class AutoDomainTask : ISoloTask<Dictionary<string, int>>
{
    public string Name => "自动秘境";

    private readonly AutoDomainParam _taskParam;

    private BgiYoloPredictor _predictor = null!;

    private readonly AutoDomainConfig _config;

    private readonly CombatScriptBag? _combatScriptBag;
    private readonly string? _jsonCombatStrategyPath;

    /// <summary>策略为自动连招（LLM 行为树）时为 true：进本前调用 LLM 建树，循环战斗中 Tick 该树</summary>
    private readonly bool _useComboStrategy;

    /// <summary>建树任务：未配置 PartyName 时进本前启动、与传送进本并行；配置了 PartyName 时为 null，进本后切队再启动</summary>
    private Task<ComboTreeSession>? _comboBuildTask;

    /// <summary>后台建树的取消源：链接主令牌，秘境流程结束时取消，避免宿主异常退出后建树白跑</summary>
    private CancellationTokenSource? _comboBuildCts;
    private readonly Dictionary<string, int> _rewardSummary = new();

    private CancellationToken _ct;

    private ObservableCollection<OneDragonFlowConfig> ConfigList = [];

    private readonly string challengeCompletedLocalizedString;
    private readonly string autoLeavingLocalizedString;
    private readonly string skipLocalizedString;
    private readonly string leyLineDisorderLocalizedString;
    private readonly string clickanywheretocloseLocalizedString;
    private readonly string matchingChallengeString;
    private readonly string rapidformationString;
    private readonly string limitedFullyString;
    private readonly string limitedFullyAllString;
    private readonly string singlePlayerChallengeString;
    private readonly string startChallengeString;
    private readonly string retryDomainPromptPattern;
    private readonly string petrifiedTreeString;
    private readonly string insufficientCountString;
    private readonly string replenishResinString;
    private readonly string cancelButtonString;

    private List<ResinUseRecord> _resinPriorityListWhenSpecifyUse;

    public AutoDomainTask(AutoDomainParam taskParam)
    {
        _taskParam = taskParam;
        _guideCustomTargets = TrainingGuide.TrainingGuideCustomTargets.Parse(taskParam.TrainingTargetsJson);
        _config = TaskContext.Instance().Config.AutoDomainConfig;

        if (AutoFightParam.ComboStrategyName.Equals(_taskParam.CombatStrategyPath))
        {
            _useComboStrategy = true;
            Logger.LogInformation("自动秘境：检测到自动连招策略，将使用LLM行为树");
        }
        else if (_taskParam.CombatStrategyPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            _jsonCombatStrategyPath = _taskParam.CombatStrategyPath;
            Logger.LogInformation("自动秘境：检测到JSON策略文件，将使用JSON战斗引擎");
        }
        else
        {
            _combatScriptBag = CombatScriptParser.ReadAndParse(_taskParam.CombatStrategyPath);
        }

        _resinPriorityListWhenSpecifyUse = ResinUseRecord.BuildFromDomainParam(taskParam);

        this.challengeCompletedLocalizedString = GameTextService.Instance.Get(GameTextKeys.Domain.ChallengeCompleted);
        this.autoLeavingLocalizedString = GameTextService.Instance.Get(GameTextKeys.Domain.AutoLeaving);
        this.skipLocalizedString = GameTextService.Instance.Get(GameTextKeys.Common.Skip);
        this.leyLineDisorderLocalizedString = GameTextService.Instance.Get(GameTextKeys.Domain.LeyLineDisorder);
        this.clickanywheretocloseLocalizedString = GameTextService.Instance.Get(GameTextKeys.Common.ClickAnywhereToClose);
        this.matchingChallengeString = GameTextService.Instance.Get(GameTextKeys.Domain.MatchingChallenge);
        this.rapidformationString = GameTextService.Instance.Get(GameTextKeys.Domain.QuickSetup);
        this.limitedFullyString = GameTextService.Instance.Get(GameTextKeys.Domain.LimitedTimeFullyOpen);
        this.limitedFullyAllString = GameTextService.Instance.Get(GameTextKeys.Domain.LimitedTimeOpen);
        this.singlePlayerChallengeString = GameTextService.Instance.Get(GameTextKeys.Domain.SinglePlayerChallenge);
        this.startChallengeString = GameTextService.Instance.Get(GameTextKeys.Domain.StartChallenge);
        this.retryDomainPromptPattern = GameTextService.Instance.Get(GameTextKeys.Domain.RetryPrompt);
        this.petrifiedTreeString = GameTextService.Instance.Get(GameTextKeys.Domain.PetrifiedTree);
        this.insufficientCountString = GameTextService.Instance.Get(GameTextKeys.Resin.Insufficient);
        this.replenishResinString = GameTextService.Instance.Get(GameTextKeys.Resin.ReplenishOriginal);
        this.cancelButtonString = GameTextService.Instance.Get(GameTextKeys.Common.Cancel);
    }

    /// <summary>
    /// 解析"使用"按键的本地化匹配串。独立于实例字段，因为 <see cref="PressUseResin(List{Region}, string, string)"/>
    /// 是 static 的，且被 AutoLeyLineOutcropTask/AutoStygianOnslaughtTask 等其他任务类共享调用。
    /// </summary>
    private static string ResolveUseButtonPattern()
    {
        return GameTextService.Instance.Get(GameTextKeys.Common.Use);
    }

    /// <summary>
    /// 树脂中文名（配置与调用方内部使用）→ 游戏文本 key
    /// </summary>
    private static readonly FrozenDictionary<string, string> ResinNameGameTextKeys = new Dictionary<string, string>
    {
        ["原粹树脂"] = GameTextKeys.Resin.Original,
        ["浓缩树脂"] = GameTextKeys.Resin.Condensed,
        ["须臾树脂"] = GameTextKeys.Resin.Transient,
        ["脆弱树脂"] = GameTextKeys.Resin.Fragile,
    }.ToFrozenDictionary();

    /// <summary>
    /// 解析树脂名称的本地化匹配串，同一个 idiom 用于 <see cref="PressUseResin(List{Region}, string, string)"/>。
    /// <paramref name="resinName"/> 是内部使用的中文 key（20/40 原粹树脂已在调用前折叠为"原粹树脂"）；
    /// 未登记的名称（例如调用方已经传入本地化后的值）原样返回，因此对已本地化的调用方是无操作的、向后兼容的。
    /// </summary>
    private static string ResolveResinNamePattern(string resinName)
    {
        return ResinNameGameTextKeys.TryGetValue(resinName, out var key)
            ? GameTextService.Instance.Get(key)
            : resinName;
    }

    private static RecognitionObject GetConfirmRa(params string[] targetText)
    {
        using var screenArea = CaptureToRectArea();
        var x = (int)(screenArea.Width * 0.5);
        var y = (int)(screenArea.Height * 0.5);
        var width = (int)(screenArea.Width * 0.5);
        var height = (int)(screenArea.Height * 0.5);
        return RecognitionObject.OcrMatch(x, y, width, height, targetText);
    }

    Task ISoloTask.Start(CancellationToken ct) => Start(ct);

    public async Task<Dictionary<string, int>> Start(CancellationToken ct)
    {
        using var predictor = App.ServiceProvider.GetRequiredService<BgiOnnxFactory>().CreateYoloPredictor(BgiOnnxModel.BgiTree);
        _predictor = predictor;
        _ct = ct;
        _rewardSummary.Clear();

        _guidePlanning = _guideCustomTargets != null ||
            (_taskParam.DomainName == TrainingGuideOption && _taskParam.TrainingGuideCalculateRunsEnabled);
        using var diagnostics = TrainingGuideDiagnostics.Begin(_guidePlanning && _taskParam.TrainingGuideDiagnosticsEnabled, Logger);
        if (TrainingGuideDiagnostics.Enabled)
        {
            Logger.LogInformation("培养计划详细判断保存至 {Path}，按日期统一记录", TrainingGuideDiagnostics.DirectoryPath);
            TrainingGuideDiagnostics.Detail("培养任务开始：{StartedAt:O}", DateTime.Now);
        }
        ResetTrainingGuideState();

        Init();
        CheckGuideRewardResolution();

        // 自动吃药只在本次秘境期间启用，返回（含异常）时撤销
        using var autoEatLease = _config.AutoEat ? TaskTriggerDispatcher.Instance().AddTrigger("AutoEat") : null;

        Notify.Event(NotificationEvent.DomainStart).Success("自动秘境启动");

        // 自动连招：秘境外识别队伍后启动 LLM 后台建树，
        // 建树与传送进本并行，战斗启动前在 StartComboFight 中等待其完成；
        // 建树令牌链接主令牌，秘境流程结束（含异常退出）时在 finally 中取消
        if (_useComboStrategy)
        {
            if (string.IsNullOrEmpty(_taskParam.PartyName))
            {
                var avatars = await AutoComboBuildTask.EnsureMainUiAndRecognizeTeamAsync(Logger, ct);
                Logger.LogInformation("自动秘境：识别队伍：{Avatars}，后台启动 LLM 建树", string.Join("、", avatars.Select(a => a.Name)));

                var config = TaskContext.Instance().Config.AutoComboBuildConfig;
                _comboBuildCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _comboBuildTask = AutoComboBuildTask.BuildComboTreeAsync(avatars, config, Logger, _comboBuildCts.Token);
            }
        }

        try
        {
            // 复活重试
            for (var i = 0; i < _config.ReviveRetryCount; i++)
            {
                try
                {
                    if (_guidePlanning) await RunTrainingGuidePlan();
                    else await DoDomain();
                    // 其他场景不重试
                    break;
                }
                catch (RetryException e)
                {
                    // 只有选择了秘境的时候才会重试
                    if (!string.IsNullOrEmpty(_taskParam.DomainName))
                    {
                        var msg = e.Message;
                        if (msg.Contains("复活"))
                        {
                            msg = "存在角色死亡，复活后重试秘境...";
                        }

                        Logger.LogWarning("自动秘境：{Text}", msg);
                        await Delay(2000, ct);
                        Notify.Event(NotificationEvent.DomainRetry).Error(msg);
                        continue;
                    }

                    throw;
                }
            }
            await Delay(2000, ct);
            await Bv.WaitForMainUi(_ct, 30);
            await Delay(2000, ct);

            await ArtifactSalvage();
            DomainNotificationData.CreateSuccess(NotificationEvent.DomainEnd, "自动秘境结束", _rewardSummary).Send();
            return new Dictionary<string, int>(_rewardSummary);
        }
        finally
        {
            // 正常结束时建树任务早已完成（已在按 F 前 await），取消是空操作；异常退出时立即掐断后台 LLM 请求
            if (_comboBuildCts != null)
            {
                await _comboBuildCts.CancelAsync();
                _comboBuildCts.Dispose();
                _comboBuildCts = null;
            }
        }
    }

    private async Task DoDomain()
    {
        // 传送到秘境
        await TpDomain();
        // 切换队伍
        // await SwitchParty(_taskParam.PartyName);

        // 前置进入秘境
        await EnterDomain();

        var combatScenes = new CombatScenes();
        for (var i = 0; i < _taskParam.DomainRoundNum; i++)
        {
            // 0. 关闭秘境提示
            Logger.LogDebug("0. 关闭秘境提示");
            await CloseDomainTip();

            if (_useComboStrategy)
            {
                ESkillCdTracker.Clear();
                // 自动连招策略：战斗引擎内部初始化队伍，无需TXTSpecific步骤

                // PartyName 非空：切队发生在 EnterDomain 的秘境挑战页，
                // 此时再根据切换后的实际战斗队伍进行构建
                if (_comboBuildTask == null)
                {
                    var avatars = await AutoComboBuildTask.EnsureMainUiAndRecognizeTeamAsync(Logger, _ct);
                    Logger.LogInformation("自动秘境：识别队伍：{Avatars}，启动 LLM 建树", string.Join("、", avatars.Select(a => a.Name)));

                    var config = TaskContext.Instance().Config.AutoComboBuildConfig;
                    _comboBuildCts = CancellationTokenSource.CreateLinkedTokenSource(_ct);
                    _comboBuildTask = AutoComboBuildTask.BuildComboTreeAsync(avatars, config, Logger, _comboBuildCts!.Token);
                }

                if (!_comboBuildTask.IsCompleted)
                {
                    Logger.LogInformation("自动秘境：{Text}", "0. 等待 LLM 建树完成");
                }
                await _comboBuildTask; // 建树失败在此抛出快速结束任务，结果由 StartComboFight 内再次 await 获取

                // 1. 走到钥匙处启动
                Logger.LogInformation("自动秘境：{Text}", "1. 走到钥匙处启动");
                await WalkToPressF();

                // 2. 执行战斗（LLM行为树）
                Logger.LogInformation("自动秘境：{Text}", "2. 执行战斗策略(自动连招)");
                await StartComboFight();
            }
            else if (_jsonCombatStrategyPath != null)
            {
                ESkillCdTracker.Clear();
                // JSON策略：战斗引擎内部初始化队伍，无需TXTSpecific步骤
                // 1. 走到钥匙处启动
                Logger.LogInformation("自动秘境：{Text}", "1. 走到钥匙处启动");
                await WalkToPressF();

                // 2. 执行战斗（JSON战斗引擎）
                Logger.LogInformation("自动秘境：{Text}", "2. 执行战斗策略(JSON)");
                await StartJsonFight();
            }
            else
            {
                //0.5. 初始化队伍，只执行一次
                if (i == 0)
                {
                    combatScenes = new CombatScenes().InitializeTeam(CaptureToRectArea());
                }

                RetryTeamInit(combatScenes);

                // 0. 切换到第一个角色
                var combatCommands = FindCombatScriptAndSwitchAvatar(combatScenes);

                // 1. 走到钥匙处启动
                Logger.LogInformation("自动秘境：{Text}", "1. 走到钥匙处启动");
                await WalkToPressF();

                // 2. 执行战斗（战斗线程、视角线程、检测战斗完成线程）
                Logger.LogInformation("自动秘境：{Text}", "2. 执行战斗策略");
                await StartFight(combatScenes, combatCommands);
                combatScenes.AfterTask();
            }
            EndFightWait();

            // 3. 寻找石化古树 并左右移动直到石化古树位于屏幕中心
            Logger.LogInformation("自动秘境：{Text}", "3. 寻找石化古树");
            await FindPetrifiedTree();

            // 4. 走到石化古树处
            Logger.LogInformation("自动秘境：{Text}", "4. 走到石化古树处");
            await WalkToPetrifiedTree();

            // 5. 快速领取奖励并判断是否有下一轮
            Logger.LogInformation("自动秘境：{Text}", "5. 领取奖励");
            if (!await GettingTreasure())
            {
                if (_guidePlanning && _guideNextAction == GuideNextAction.AdvancePlan)
                    Logger.LogInformation("培养计划：当前入口执行结束，退出后按缓存计划选择下一步");
                else
                    Logger.LogInformation("体力耗尽或者设置轮次已达标，结束自动秘境");
                break;
            }
        }
    }

    private void Init()
    {
        LogScreenResolution();

        if (_taskParam.SpecifyResinUse)
        {
            Logger.LogInformation("→ {Text} 指定使用树脂", "自动秘境，");
        }
        else
        {
            Logger.LogInformation("→ {Text} 用尽所有浓缩树脂和原粹树脂后结束", "自动秘境，");
        }
    }

    private void LogScreenResolution()
    {
        var gameScreenSize = SystemControl.GetGameScreenRect(TaskContext.Instance().GameHandle);
        if (gameScreenSize.Width * 9 != gameScreenSize.Height * 16)
        {
            Logger.LogError("游戏窗口分辨率不是 16:9 ！当前分辨率为 {Width}x{Height} , 非 16:9 分辨率的游戏无法正常使用自动秘境功能 !",
                gameScreenSize.Width, gameScreenSize.Height);
            throw new Exception("游戏窗口分辨率不是 16:9");
        }

        if (gameScreenSize.Width < 1920 || gameScreenSize.Height < 1080)
        {
            Logger.LogWarning("游戏窗口分辨率小于 1920x1080 ！当前分辨率为 {Width}x{Height} , 小于 1920x1080 的分辨率的游戏可能无法正常使用自动秘境功能 !",
                gameScreenSize.Width, gameScreenSize.Height);
        }
    }

    private void RetryTeamInit(CombatScenes combatScenes)
    {
        if (!combatScenes.CheckTeamInitialized())
        {
            combatScenes.InitializeTeam(CaptureToRectArea());
            if (!combatScenes.CheckTeamInitialized())
            {
                throw new Exception("识别队伍角色失败，请在较暗背景下重试，比如游戏时间调整成夜晚。或者直接使用强制指定当前队伍角色的功能。");
            }
        }
    }

    private async Task TpDomain()
    {
        // 初次进入及切换目标共用传送路径，不复用上一轮画面坐标。
        _guideEntryPositions.Clear();
        if (_taskParam.DomainName == TrainingGuideOption && !_guidePlanning)
        {
            _guideDomainName = null;
            _guideDomainName = (await ScanGuideDomains(firstOnly: true)).FirstOrDefault()
                ?? throw new InvalidOperationException("提升指南：没有可用的材料秘境，停止任务");
        }
        // 传送到秘境
        if (!string.IsNullOrEmpty(_guideDomainName ?? _taskParam.DomainName))
        {
            if (MapLazyAssets.Get().DomainPositionMap.TryGetValue(_guideDomainName ?? _taskParam.DomainName, out var domainPosition))
            {
                Logger.LogInformation("自动秘境：传送到秘境{Text}", _guideDomainName ?? _taskParam.DomainName);
                await new TpTask(_ct).Tp(domainPosition.X, domainPosition.Y);
                await Delay(1000, _ct);
                if (!await Bv.WaitForMainUi(_ct) && _guidePlanning)
                    throw new InvalidOperationException("传送后未确认回到主界面，停止接近秘境入口");

                await ApproachDomainEntrance(_guideDomainName ?? _taskParam.DomainName);
                await Delay(300, _ct);

            }
            else
            {
                Logger.LogError("自动秘境：未找到对应的秘境{Text}的传送点", _taskParam.DomainName);
                throw new Exception($"未找到对应的秘境{_taskParam.DomainName}的传送点");
            }
        }
    }

    /// <summary>
    /// 接近秘境入口；已有交互提示时无需移动，普通任务和培养计划共用此逻辑。
    /// </summary>
    private async Task ApproachDomainEntrance(string domainName)
    {
        var menuFound = false;
        AutoPickAssets pickAssets;
        using (var gameCaptureRegion = CaptureToRectArea())
        {
            pickAssets = AutoPickAssets.Get(gameCaptureRegion, TaskContext.Instance().Config.AutoPickConfig.PickKey);
            using var interaction = gameCaptureRegion.Find(pickAssets.PickRo);
            if (interaction.IsExist()) return;
        }
        try
        {
            if ("芬德尼尔之顶".Equals(domainName))
            {
                menuFound = await NewRetry.WaitForElementAppear(
                    pickAssets.PickRo,
                    () => InputHub.Foreground.SimulateAction(GIActions.MoveBackward, KeyType.KeyDown),
                    _ct,
                    20,
                    500
                );
                InputHub.Foreground.SimulateAction(GIActions.MoveBackward, KeyType.KeyUp);
            }
            else if ("无妄引咎密宫".Equals(domainName))
            {
                InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
                await Delay(500, _ct);
                InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);

                menuFound = await NewRetry.WaitForElementAppear(
                    pickAssets.PickRo,
                    () => InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyDown),
                    _ct,
                    20,
                    500
                );
                InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyUp);
            }
            else if ("太山府".Equals(domainName))
            {
                menuFound = await NewRetry.WaitForElementAppear(
                    pickAssets.PickRo,
                    () => { },
                    _ct,
                    20,
                    500
                );
            }
            else
            {
                menuFound = await NewRetry.WaitForElementAppear(
                    pickAssets.PickRo,
                    () => InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown),
                    _ct,
                    20,
                    500
                );
                InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
            }

        }
        finally
        {
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
            InputHub.Foreground.SimulateAction(GIActions.MoveBackward, KeyType.KeyUp);
            InputHub.Foreground.SimulateAction(GIActions.MoveLeft, KeyType.KeyUp);
        }

        if (!menuFound)
        {
            throw new Exception("请检查是否在秘境门前");
        }
    }

    /// <summary>
    /// 切换队伍
    /// </summary>
    /// <param name="partyName"></param>
    /// <returns></returns>
    private async Task<bool> SwitchParty(string? partyName)
    {
        if (!string.IsNullOrEmpty(partyName))
        {
            var b = await new SwitchPartyTask().Start(partyName, _ct);
            await Delay(500, _ct);
            return b;
        }

        return true;
    }

    private async Task EnterDomain()
    {
        AutoFightAssets fightAssets;
        AutoPickAssets pickAssets;
        using (var gameCaptureRegion = CaptureToRectArea())
        {
            fightAssets = AutoFightAssets.Get(gameCaptureRegion);
            pickAssets = AutoPickAssets.Get(gameCaptureRegion, TaskContext.Instance().Config.AutoPickConfig.PickKey);
        }

        var domainName = _guideDomainName ?? _taskParam.DomainName;
        if (!string.IsNullOrEmpty(domainName)
            && MapLazyAssets.Get().DomainPositionMap.TryGetValue(domainName, out var domainPosition)
            && "至冬".Equals(domainPosition.Country, StringComparison.Ordinal))
        {
            var domainOptionName = domainPosition.Name ?? domainName;
            Logger.LogInformation("自动秘境：至冬秘境使用文本OCR选择交互项 {Text}", domainOptionName);
            if (!await new ChooseFOptionTask().SingleSelectText(domainOptionName, _ct))
            {
                Logger.LogWarning("未能通过文本OCR选择秘境，直接F");
                await NewRetry.WaitForElementDisappear(
                    pickAssets.PickRo,
                    () => InputHub.Foreground.Keyboard.KeyPress(pickAssets.PickVk),
                    _ct,
                    20,
                    500
                );
            }

            // 交互输入生效和截图源刷新都存在延迟，等待交互键消失后再识别秘境菜单。
            await NewRetry.WaitForElementDisappear(
                pickAssets.PickRo,
                (Action?)null,
                _ct,
                20,
                500
            );
        }
        else
        {
            await NewRetry.WaitForElementDisappear(
                pickAssets.PickRo,
                () => InputHub.Foreground.Keyboard.KeyPress(pickAssets.PickVk),
                _ct,
                20,
                500
            );
        }
        // 培养指南只等待入口菜单，不在选择前检查挑战按钮或解锁状态。
        using var menuScreen = CaptureToRectArea();
        var menuFound = await NewRetry.WaitForElementAppear(
            (_guidePlanning || _taskParam.DomainName == TrainingGuideOption)
                ? RecognitionObject.OcrMatch(0, 0, menuScreen.Width * .47, menuScreen.Height * .12, "秘境入口")
                : GetConfirmRa(singlePlayerChallengeString),
            null,//只等待,不执行操作
            _ct,
            20,
            500
        );
        if (!menuFound)
        {
            if (_guidePlanning || _taskParam.DomainName == TrainingGuideOption)
                throw new InvalidOperationException("未确认秘境入口菜单，停止培养任务");
            Logger.LogWarning("单人挑战 按键未出现，请检查是否已进入秘境页面");
        }

        using var limitedFullyStringRa = CaptureToRectArea();
        var limitedFullyStringRaocrList =
            limitedFullyStringRa.FindMulti(RecognitionObject.Ocr(0, 0, limitedFullyStringRa.Width * 0.5,
                limitedFullyStringRa.Height * 0.5));
        var limitedFullyStringRaocrListdone = limitedFullyStringRaocrList.LastOrDefault(t =>
            Regex.IsMatch(t.Text, this.limitedFullyString) || Regex.IsMatch(t.Text, this.limitedFullyAllString));
        // 检测是否为限时全开秘境
        if (limitedFullyStringRaocrListdone != null)
        {
            Logger.LogInformation("自动秘境：{Text}", "检测到秘境限时全开");
        }
        foreach (var region in limitedFullyStringRaocrList) region.Dispose();

        var serverTime = ServerTimeHelper.GetServerTimeNow();
        if (_guidePlanning || _taskParam.DomainName == TrainingGuideOption)
        {
            var allOpen = serverTime is { DayOfWeek: DayOfWeek.Sunday, Hour: >= 4 }
                || serverTime is { DayOfWeek: DayOfWeek.Monday, Hour: < 4 }
                || limitedFullyStringRaocrListdone != null;
            await SelectTrainingGuideLevel(allOpen);
        }
        else if (serverTime is { DayOfWeek: DayOfWeek.Sunday, Hour: >= 4 } || serverTime is { DayOfWeek: DayOfWeek.Monday, Hour: < 4 } || limitedFullyStringRaocrListdone != null)
        {
            using var ra0 = CaptureToRectArea();
            using var artifactArea = ra0.Find(RecognitionAssets.Get("AutoFight", "ArtifactArea", ra0)); //检测是否为圣遗物副本
            if (artifactArea.IsEmpty())
            {
                if (int.TryParse(_taskParam.SundaySelectedValue, out int sundaySelectedValue))
                {
                    if (sundaySelectedValue > 0)
                    {
                        Logger.LogInformation(limitedFullyStringRaocrListdone != null ? "自动秘境：限时全开秘境奖励序号 {sundaySelectedValue}" : "自动秘境：周日设置了秘境奖励序号 {sundaySelectedValue}", sundaySelectedValue);
                        using var abnormalscreenRa = CaptureToRectArea();
                        GlobalMethod.MoveMouseTo(abnormalscreenRa.Width / 4, abnormalscreenRa.Height / 2); //移到左侧
                        for (var i = 0; i < 100; i++)
                        {
                            InputHub.Foreground.Mouse.VerticalScroll(-1);
                            await Delay(10, _ct);
                        }

                        await Delay(400, _ct);

                        using var abnormalRa = CaptureToRectArea();
                        var ocrList =
                            abnormalRa.FindMulti(RecognitionObject.Ocr(0, 0, abnormalRa.Width * 0.5,
                                abnormalRa.Height));
                        var done = ocrList.LastOrDefault(t =>
                            Regex.IsMatch(t.Text, this.leyLineDisorderLocalizedString));
                        if (done != null)
                        {
                            await Delay(300, _ct);

                            switch (sundaySelectedValue)
                            {
                                case 1:
                                    GlobalMethod.Click(done.X, done.Y - abnormalRa.Height / 5);
                                    break;
                                case 2:
                                    GlobalMethod.Click(done.X, done.Y - abnormalRa.Height / 10);
                                    break;
                                case 3:
                                    GlobalMethod.Click(done.X, done.Y);
                                    break;
                                default:
                                    Logger.LogWarning("无效的 sundaySelectedValue 值: {sundaySelectedValue}",
                                        sundaySelectedValue);
                                    break;
                            }
                        }
                    }
                    else
                    {
                        Logger.LogInformation(limitedFullyStringRaocrListdone != null ? "自动秘境：限时全开秘境未设置特定秘境奖励" : "自动秘境：周日秘境未设置特定秘境奖励");
                    }
                }
                else
                {
                    Logger.LogWarning(_taskParam.SundaySelectedValue == "" ? "未设置秘境奖励序号" : "设置秘境奖励序号错误，请检查配置页面");
                }
            }

            await Delay(300, _ct);
        }

        // 点击单人挑战确认并等待队伍界面--使用图像模版匹配的方法，也可以使用文字OCR的方法识别“单人挑战”直到消失
        await NewRetry.WaitForElementAppear(
            ElementRecognition.Get("PartyBtnChooseView"),
            () =>
            {
                using var ra = CaptureToRectArea();
                var ra2 = ra.Find(RecognitionAssets.Get("AutoFight", "Confirm", ra));
                if (!ra2.IsEmpty())
                {
                    ra2.Click();
                    ra2.Dispose();
                    Logger.LogInformation("自动秘境：点击 {Text}", singlePlayerChallengeString);
                }

                using var confirmRectArea2 = ra.Find(RecognitionObject.Ocr(ra.Width * 0.263, ra.Height * 0.32,
                    ra.Width - ra.Width * 0.263 * 2, ra.Height - ra.Height * 0.32 - ra.Height * 0.353));
                if (confirmRectArea2.IsExist() && Regex.IsMatch(confirmRectArea2.Text, retryDomainPromptPattern))
                {
                    Logger.LogWarning("自动秘境：检测到树脂不足提示：{Text}", confirmRectArea2.Text);
                    throw new Exception("当前树脂不足，自动秘境停止运行。");
                }
            },
            _ct,
            10,
            1000
        );

        // 等待队伍选择界面出现
        var teamUiFound = await NewRetry.WaitForElementAppear(
            ElementRecognition.Get("PartyBtnChooseView"),
            () => { Logger.LogInformation("自动秘境：进入 {Text}", "队伍选择界面"); },
            _ct,
            10,
            1000
        );
        if (!teamUiFound)
        {
            Logger.LogWarning("队伍选择界面未出现，跳过切换队伍。");
        }
        else
        {
            await SwitchParty(_taskParam.PartyName);
        }

        // 点击开始挑战确认并等待“开始挑战”文字消失
        var startFightFound = await NewRetry.WaitForElementDisappear(
            GetConfirmRa(startChallengeString),
            screen =>
            {
                screen.Find(RecognitionAssets.Get("AutoFight", "Confirm", screen), ra =>
                {
                    ra.Click();
                    ra.Dispose();
                    Logger.LogInformation("自动秘境：点击 {Text}", startChallengeString);
                });
            },
            _ct,
            10,
            1000
        );
        if (!startFightFound)
        {
            Logger.LogWarning("开始挑战按钮未出现或未能点击。");
        }

        // 载入
        await Delay(1000, _ct);
    }

    private async Task CloseDomainTip()
    {
        //先等待秘境提示出现,如果直接出现Enter也属于完成条件
        var domainTipFound = await NewRetry.WaitForAction(() =>
        {
            using var ra = CaptureToRectArea();

            var ocrList = ra.FindMulti(RecognitionObject.Ocr(0, ra.Height * 0.2, ra.Width, ra.Height * 0.6));
            var ocrListLeft = ra.Find(RecognitionAssets.Get("AutoFight", "AbnormalIcon", ra));
            return (ocrList.Any(t => t.Text.Contains(leyLineDisorderLocalizedString) ||
                                     t.Text.Contains(clickanywheretocloseLocalizedString))) || ocrListLeft.IsExist();
        }, _ct, 40, 500);
        if (!domainTipFound)
        {
            Logger.LogWarning("秘境提示未出现或未能点击。");
        }

        //持续点击，直到左下角出现目标文字
        var leftBottomFound = await NewRetry.WaitForAction(() =>
        {
            using var ra = CaptureToRectArea();
            var ocrList = ra.FindMulti(RecognitionObject.Ocr(0, ra.Height * 0.2, ra.Width, ra.Height * 0.6));
            // 查找目标文字
            var done = ocrList.FirstOrDefault(t =>
                Regex.IsMatch(t.Text, this.leyLineDisorderLocalizedString) ||
                Regex.IsMatch(t.Text, this.clickanywheretocloseLocalizedString));
            if (done != null)
            {
                done.Click();
                done.Dispose();
                Logger.LogInformation("自动秘境：点击 {Text}", done.Text);
            }

            // 检查左下角区域是否还存在目标文字，消失则继续，存在则结束
            using var leftBottom = CaptureToRectArea();
            var leftBottomOcr = leftBottom.Find(RecognitionAssets.Get("AutoFight", "AbnormalIcon", leftBottom));
            return leftBottomOcr.IsExist();
        }, _ct, 20, 500);
        if (!leftBottomFound)
        {
            //尝试随意点击一下右下角
            GameCaptureRegion.GameRegion1080PPosClick(1515, 892);
            Logger.LogWarning("秘境提示未出现或未能点击。");
        }

        await Delay(500, _ct);
    }

    private List<CombatCommand> FindCombatScriptAndSwitchAvatar(CombatScenes combatScenes)
    {
        var combatCommands = _combatScriptBag.FindCombatScript(combatScenes.GetAvatars());
        var avatar = combatScenes.SelectAvatar(combatCommands[0].Name);
        avatar?.SwitchWithoutCts();
        Sleep(200);
        return combatCommands;
    }

    /// <summary>
    /// 走到钥匙处启动
    /// </summary>
    private async Task WalkToPressF()
    {
        if (_ct.IsCancellationRequested)
        {
            return;
        }

        await Task.Run((Action)(() =>
        {
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
            Sleep(30, _ct);
            // 组合键好像不能直接用 postmessage
            if (!_config.WalkToF)
            {
                InputHub.Foreground.SimulateAction(GIActions.SprintKeyboard, KeyType.KeyDown);
            }

            try
            {
                var startTime = DateTime.Now;
                while (!_ct.IsCancellationRequested)
                {
                    using var gameCaptureRegion = Common.TaskControl.CaptureToRectArea();
                    var pickAssets = AutoPickAssets.Get(gameCaptureRegion, TaskContext.Instance().Config.AutoPickConfig.PickKey);
                    using var fRectArea = gameCaptureRegion.Find(pickAssets.PickRo);
                    if (fRectArea.IsEmpty())
                    {
                        Sleep(100, _ct);
                    }
                    else
                    {
                        Logger.LogInformation("检测到交互键");
                        InputHub.Foreground.Keyboard.KeyPress(pickAssets.PickVk);
                        break;
                    }

                    // 超时直接放弃整个秘境
                    if (DateTime.Now - startTime > TimeSpan.FromSeconds(60))
                    {
                        Logger.LogWarning("自动秘境：{Text}", "前往目标位置处超时，如果选择了秘境名称，将在传送后重试秘境！");
                        Avatar.TpForRecover(_ct, new RetryException("前往目标位置处超时，先传送到七天神像，然后重试秘境"));
                    }
                }
            }
            finally
            {
                InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
                Sleep(50);
                if (!_config.WalkToF)
                {
                    InputHub.Foreground.SimulateAction(GIActions.SprintKeyboard, KeyType.KeyUp);
                }
            }
        }), _ct);
    }

    /// <summary>
    /// 走到石化古树处：使用实时古树检测闭环回正与失速绕行，避免被秘境中心实体挡偏或卡死。
    /// </summary>
    private async Task WalkToPetrifiedTree()
    {
        if (_ct.IsCancellationRequested)
        {
            return;
        }

        // 桌面端与 WebSdk（Viewport.DpiScale 恒为 1）均由闭环自适应增益直接收敛，不再保留无效 DPI 覆盖分支
        var planner = new PetrifiedTreeApproachPlanner(_config.WalkToF);
        using var host = new AutoDomainTreeApproachHost(this);
        var runner = new PetrifiedTreeApproachRunner(planner, host);

        await Task.Run(() => runner.RunAsync(_ct), _ct);
    }

    /// <summary>
    /// 单帧截图视图适配器：复用同一帧完成交互键检测、古树推理与小地图朝向读取。
    /// </summary>
    private sealed class AutoDomainFrameCapture(AutoDomainTask owner) : IApproachFrameCapture
    {
        private readonly ImageRegion _region = Common.TaskControl.CaptureToRectArea();

        public int Width => _region.Width;

        public int Height => _region.Height;

        public bool TryFindInteractKey(out VK interactKey)
        {
            var pickAssets = AutoPickAssets.Get(_region, TaskContext.Instance().Config.AutoPickConfig.PickKey);
            using var fRectArea = _region.Find(pickAssets.PickRo);
            if (fRectArea.IsEmpty())
            {
                interactKey = default;
                return false;
            }

            interactKey = pickAssets.PickVk;
            return true;
        }

        public TreeBounds? DetectTree()
        {
            var rect = owner.DetectTree(_region);
            return rect != default ? new TreeBounds(rect.X, rect.Y, rect.Width, rect.Height) : null;
        }

        public float ComputeCameraAngle()
        {
            return CameraOrientation.Compute(_region.SrcMat);
        }

        public void Dispose()
        {
            _region.Dispose();
        }
    }

    /// <summary>
    /// 自动秘境任务宿主适配器，将执行器动作映射为游戏截图、前台输入、暂停感知与超时传送重试。
    /// </summary>
    private sealed class AutoDomainTreeApproachHost : IPetrifiedTreeApproachHost, ISuspendable, IDisposable
    {
        private readonly AutoDomainTask _owner;
        private readonly TimeProvider _timeProvider = TimeProvider.System;
        private readonly object _suspendLock = new();
        private readonly string _suspendKey = $"AutoDomainTreeApproach-{Guid.NewGuid():N}";
        private bool _isSuspended;
        private long _suspendStartTimestamp;
        private TimeSpan _pendingSuspendedDuration;
        private bool _hasPendingSuspend;

        public AutoDomainTreeApproachHost(AutoDomainTask owner)
        {
            _owner = owner;
            // 接入 TaskControl.TrySuspend 暂停通知：暂停时经当前后端主动释放 5 个移动键，恢复时兜底补发并扣除暂停时长
            RunnerContext.Instance.SuspendableDictionary[_suspendKey] = this;
        }

        public bool IsSuspended
        {
            get
            {
                lock (_suspendLock)
                {
                    return _isSuspended;
                }
            }
        }

        public void Suspend()
        {
            var enteredSuspend = false;
            lock (_suspendLock)
            {
                if (!_isSuspended)
                {
                    _isSuspended = true;
                    _suspendStartTimestamp = _timeProvider.GetTimestamp();
                    enteredSuspend = true;
                }
            }

            if (enteredSuspend)
            {
                // 锁外主动通过当前后端释放全部 5 个移动键，确保 WebSdk/Gamepad 虚拟按键在暂停期间同样抬起
                MovementKeySynchronizer.ReleaseAllActions(
                    SimulateAction,
                    ex => Logger.LogDebug(ex, "自动秘境：暂停时释放移动按键失败"));
            }
        }

        public void Resume()
        {
            lock (_suspendLock)
            {
                if (_isSuspended)
                {
                    var elapsed = _timeProvider.GetElapsedTime(_suspendStartTimestamp);
                    if (elapsed > TimeSpan.Zero)
                    {
                        _pendingSuspendedDuration += elapsed;
                    }

                    _isSuspended = false;
                    _hasPendingSuspend = true;
                }
            }
        }

        public bool TryConsumeSuspendInterruption(out TimeSpan suspendedDuration)
        {
            lock (_suspendLock)
            {
                if (!_hasPendingSuspend)
                {
                    suspendedDuration = TimeSpan.Zero;
                    return false;
                }

                suspendedDuration = _pendingSuspendedDuration;
                _pendingSuspendedDuration = TimeSpan.Zero;
                _hasPendingSuspend = false;
                return true;
            }
        }

        public IApproachFrameCapture CaptureFrame() => new AutoDomainFrameCapture(_owner);

        public void SimulateAction(GIActions action, KeyType keyType) =>
            InputHub.Foreground.SimulateAction(action, keyType);

        public void MoveMouseBy(int dx, int dy)
        {
            var window = TaskContext.Instance().Runtime?.Window;
            if (window is not { RequiresForeground: false } && !SystemControl.IsGenshinImpactActiveByProcess())
            {
                // 推理与决策期间游戏失焦时跳过相对鼠标位移，避免误投到其他窗口；随后的 Delay 会继续处理暂停/恢复
                Logger.LogDebug("自动秘境：当前焦点不在游戏窗口，跳过本次视角移动 ({Dx}, {Dy})", dx, dy);
                return;
            }

            InputHub.Foreground.Mouse.MoveMouseBy(dx, dy);
        }

        public void PressInteractKey(VK interactKey) =>
            InputHub.Foreground.Keyboard.KeyPress(interactKey);

        public Task DelayAsync(TimeSpan duration, CancellationToken ct) =>
            Delay(Math.Max(0, (int)Math.Ceiling(duration.TotalMilliseconds)), ct);

        public void ClearOverlay() =>
            TaskContext.Instance().Runtime?.MaskWindowDrawingBoard.ClearAll();

        public void LogInformation(string message) =>
            Logger.LogInformation("{Text}", message);

        public void OnTimedOutRecover()
        {
            Logger.LogWarning("自动秘境：{Text}", "前往目标位置处超时，如果选择了秘境名称，将在传送后重试秘境！");
            Avatar.TpForRecover(_owner._ct, new RetryException("前往目标位置处超时，先传送到七天神像，然后重试秘境"));
        }

        public void Dispose()
        {
            RunnerContext.Instance.SuspendableDictionary.Remove(_suspendKey);
        }
    }

    private Task StartFight(CombatScenes combatScenes, List<CombatCommand> combatCommands)
    {
        CancellationTokenSource cts = new();
        _ct.Register(cts.Cancel);
        combatScenes.BeforeTask(cts.Token);
        // 战斗操作
        var combatTask = new Task(() =>
        {
            try
            {
                AutoFightTask.FightStatusFlag = true;
                while (!cts.Token.IsCancellationRequested)
                {
                    // 通用化战斗策略
                    foreach (var command in combatCommands)
                    {
                        command.Execute(combatScenes);
                    }
                }
            }
            catch (NormalEndException e)
            {
                Logger.LogInformation("战斗操作中断：{Msg}", e.Message);
            }
            catch (Exception e)
            {
                Logger.LogWarning(e.Message);
                throw;
            }
            finally
            {
                Logger.LogInformation("自动战斗线程结束");
                InputHub.ReleaseAll();
                AutoFightTask.FightStatusFlag = false;
            }
        }, cts.Token);

        // 对局结束检测
        var domainEndTask = DomainEndDetectionTask(cts);
        // 自动吃药
        // var autoEatRecoveryHpTask = AutoEatRecoveryHpTask(cts.Token);
        combatTask.Start();
        domainEndTask.Start();
        // autoEatRecoveryHpTask.Start();
        return Task.WhenAll(combatTask, domainEndTask);
    }

    /// <summary>
    /// 自动连招战斗入口：Tick 后台构建的连招行为树（注入建树会话，不读静态暂存），
    /// 秘境的DomainEndDetectionTask通过CancellationToken控制战斗结束。
    /// </summary>
    private async Task StartComboFight()
    {
        CancellationTokenSource cts = new();
        _ct.Register(cts.Cancel);

        // 建树已在 WalkToPressF 前汇合完成，此处 await 已完成的任务同步返回结果
        var comboTreeSession = await _comboBuildTask!;

        // 抑制其自带的结束检测（FightFinishDetectEnabled=false），由秘境的DomainEndDetectionTask控制战斗结束
        var comboTask = new AutoComboRunTask(new AutoFightParam { FightFinishDetectEnabled = false }, comboTreeSession);

        var domainEndTask = DomainEndDetectionTask(cts);

        var combatTask = Task.Run(async () =>
        {
            try
            {
                await comboTask.Start(cts.Token);
            }
            catch (RetryException)
            {
                // 复活/恢复信号必须传回 Start 的重试循环，复活后重试秘境
                await cts.CancelAsync();
                throw;
            }
            catch (OperationCanceledException)
            {
                // 对局结束取消战斗，正常流程
            }
            catch (Exception e)
            {
                Logger.LogWarning("自动连招战斗任务异常：{Msg}", e.Message);
            }
        }, cts.Token);

        domainEndTask.Start();
        await Task.WhenAll(combatTask, domainEndTask);
    }

    /// <summary>
    /// JSON策略战斗入口：委托给AutoFightJsonTask，抑制其自带的结束检测和拾取逻辑，
    /// 秘境的DomainEndDetectionTask通过CancellationToken控制战斗结束。
    /// </summary>
    private async Task StartJsonFight()
    {
        CancellationTokenSource cts = new();
        _ct.Register(cts.Cancel);

        var jsonParam = new AutoFightParam
        {
            CombatStrategyPath = _jsonCombatStrategyPath!,
            FightFinishDetectEnabled = false,
            ExpBasedPickupEnabled = false,
            KazuhaPickupEnabled = false,
            PickDropsAfterFightEnabled = false,
            Timeout = 600,
        };

        var jsonTask = new AutoFightJsonTask(jsonParam);

        var domainEndTask = DomainEndDetectionTask(cts);

        var combatTask = Task.Run(async () =>
        {
            try
            {
                await jsonTask.Start(cts.Token);
            }
            catch (RetryException)
            {
                // 复活/恢复信号必须传回 Start 的重试循环，复活后重试秘境
                await cts.CancelAsync();
                throw;
            }
            catch (OperationCanceledException)
            {
                // 对局结束取消战斗，正常流程
            }
            catch (Exception e)
            {
                Logger.LogWarning("JSON战斗任务异常：{Msg}", e.Message);
            }
        }, cts.Token);

        domainEndTask.Start();
        await Task.WhenAll(combatTask, domainEndTask);
    }

    private void EndFightWait()
    {
        if (_ct.IsCancellationRequested)
        {
            return;
        }

        var s = TaskContext.Instance().Config.AutoDomainConfig.FightEndDelay;
        if (s > 0)
        {
            Logger.LogInformation("战斗结束后等待 {Second} 秒", s);
            Sleep((int)(s * 1000), _ct);
        }
    }

    /// <summary>
    /// 对局结束检测
    /// </summary>
    private Task DomainEndDetectionTask(CancellationTokenSource cts)
    {
        return new Task(async () =>
        {
            try
            {
                while (!_ct.IsCancellationRequested)
                {
                    if (IsDomainEnd())
                    {
                        await cts.CancelAsync();
                        break;
                    }

                    await Delay(1000, cts.Token);
                }
            }
            catch
            {
            }
        }, cts.Token);
    }

    private bool IsDomainEnd()
    {
        using var ra = CaptureToRectArea();

        var fightAssets = AutoFightAssets.Get(ra);
        var endTipsRect = ra.DeriveCrop(fightAssets.EndTipsUpperRect);
        var text = OcrFactory.Paddle.Ocr(endTipsRect.SrcMat);
        if (Regex.IsMatch(text, this.challengeCompletedLocalizedString))
        {
            Logger.LogInformation("检测到秘境结束提示(挑战达成)，结束秘境");
            return true;
        }

        endTipsRect = ra.DeriveCrop(fightAssets.EndTipsRect);
        text = OcrFactory.Paddle.Ocr(endTipsRect.SrcMat);
        if (Regex.IsMatch(text, this.autoLeavingLocalizedString))
        {
            Logger.LogInformation("检测到秘境结束提示(xxx秒后自动退出)，结束秘境");
            return true;
        }

        return false;
    }

    private Task AutoEatRecoveryHpTask(CancellationToken ct)
    {
        return new Task(async () =>
        {
            if (!_config.AutoEat)
            {
                return;
            }

            if (!IsTakeFood())
            {
                Logger.LogInformation("未装备 “{Tool}”，不启用红血自动吃药功能", "便携营养袋");
                return;
            }

            try
            {
                while (!_ct.IsCancellationRequested)
                {
                    using var capture = CaptureToRectArea();
                    if (Bv.CurrentAvatarIsLowHp(capture))
                    {
                        // 模拟按键 "Z"
                        InputHub.Foreground.SimulateAction(GIActions.QuickUseGadget);
                        Logger.LogInformation("检测到红血，按Z吃药");
                        // TODO 吃饱了会一直吃
                    }

                    await Delay(500, ct);
                }
            }
            catch (Exception e)
            {
                Logger.LogDebug(e, "红血自动吃药检测时发生异常");
            }
        }, ct);
    }

    private bool IsTakeFood()
    {
        // 获取图像
        using var ra = CaptureToRectArea();
        // 识别道具图标下是否是数字
        var s = TaskContext.Instance().SystemInfo.AssetScale;
        var countArea = ra.DeriveCrop(1800 * s, 845 * s, 40 * s, 20 * s);
        var count = OcrFactory.Paddle.OcrWithoutDetector(countArea.CacheGreyMat);
        return int.TryParse(count, out _);
    }

    /// <summary>
    /// 旋转视角后寻找石化古树
    /// </summary>
    private Task FindPetrifiedTree()
    {
        CancellationTokenSource treeCts = new();
        _ct.Register(treeCts.Cancel);
        // 中键回正视角
        InputHub.Foreground.Mouse.MiddleButtonClick();
        Sleep(900, _ct);

        // 左右移动直到石化古树位于屏幕中心任务
        var moveAvatarTask = MoveAvatarHorizontallyTask(treeCts);

        // 锁定东方向视角线程
        var lockCameraToEastTask = LockCameraToEastTask(treeCts, moveAvatarTask);
        lockCameraToEastTask.Start();
        return Task.WhenAll(moveAvatarTask, lockCameraToEastTask);
    }

    private Task MoveAvatarHorizontallyTask(CancellationTokenSource treeCts)
    {
        return new Task(() =>
        {
            var keyConfig = TaskContext.Instance().Config.KeyBindingsConfig;
            var moveLeftKey = keyConfig.MoveLeft.ToVK();
            var moveRightKey = keyConfig.MoveRight.ToVK();
            var moveForwardKey = keyConfig.MoveForward.ToVK();
            var captureArea = TaskContext.Instance().SystemInfo.ScaleMax1080PCaptureRect;
            var middleX = captureArea.Width / 2;
            var leftKeyDown = false;
            var rightKeyDown = false;
            var noDetectCount = 0;
            var prevKey = moveLeftKey;
            var backwardsAndForwardsCount = 0;
            while (!_ct.IsCancellationRequested)
            {
                using var capture = CaptureToRectArea();
                var treeRect = DetectTree(capture);
                if (treeRect != default)
                {
                    var treeMiddleX = treeRect.X + treeRect.Width / 2;
                    if (treeRect.X + treeRect.Width < middleX && !_config.ShortMovement)
                    {
                        backwardsAndForwardsCount = 0;
                        // 树在左边 往左走
                        Debug.WriteLine($"树在左边 往左走 {treeMiddleX}  {middleX}");
                        if (rightKeyDown)
                        {
                            // 先松开D键
                            InputHub.Foreground.Keyboard.KeyUp(moveRightKey);
                            rightKeyDown = false;
                        }

                        if (!leftKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyDown(moveLeftKey);
                            leftKeyDown = true;
                        }
                    }
                    else if (treeRect.X > middleX && !_config.ShortMovement)
                    {
                        backwardsAndForwardsCount = 0;
                        // 树在右边 往右走
                        Debug.WriteLine($"树在右边 往右走 {treeMiddleX}  {middleX}");
                        if (leftKeyDown)
                        {
                            // 先松开A键
                            InputHub.Foreground.Keyboard.KeyUp(moveLeftKey);
                            leftKeyDown = false;
                        }

                        if (!rightKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyDown(moveRightKey);
                            rightKeyDown = true;
                        }
                    }
                    else
                    {
                        // 树在中间 松开所有键
                        if (rightKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyUp(moveRightKey);
                            prevKey = moveRightKey;
                            rightKeyDown = false;
                        }

                        if (leftKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyUp(moveLeftKey);
                            prevKey = moveLeftKey;
                            leftKeyDown = false;
                        }

                        // 松开按键后使用小碎步移动
                        if (treeMiddleX < middleX)
                        {
                            if (prevKey == moveRightKey)
                            {
                                backwardsAndForwardsCount++;
                            }

                            InputHub.Foreground.Keyboard.KeyDown(moveLeftKey);
                            Sleep(60);
                            InputHub.Foreground.Keyboard.KeyUp(moveLeftKey);
                            prevKey = moveLeftKey;
                        }
                        else if (treeMiddleX > middleX)
                        {
                            if (prevKey == moveLeftKey)
                            {
                                backwardsAndForwardsCount++;
                            }

                            InputHub.Foreground.Keyboard.KeyDown(moveRightKey);
                            Sleep(60);
                            InputHub.Foreground.Keyboard.KeyUp(moveRightKey);
                            prevKey = moveRightKey;
                        }
                        else
                        {
                            InputHub.Foreground.Keyboard.KeyDown(moveForwardKey);
                            Sleep(60);
                            InputHub.Foreground.Keyboard.KeyUp(moveForwardKey);
                            Sleep(500, _ct);
                            treeCts.Cancel();
                            break;
                        }
                    }
                }
                else
                {
                    backwardsAndForwardsCount = 0;
                    // 左右巡逻
                    noDetectCount++;
                    if (noDetectCount > 40)
                    {
                        if (leftKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyUp(moveLeftKey);
                            leftKeyDown = false;
                        }

                        if (!rightKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyDown(moveRightKey);
                            rightKeyDown = true;
                        }
                    }
                    else
                    {
                        if (rightKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyUp(moveRightKey);
                            rightKeyDown = false;
                        }

                        if (!leftKeyDown)
                        {
                            InputHub.Foreground.Keyboard.KeyDown(moveLeftKey);
                            leftKeyDown = true;
                        }
                    }
                }

                if (backwardsAndForwardsCount >= _config.LeftRightMoveTimes)
                {
                    // 左右移动5次说明已经在树中心了
                    InputHub.Foreground.Keyboard.KeyDown(moveForwardKey);
                    Sleep(60);
                    InputHub.Foreground.Keyboard.KeyUp(moveForwardKey);
                    Sleep(500, _ct);
                    treeCts.Cancel();
                    break;
                }

                Sleep(60, _ct);
            }

            TaskContext.Instance().Runtime?.MaskWindowDrawingBoard.ClearAll();
        });
    }

    private Rect DetectTree(ImageRegion region)
    {
        var result = _predictor.Predictor.Detect(region.CacheImage);
        var list = new List<MaskWindowDrawingShape>();
        foreach (var box in result)
        {
            var rect = new Rect(box.Bounds.X, box.Bounds.Y, box.Bounds.Width, box.Bounds.Height);
            list.Add(region.ToMaskWindowDrawingRect(rect));
        }

        region.DrawingBoard.Set("TreeBox", list);

        if (list.Count > 0)
        {
            var box = result[0];
            return new Rect(box.Bounds.X, box.Bounds.Y, box.Bounds.Width, box.Bounds.Height);
        }

        return default;
    }

    private Task LockCameraToEastTask(CancellationTokenSource cts, Task moveAvatarTask)
    {
        return new Task(() =>
        {
            var continuousCount = 0; // 连续东方向次数
            var started = false;
            while (!cts.Token.IsCancellationRequested)
            {
                using var captureRegion = CaptureToRectArea();
                var angle = CameraOrientation.Compute(captureRegion.SrcMat);
                CameraOrientation.DrawDirection(captureRegion, angle);
                if (angle is >= 356 or <= 4)
                {
                    // 算作对准了
                    continuousCount++;
                    // 360 度 东方向视角
                    if (continuousCount > 5)
                    {
                        if (!started && moveAvatarTask.Status != TaskStatus.Running)
                        {
                            started = true;
                            moveAvatarTask.Start();
                        }
                    }
                }
                else
                {
                    continuousCount = 0;
                }

                if (angle <= 180)
                {
                    // 左移视角
                    var moveAngle = (int)Math.Round(angle);
                    if (moveAngle > 2)
                    {
                        moveAngle *= 2;
                    }

                    InputHub.Foreground.Mouse.MoveMouseBy(-moveAngle, 0);
                }
                else if (angle is > 180 and < 360)
                {
                    // 右移视角
                    var moveAngle = 360 - (int)Math.Round(angle);
                    if (moveAngle > 2)
                    {
                        moveAngle *= 2;
                    }

                    InputHub.Foreground.Mouse.MoveMouseBy(moveAngle, 0);
                }

                Sleep(100, _ct);
            }

            Logger.LogInformation("锁定东方向视角线程结束");
            TaskContext.Instance().Runtime?.MaskWindowDrawingBoard.ClearAll();
        });
    }

    /// <summary>
    /// 领取奖励
    /// </summary>
    private async Task<bool> GettingTreasure()
    {
        _guideRoundResin = 0;
        _guideRoundRewards = null;
        bool isLastTurn = false;
        // 等待窗口弹出
        await Delay(300, _ct);

        // 1. OCR 直到确认弹出框弹出
        bool chooseResinPrompt = await NewRetry.WaitForAction(() =>
        {
            using var ra = CaptureToRectArea();
            var regionList = ra.FindMulti(RecognitionObject.Ocr(ra.Width * 0.25, ra.Height * 0.2, ra.Width * 0.5, ra.Height * 0.6));
            var res = regionList.FirstOrDefault(t => Regex.IsMatch(t.Text, petrifiedTreeString));
            if (res != null)
            {
                // 解决水龙王按下左键后没松开，然后后续点击按下就没反应了，界面上点一下
                res.Click();
                return true;
            }

            return false;
        }, _ct, 10, 500);
        Debug.WriteLine("识别到选择树脂页");
        await Delay(800, _ct);

        // 再 OCR 一次，弹出框，确认当前是否有原粹树脂
        using var ra2 = CaptureToRectArea();
        var textListInPrompt = ra2.FindMulti(RecognitionObject.Ocr(ra2.Width * 0.25, ra2.Height * 0.2, ra2.Width * 0.5, ra2.Height * 0.6));
        if (textListInPrompt.Any(t => Regex.IsMatch(t.Text, insufficientCountString, RegexOptions.IgnoreCase) || Regex.IsMatch(t.Text, replenishResinString, RegexOptions.IgnoreCase)))
        {
            // 没有原粹树脂，直接退出秘境
            Logger.LogInformation("自动秘境：原粹树脂已用尽，退出秘境");
            await ExitDomain();
            return false;
        }

        if (chooseResinPrompt)
        {
            using var ra3 = CaptureToRectArea();

            if (!_taskParam.SpecifyResinUse)
            {
                // 自动刷干树脂
                // 识别树脂状况
                var resinStatus = ResinStatus.RecogniseFromRegion(ra3, TaskContext.Instance().SystemInfo, OcrFactory.Paddle);
                resinStatus.Print(Logger);

                if (resinStatus is { CondensedResinCount: <= 0, OriginalResinCount: < 20 })
                {
                    Logger.LogWarning("树脂不足");
                    await ExitDomain();
                    return false;
                }

                bool resinUsed = false;
                if (_guidePlanning && _guideActivePlan != null)
                {
                    resinUsed = await UseTrainingGuideResin(resinStatus);
                }
                else if (resinStatus.CondensedResinCount > 0)
                {
                    (resinUsed, _) = PressUseResin(ra3, "浓缩树脂");
                    if (resinUsed && _guidePlanning) _guideRoundResin = 60;
                    resinStatus.CondensedResinCount -= 1;
                }
                else if (resinStatus.OriginalResinCount >= 20)
                {
                    (resinUsed, var num) = PressUseResin(ra3, "原粹树脂");
                    if (resinUsed && _guidePlanning) _guideRoundResin = num;
                    resinStatus.OriginalResinCount -= num;
                }

                if (!resinUsed)
                {
                    Logger.LogWarning("自动秘境：未找到可用的树脂，可能是{Msg1} 或者 {Msg2}。", "树脂不足", "OCR 识别失败");
                    await ExitDomain();
                    return false;
                }

                if (resinStatus is { CondensedResinCount: <= 0, OriginalResinCount: < 20 })
                {
                    // 没树脂了就是最后一回合了
                    isLastTurn = true;
                }
            }
            else
            {
                // 指定使用树脂
                // 按优先级使用
                int successCount = 0;
                foreach (var record in _resinPriorityListWhenSpecifyUse)
                {
                    if (record.RemainCount > 0)
                    {
                        if (record.Name == "原粹树脂20" || record.Name == "原粹树脂40")
                        {
                            int expectedNum = record.Name == "原粹树脂20" ? 20 : 40;
                            bool switched;
                            try
                            {
                                switched = SwitchOriginalResinType(expectedNum, _ct);
                            }
                            catch (RetryException)
                            {
                                Logger.LogWarning("自动秘境：切换原粹树脂类型重试超时，跳过 {Name}", record.Name);
                                switched = false;
                            }

                            if (!switched)
                            {
                                continue;
                            }
                        }

                        await Delay(400, _ct);
                        using var claimCapture = CaptureToRectArea();
                        var claimTexts = claimCapture.FindMulti(RecognitionObject.Ocr(claimCapture.Width * .25,
                            claimCapture.Height * .2, claimCapture.Width * .5, claimCapture.Height * .6));
                        bool success;
                        int usedAmount;
                        try
                        {
                            if (_guidePlanning && record.Name.StartsWith("原粹树脂", StringComparison.Ordinal))
                            {
                                var resinRow = claimTexts.FirstOrDefault(t => Regex.IsMatch(t.Text, ResolveResinNamePattern("原粹树脂")));
                                var amounts = resinRow == null ? Array.Empty<int>() : Regex.Matches(resinRow.Text, @"(?<!\d)(20|40)(?!\d)")
                                    .Select(m => int.Parse(m.Value)).Distinct().ToArray();
                                var expected = record.Name == "原粹树脂20" ? 20 : record.Name == "原粹树脂40" ? 40 : 0;
                                if (amounts.Length != 1 || (expected != 0 && amounts[0] != expected))
                                    throw new InvalidOperationException("未确认原粹树脂消耗档位，停止领取");
                            }
                            (success, usedAmount) = PressUseResin(claimTexts, record.Name);
                        }
                        finally { foreach (var text in claimTexts) text.Dispose(); }
                        if (success)
                        {
                            if (_guidePlanning) _guideRoundResin = record.Name.StartsWith("原粹树脂", StringComparison.Ordinal) ? usedAmount : 60;
                            record.RemainCount -= 1;
                            Logger.LogInformation("自动秘境：{Name} 刷取 {Re}/{Max}", record.Name, record.MaxCount - record.RemainCount, record.MaxCount);
                            successCount++;
                            break;
                        }
                    }
                }

                if (_resinPriorityListWhenSpecifyUse.Sum(o => o.RemainCount) <= 0)
                {
                    // 全部刷完
                    isLastTurn = true;
                }

                if (successCount == 0)
                {
                    // 没有找到对应的树脂
                    Logger.LogWarning("自动秘境：指定树脂领取次数时，当前可用树脂选项无法满足配置。你可能设置的刷取次数过多！退出秘境。");
                    Logger.LogInformation("当前刷取情况：{ResinList}", string.Join(", ", _resinPriorityListWhenSpecifyUse.Select(o => $"{o.Name}({o.MaxCount - o.RemainCount}/{o.MaxCount})")));
                    await ExitDomain();
                    return false;
                }
            }
        }
        else
        {
            // 如果没有选择树脂的提示，说明只有原粹树脂
            // 继续向下执行
        }
        
        Sleep(1000, _ct);
        var rewards = await TryRecognizeRewardResult();
        DomainNotificationData.CreateSuccess(NotificationEvent.DomainReward, "自动秘境奖励领取", rewards).Send();
        if (_guidePlanning && UpdateGuideAfterReward(isLastTurn)) isLastTurn = true;

        for (var i = 0; i < 30; i++)
        {
            using var ra = CaptureToRectArea();
            if (_guidePlanning && isLastTurn)
            {
                using var plannedExit = ra.Find(RecognitionAssets.Get("AutoFight", "Exit", ra));
                if (plannedExit.IsExist())
                {
                    plannedExit.Click();
                    return false;
                }
            }
            // 优先点击继续
            using var confirmRectArea = ra.Find(RecognitionAssets.Get("AutoFight", "Confirm", ra));
            if (!confirmRectArea.IsEmpty())
            {
                if (isLastTurn)
                {
                    // 最后一回合 退出
                    using var exitRectArea = ra.Find(RecognitionAssets.Get("AutoFight", "Exit", ra));
                    if (!exitRectArea.IsEmpty())
                    {
                        exitRectArea.Click();
                        return false;
                    }
                }
                else
                {
                    if (!chooseResinPrompt)
                    {
                        // TODO 前面没有弹框的情况下，意味着只有原粹树脂，要再识别一次右上角确认树脂余量，没有余量直接退出
                    }

                    // 有体力继续
                    confirmRectArea.Click();
                    await Delay(60, _ct); // 双击
                    confirmRectArea.Click();

                    if (!chooseResinPrompt)
                    {
                        // 真没树脂了还有提示兜底
                        await Delay(900, _ct);
                        using var noResinPromptCapture = CaptureToRectArea();
                        var textListInNoResinPrompt = noResinPromptCapture.FindMulti(RecognitionObject.Ocr(ra2.Width * 0.25, ra2.Height * 0.2, ra2.Width * 0.5, ra2.Height * 0.6));
                        if (textListInNoResinPrompt.Any(t => Regex.IsMatch(t.Text, retryDomainPromptPattern)))
                        {
                            var cancelBtn = textListInNoResinPrompt.FirstOrDefault(t => Regex.IsMatch(t.Text, cancelButtonString));
                            if (cancelBtn != null)
                            {
                                cancelBtn.Click();
                                return false;
                            }
                        }
                    }

                    return true;
                }
            }

            Sleep(300, _ct);
        }

        throw new NormalEndException("未检测到秘境结束，可能是背包物品已满。");
    }

    /// <summary>
    /// 识别本轮奖励并计入累计汇总。未启用识别、结果页未就绪或识别失败时返回 null，取消和正常结束异常继续向上抛出。
    /// </summary>
    /// <returns>本轮奖励；识别结果可能为空字典，未完成识别时为 null。</returns>
    private async Task<Dictionary<string, int>?> TryRecognizeRewardResult()
    {
        if (!_taskParam.ShouldRecognizeRewards() || (_guideRewardResolutionUnsupported && !_taskParam.RewardRecognitionEnabled))
        {
            return null;
        }

        try
        {
            if (!await WaitForRewardResultReady())
            {
                Logger.LogWarning("自动秘境：奖励结果页未检测到退出按钮，已跳过本轮奖励识别");
                return null;
            }

            // 使用多页识别（自动检测是否需要翻页）
            Logger.LogInformation("自动秘境：开始奖励识别");
            var useRewardsForPlanning = _guidePlanning && GuideRewardRecognitionEnabled;
            var rewards = RewardResultRecognizer.Instance.RecognizeMultiPage(
                requireReliableCounts: useRewardsForPlanning,
                allowUnreliableCount: useRewardsForPlanning ? TrainingGuideRewardPolicy.IsCommonReward : null);
            if (useRewardsForPlanning)
                _guideRoundRewards = new Dictionary<string, int>(rewards);

            RewardResultRecognizer.MergeIntoSummary(_rewardSummary, rewards);

            if (rewards.Count > 0)
            {
                Logger.LogInformation("自动秘境：本轮奖励识别结果 {Rewards}",
                    string.Join(", ", rewards.Select(r => $"{r.Key} x{r.Value}")));
            }
            else
            {
                Logger.LogWarning("自动秘境：本轮奖励识别结果为空");
            }

            return rewards;
        }
        catch (Exception e) when (e is not OperationCanceledException and not NormalEndException)
        {
            Logger.LogWarning(e, "自动秘境：奖励识别失败，已跳过本轮奖励汇总");
        }

        return null;
    }

    private async Task<bool> WaitForRewardResultReady()
    {
        for (var i = 0; i < 20; i++)
        {
            using var capture = CaptureToRectArea();
            using var exitRegion = capture.Find(RecognitionAssets.Get("AutoFight", "Exit", capture));
            if (exitRegion.IsExist())
            {
                return true;
            }
            await Delay(300, _ct);
        }
        return false;
    }

    private async Task ExitDomain()
    {
        InputHub.Foreground.Keyboard.KeyPress(VK.VK_ESCAPE);
        await Delay(500, _ct);
        InputHub.Foreground.Keyboard.KeyPress(VK.VK_ESCAPE);
        await Delay(800, _ct);
        using var capture = CaptureToRectArea();
        Bv.ClickBlackConfirmButton(capture);
    }

    public static (bool, int) PressUseResin(ImageRegion ra, string resinName, string logPrefix = "自动秘境")
    {
        var regionList = ra.FindMulti(RecognitionObject.Ocr(ra.Width * 0.25, ra.Height * 0.2, ra.Width * 0.5, ra.Height * 0.6));
        return PressUseResin(regionList, resinName, logPrefix);
    }

    public static (bool, int) PressUseResin(List<Region> regionList, string resinName, string logPrefix = "自动秘境")
    {
        if (resinName == "原粹树脂20" || resinName == "原粹树脂40")
        {
            resinName = "原粹树脂";
        }

        // resinName 折叠后仍是内部中文 key（GetResinNum 的分支判断依赖这个中文字面量），
        // 这里只本地化用于匹配 OCR 文本的模式，不改变 resinName 本身
        var resinNamePattern = ResolveResinNamePattern(resinName);
        var resinKey = regionList.FirstOrDefault(t => Regex.IsMatch(t.Text, resinNamePattern));
        if (resinKey != null)
        {
            // 找到树脂名称对应的按键，关键词为使用，是同一行的（高度相交）
            var useButtonPattern = ResolveUseButtonPattern();
            var useList = regionList.Where(t => Regex.IsMatch(t.Text, useButtonPattern)).ToList();
            if (useList.Count != 0)
            {
                // 找到使用按键
                var useKey = useList.FirstOrDefault(t => t.X > TaskContext.Instance().SystemInfo.ScaleMax1080PCaptureRect.Width / 2
                                                         && IsHeightOverlap(t, resinKey));
                if (useKey != null)
                {
                    // 点击使用
                    useKey.Click();
                    // 解决水龙王按下左键后没松开，然后后续点击按下就没反应了。使用双击
                    Sleep(60);
                    useKey.Click();
                    var num = GetResinNum(resinKey, resinName, logPrefix);
                    Logger.LogInformation("{LogPrefix}：使用 {ResinName}, 数量：{Num}", logPrefix, resinName, num);
                    return (true, num);
                }
                else
                {
                    Logger.LogWarning("{LogPrefix}：未找到 {ResinName} 的使用按键", logPrefix, resinName);
                }
            }
            else
            {
                Logger.LogWarning("{LogPrefix}：未找到 {ResinName} 的使用按键", logPrefix, resinName);
            }
        }

        return (false, 0);
    }

    private bool SwitchOriginalResinType(int expectedNum, CancellationToken ct)
    {
        return NewRetry.Do(() =>
        {
            using var ra0 = CaptureToRectArea();
            var regionList = ra0.FindMulti(RecognitionObject.Ocr(ra0.Width * 0.25, ra0.Height * 0.2, ra0.Width * 0.5, ra0.Height * 0.6));
            var has20 = regionList.Any(t => t.Text.Contains("20"));
            var has40 = regionList.Any(t => t.Text.Contains("40"));
            if (expectedNum == 20 && has20)
            {
                Logger.LogInformation("自动秘境：已切换到使用20原粹树脂");
                return true;
            }

            if (expectedNum == 40 && has40)
            {
                Logger.LogInformation("自动秘境：已切换到使用40原粹树脂");
                return true;
            }

            //切换20/40原粹树脂的按钮是亮的
            var clickable = ra0.Find(RecognitionAssets.Get("AutoDomain", "ResinSwitchBtn", ra0.Width, ra0.Height));
            if (clickable.IsExist())
            {
                Logger.LogDebug("自动秘境：切换原粹树脂使用数量");
                clickable.Click();
            }

            //切换20/40原粹树脂的按钮是暗的
            var disabled = ra0.Find(RecognitionAssets.Get("AutoDomain", "ResinSwitchBtnNoActive", ra0.Width, ra0.Height));
            if (disabled.IsExist())
            {
                Logger.LogWarning("自动秘境：切换原粹树脂的使用数量失败，可能是体力不足，当前目标：{Num}", expectedNum);
                return false; // 不可点击  
            }

            throw new RetryException("未检测到按钮"); // 继续重试  
        }, TimeSpan.FromMilliseconds(500), 10);
    }

    private static int GetResinNum(Region region, string resinName, string logPrefix)
    {
        if (resinName == "原粹树脂")
        {
            if (region.Text.Contains("20"))
            {
                return 20;
            }
            else if (region.Text.Contains("40"))
            {
                return 40;
            }
            else
            {
                Logger.LogWarning("{LogPrefix}：未识别到原粹树脂消耗体力数量，默认按20计算", logPrefix);
                return 20;
            }
        }
        else if (resinName == "浓缩树脂" || resinName == "脆弱树脂" || resinName == "须臾树脂")
        {
            return 1;
        }
        else
        {
            throw new ArgumentException("未知的树脂名称");
        }
    }

    /// <summary>
    /// 判断两个区域在垂直方向上是否有重叠
    /// </summary>
    private static bool IsHeightOverlap(Region region1, Region region2)
    {
        int region1Top = region1.Y;
        int region1Bottom = region1.Y + region1.Height;
        int region2Top = region2.Y;
        int region2Bottom = region2.Y + region2.Height;

        // 检查区域是否在垂直方向上重叠
        return (region1Top <= region2Bottom && region1Bottom >= region2Top);
    }

    private async Task ArtifactSalvage()
    {
        if (!_taskParam.AutoArtifactSalvage)
        {
            return;
        }

        if (!int.TryParse(_taskParam.MaxArtifactStar, out var star))
        {
            star = 4;
        }

        await new AutoArtifactSalvageTask(new AutoArtifactSalvageTaskParam(star, javaScript: null, artifactSetFilter: null, maxNumToCheck: null, recognitionFailurePolicy: null)).Start(_ct);
    }
}
