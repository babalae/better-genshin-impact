using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight.Assets;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Handler;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Common.Map;
using BetterGenshinImpact.GameTask.Model.Area;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.AutoPathing.Suspend;
using BetterGenshinImpact.GameTask.AutoPathing.Unstuck;
using BetterGenshinImpact.GameTask.Common;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;
using static BetterGenshinImpact.GameTask.SystemControl;
using ActionEnum = BetterGenshinImpact.GameTask.AutoPathing.Model.Enum.ActionEnum;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Exceptions;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.Runtime;

namespace BetterGenshinImpact.GameTask.AutoPathing;

public partial class PathExecutor
{
    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 路径点动作处理器工厂，处理器绑定本次运行环境，随本实例创建
    /// </summary>
    private readonly ActionFactory _actionFactory;

    private readonly CameraRotateTask _rotateTask;
    private readonly BlessingOfTheWelkinMoonTask _blessingOfTheWelkinMoonTask;
    private AutoSkipTrigger? _autoSkipTrigger;
    /// <summary>当前一次路线已确认成功的战斗次数，开始执行时清零并复制到返回结果。</summary>
    private int _successFightCount;
    //路径追踪完全走完所有路径结束的标识通过本次 PathingResult.IsSuccess 返回。
    private PathingPartyConfig? _partyConfig;
    private CancellationToken ct;
    private PathExecutorSuspend pathExecutorSuspend;

    /// <summary>
    /// 创建路径执行器
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="ct">取消令牌</param>
    public PathExecutor(GameRuntime runtime, AllConfig config, CancellationToken ct)
    {
        _runtime = runtime;
        _config = config;
        _actionFactory = new ActionFactory(runtime, config);
        _blessingOfTheWelkinMoonTask = new BlessingOfTheWelkinMoonTask(runtime);
        _rotateTask = new(runtime, ct);
        this.ct = ct;
        pathExecutorSuspend = new PathExecutorSuspend(this);
    }

    public PathingPartyConfig PartyConfig
    {
        get => _partyConfig ??= PathingPartyConfig.BuildDefault();
        set => _partyConfig = value;
    }

    /// <summary>
    /// 判断是否中止地图追踪的条件
    /// </summary>
    public Func<ImageRegion, bool>? EndAction { get; set; }

    private CombatScenes? _combatScenes;
    // private readonly Dictionary<string, string> _actionAvatarIndexMap = new();

    private DateTime _elementalSkillLastUseTime = DateTime.MinValue;
    private DateTime _useGadgetLastUseTime = DateTime.MinValue;

    private const int RetryTimes = 2;

    /// <summary>离路径点超过该距离说明定位有误，单位为地图图像坐标</summary>
    internal const double DistanceTooFarThreshold = 500;

    /// <summary>当前路径段最近一次可信的坐标：路径段起点、传送落点，或移动中识别到的有效坐标</summary>
    private Point2f _lastKnownValidPosition;

    /// <summary>超距后恢复定位的方式</summary>
    internal enum TooFarRecoveryAction
    {
        /// <summary>回到可信坐标附近做局部匹配</summary>
        ResetToPosition,

        /// <summary>清空上次位置，触发全局匹配</summary>
        ResetGlobal
    }

    /// <summary>坐标有效，且离路径点不超过 <see cref="DistanceTooFarThreshold"/></summary>
    /// <param name="position">地图图像坐标</param>
    /// <param name="waypoint">目标路径点</param>
    internal static bool IsPositionWithinTrackRange(Point2f position, Waypoint waypoint)
    {
        return position != default && Navigation.GetDistance(waypoint, position) <= DistanceTooFarThreshold;
    }

    /// <summary>选出前往路径点时的恢复锚点：优先用初始定位，超距时用备用锚点，都不可用时返回 default</summary>
    /// <param name="initialPosition">初始定位结果</param>
    /// <param name="fallbackAnchor">备用锚点，如传送落点</param>
    /// <param name="waypoint">目标路径点</param>
    internal static Point2f ResolveInitialValidPosition(
        Point2f initialPosition,
        Point2f fallbackAnchor,
        Waypoint waypoint)
    {
        if (IsPositionWithinTrackRange(initialPosition, waypoint))
        {
            return initialPosition;
        }

        if (IsPositionWithinTrackRange(fallbackAnchor, waypoint))
        {
            return fallbackAnchor;
        }

        return default;
    }

    /// <summary>决定本轮超距重置的方式</summary>
    /// <param name="retryCount">已连续超距的次数</param>
    /// <param name="prevNotTooFarPosition">上次未超距的坐标</param>
    /// <param name="waypoint">目标路径点</param>
    internal static (TooFarRecoveryAction Action, Point2f TargetPosition) DecideTooFarRecovery(
        int retryCount,
        Point2f prevNotTooFarPosition,
        Waypoint waypoint)
    {
        // 偶数轮（如第 20/40 次）或已记录坐标本身不在有效范围内时，触发全局匹配以恢复分层切图或大范围漂移。
        if (!IsPositionWithinTrackRange(prevNotTooFarPosition, waypoint) || retryCount % 20 == 0)
        {
            return (TooFarRecoveryAction.ResetGlobal, default);
        }

        return (TooFarRecoveryAction.ResetToPosition, prevNotTooFarPosition);
    }

    //记录当前相关点位数组
    public (int, List<WaypointForTrack>) CurWaypoints { get; set; }

    //记录当前点位
    public (int, WaypointForTrack) CurWaypoint { get; set; }

    //记录恢复点位数组
    private (int, List<WaypointForTrack>) RecordWaypoints { get; set; }

    //记录恢复点位
    private (int, WaypointForTrack) RecordWaypoint { get; set; }

    //跳过除走路径以外的操作
    private bool _skipOtherOperations = false;

    // 最近一次获取派遣奖励的时间
    private DateTime _lastGetExpeditionRewardsTime = DateTime.MinValue;

    private static RecognitionObject GetAutoSkipRecognitionObject(string objectName, ImageRegion region)
    {
        return RecognitionAssets.Get("AutoSkip", objectName, region.Width, region.Height);
    }


    //当到达恢复点位
    public void TryCloseSkipOtherOperations()
    {
        // Logger.LogWarning("判断是否跳过地图追踪:" + (CurWaypoint.Item1 < RecordWaypoint.Item1));
        if (RecordWaypoints == CurWaypoints && CurWaypoint.Item1 < RecordWaypoint.Item1)
        {
            return;
        }

        if (_skipOtherOperations)
        {
            Logger.LogWarning("已到达上次点位，地图追踪功能恢复");
        }

        _skipOtherOperations = false;
    }

    //记录点位，方便后面恢复
    public void StartSkipOtherOperations()
    {
        Logger.LogWarning("记录恢复点位，地图追踪将到达上次点位之前将跳过走路之外的操作");
        _skipOtherOperations = true;
        RecordWaypoints = CurWaypoints;
        RecordWaypoint = CurWaypoint;
    }

    /// <summary>执行路线并返回本次成功状态、统计及已知失败信息；提前放弃和异常结束不算成功。</summary>
    /// <returns>本次路线的独立结果对象；任一路径段未完成时 IsSuccess 为 false。未处理异常仍向调用方传播。</returns>
    public async Task<PathingResult> Pathing(PathingTask task)
    {
        // 本次执行独立累计完成状态和统计，失败信息只保留首个未完成路径段的原因。
        _successFightCount = 0;
        var allSegmentsCompleted = true;
        string? firstFailure = null;
        // SuspendableDictionary;
        const string sdKey = "PathExecutor";
        var sd = RunnerContext.Instance.SuspendableDictionary;
        sd.Remove(sdKey);

        RunnerContext.Instance.SuspendableDictionary.TryAdd(sdKey, pathExecutorSuspend);

        if (!task.Positions.Any())
        {
            Logger.LogWarning("没有路径点，寻路结束");
            return new PathingResult(false, _successFightCount, "路线没有路径点，未执行。");
        }


        // 切换队伍
        if (!await SwitchPartyBefore(task))
        {
            return new PathingResult(false, _successFightCount, "切换队伍失败，无法执行路线。",
                reasonCode: PathingResult.ReasonPartySwitchFailed);
        }

        // 校验路径是否可以执行
        if (!await ValidateGameWithTask(task))
        {
            return _missingCharacter is { } missing
                ? new PathingResult(false, _successFightCount, $"队伍里没有{missing}，没有执行这条路线。",
                    reasonCode: PathingResult.ReasonCharacterMissing)
                : new PathingResult(false, _successFightCount, "游戏环境或路线所需队伍校验失败。");
        }

        InitializePathing(task);
        // 转换、按传送点分割路径
        var waypointsList = ConvertWaypointsForTrack(task.Positions, task);

        await _runtime.Delay(100, ct);
        Navigation.WarmUp(task.Info.MapMatchMethod); // 提前加载地图特征点

        foreach (var waypoints in waypointsList) // 按传送点分割的路径
        {
            var segmentCompleted = false;
            string? segmentError = null;
            CurWaypoints = (waypointsList.FindIndex(wps => wps == waypoints), waypoints);
            for (var i = 0; i < RetryTimes; i++)
            {
                try
                {
                    await ResolveAnomalies(); // 异常场景处理
                    _trail.Clear(); // 重新从起点出发，之前的轨迹不再相连
                    prePosition = default;
                    _lastKnownValidPosition = default;

                    // 如果首个点是非TP点位，强制设置在这个点位附近优先做局部匹配
                    if (waypoints[0].Type != WaypointType.Teleport.Code)
                    {
                        var firstPos = new Point2f((float)waypoints[0].X, (float)waypoints[0].Y);
                        Navigation.SetPrevPosition(firstPos.X, firstPos.Y);
                        _lastKnownValidPosition = firstPos;
                    }

                    foreach (var waypoint in waypoints) // 一条路径
                    {
                        CurWaypoint = (waypoints.FindIndex(wps => wps == waypoint), waypoint);
                        TryCloseSkipOtherOperations();
                        await RecoverWhenLowHp(waypoint); // 低血量恢复

                        if (waypoint.Type == WaypointType.Teleport.Code)
                        {
                            if (CurWaypoints.Item1 > 0)
                            {
                                var prevWaypoints = waypointsList[CurWaypoints.Item1 - 1];
                                var prevWaypoint = prevWaypoints[prevWaypoints.Count - 1];
                                if (prevWaypoint.Type == WaypointType.Teleport.Code
                                    || prevWaypoint.Action == ActionEnum.Fight.Code
                                    || prevWaypoint.Action == ActionEnum.NahidaCollect.Code
                                    || prevWaypoint.Action == ActionEnum.PickAround.Code)
                                {
                                    // No delay
                                }
                                else
                                {
                                    await _runtime.Delay(1000, ct);
                                }
                            }
                            await HandleTeleportWaypoint(waypoint);
                        }
                        else
                        {
                            await BeforeMoveToTarget(waypoint);
                            // Path不用走得很近，Target需要接近，但都需要先移动到对应位置
                            if (waypoint.Type == WaypointType.Orientation.Code)
                            {
                                // 方位点，只需要朝向
                                // 考虑到方位点大概率是作为执行action的最后一个点，所以放在此处处理，不和传送点一样单独处理
                                await FaceTo(waypoint);
                            }
                            else if (waypoint.Action != ActionEnum.UpDownGrabLeaf.Code)
                            {
                                await MoveTo(waypoint);
                            }

                            await BeforeMoveCloseToTarget(waypoint);

                            if (IsTargetPoint(waypoint))
                            {
                                await MoveCloseTo(waypoint);
                            }

                            //skipOtherOperations如果重试，则跳过相关操作，
                            if ((!string.IsNullOrEmpty(waypoint.Action) && !_skipOtherOperations) ||
                                waypoint.Action == ActionEnum.CombatScript.Code)
                            {
                                //战斗前的节点记录，用于游泳检测回到战斗节点
                                AutoFightTask.FightWaypoint = waypoint.Action == ActionEnum.Fight.Code ? waypoint : null;

                                // 执行 action
                                await AfterMoveToTarget(waypoint);
                            }
                        }
                    }

                    segmentCompleted = true;
                    break;
                }
                catch (HandledException handledException)
                {
                    segmentError = handledException.Message;
                    break;
                }
                catch (NormalEndException normalEndException)
                {
                    segmentError = normalEndException.Message;
                    if (!ct.IsCancellationRequested)
                    {
                        Logger.LogInformation(normalEndException.Message);
                    }

                    if (!RunnerContext.Instance.isAutoFetchDispatch && RunnerContext.Instance.IsContinuousRunGroup)
                    {
                        throw;
                    }
                    else
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    segmentError = "地图追踪被取消。";
                    if (!RunnerContext.Instance.isAutoFetchDispatch && RunnerContext.Instance.IsContinuousRunGroup)
                    {
                        throw;
                    }
                    else
                    {
                        break;
                    }
                }
                catch (RetryException retryException)
                {
                    segmentError = retryException.Message;
                    StartSkipOtherOperations();
                    Logger.LogWarning(retryException.Message);
                }
                catch (RetryNoCountException retryException)
                {
                    //特殊情况下，重试不消耗次数
                    i--;
                    segmentError = retryException.Message;
                    StartSkipOtherOperations();
                    Logger.LogWarning(retryException.Message);
                }
                finally
                {
                    // 不管咋样，松开所有按键
                    InputHub.Foreground.Keyboard.KeyUp(User32.VK.VK_W);
                    InputHub.Foreground.Mouse.RightButtonUp();
                    InputHub.Foreground.SimulateAction(GIActions.NormalAttack, KeyType.KeyUp);
                }
            }

            // 某个路径段被放弃或耗尽重试后，后续段即使走完也不能把整份文件记为成功。
            allSegmentsCompleted &= segmentCompleted;
            if (!segmentCompleted)
                firstFailure ??= segmentError ?? "重试耗尽，当前路径段未完整执行。";
        }
        var isSuccess = allSegmentsCompleted && waypointsList.Count > 0 && !ct.IsCancellationRequested;
        return new PathingResult(isSuccess, _successFightCount, isSuccess ? null
            : firstFailure ?? (ct.IsCancellationRequested ? "地图追踪被取消。" : "地图追踪路线未完整执行。"));
    }

    private bool IsTargetPoint(WaypointForTrack waypoint)
    {
        // 方位点不需要接近
        if (waypoint.Type == WaypointType.Orientation.Code || waypoint.Action == ActionEnum.UpDownGrabLeaf.Code)
        {
            return false;
        }


        var action = ActionEnum.GetEnumByCode(waypoint.Action);
        if (action is not null && action.UseWaypointTypeEnum != ActionUseWaypointTypeEnum.Custom)
        {
            // 强制点位类型的 action，以 action 为准
            return action.UseWaypointTypeEnum == ActionUseWaypointTypeEnum.Target;
        }

        // 其余情况和没有action的情况以点位类型为准
        return waypoint.Type == WaypointType.Target.Code;
    }

    private async Task<bool> SwitchPartyBefore(PathingTask task)
    {
        using var ra = _runtime.CaptureToRectArea();

        // 切换队伍前判断是否全队死亡 // 可能队伍切换失败导致的死亡
        if (Bv.ClickIfInReviveModal(ra))
        {
            await Bv.WaitForMainUi(_runtime, ct); // 等待主界面加载完成
            Logger.LogInformation("复苏完成");
            await _runtime.Delay(4000, ct);
            // 血量肯定不满，直接去七天神像回血
            await TpStatueOfTheSeven();
        }

        if (PartyConfig.SkipPartySwitch)
        {
            return true;
        }

        var pRaList = ra.FindMulti(RecognitionAssets.Get("AutoFight", "P", ra)); // 判断是否联机
        if (pRaList.Count > 0)
        {
            Logger.LogInformation("处于联机状态下，不切换队伍");
        }
        else
        {
            if (PartyConfig is { Enabled: false } || PartyConfig.PartyByCondition)
            {
                // 调度器未配置或共享设置选择按条件选队时，根据地图追踪条件配置切换队伍
                var partyName = FilterPartyNameByConditionConfig(task);
                if (!await SwitchParty(partyName, false))
                {
                    Logger.LogError("切换队伍失败，无法执行此路径！请检查地图追踪设置！");
                    return false;
                }
            }
            else if (!string.IsNullOrEmpty(PartyConfig.PartyName))
            {
                if (!await SwitchParty(PartyConfig.PartyName, PartyConfig.IsVisitStatueBeforeSwitchParty))
                {
                    Logger.LogError("切换队伍失败，无法执行此路径！请检查配置组中的地图追踪配置！");
                    return false;
                }
            }
        }

        return true;
    }

    private void InitializePathing(PathingTask task)
    {
        LogScreenResolution();
        InitHurryOnConfig();
        _stuckRecords.Clear();
        WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<object>(this,
            "UpdateCurrentPathing", new object(), task));
    }

    private void LogScreenResolution()
    {
        var gameScreenSize = _runtime.Window.Viewport;
        if (gameScreenSize.Width * 9 != gameScreenSize.Height * 16)
        {
            Logger.LogError("游戏窗口分辨率不是 16:9 ！当前分辨率为 {Width}x{Height} , 非 16:9 分辨率的游戏无法正常使用地图追踪功能！",
                gameScreenSize.Width, gameScreenSize.Height);
            throw new Exception("游戏窗口分辨率不是 16:9 ！无法使用地图追踪功能！");
        }

        if (gameScreenSize.Width < 1920 || gameScreenSize.Height < 1080)
        {
            Logger.LogError("游戏窗口分辨率小于 1920x1080 ！当前分辨率为 {Width}x{Height} , 小于 1920x1080 的分辨率的游戏地图追踪的效果非常差！",
                gameScreenSize.Width, gameScreenSize.Height);
            throw new Exception("游戏窗口分辨率小于 1920x1080 ！无法使用地图追踪功能！");
        }
    }

    /// <summary>
    /// 切换队伍
    /// </summary>
    /// <param name="partyName"></param>
    /// <param name="forceTp">切换前是否前往七天神像</param>
    /// <returns></returns>
    private async Task<bool> SwitchParty(string? partyName, bool forceTp)
    {
        bool success = true;
        if (!string.IsNullOrEmpty(partyName))
        {
            if (RunnerContext.Instance.PartyName == partyName)
            {
                return success;
            }

            if (forceTp) // 强制传送模式
            {
                await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct).TpToStatueOfTheSeven(); // fix typos
                success = await new SwitchPartyTask(_runtime).Start(partyName, ct);
            }
            else // 优先原地切换模式
            {
                try
                {
                    success = await new SwitchPartyTask(_runtime).Start(partyName, ct);
                }
                catch (PartySetupFailedException)
                {
                    await Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct).TpToStatueOfTheSeven();
                    success = await new SwitchPartyTask(_runtime).Start(partyName, ct);
                }
            }

            if (success)
            {
                RunnerContext.Instance.PartyName = partyName;
                RunnerContext.Instance.ClearCombatScenes();
            }
        }

        return success;
    }


    private string? FilterPartyNameByConditionConfig(PathingTask task)
    {
        var pathingConditionConfig = _config.PathingConditionConfig;
        var materialName = task.GetMaterialName();
        var specialActions = task.Positions
            .Select(p => p.Action)
            .Where(action => !string.IsNullOrEmpty(action))
            .Distinct()
            .ToList();
        var partyName = pathingConditionConfig.FilterPartyName(materialName, specialActions);
        return partyName;
    }

    /// <summary>
    /// 最近一次校验发现队伍中缺少的角色，例如“纳西妲”“能挖矿的角色”；没有缺少时为空
    /// </summary>
    private string? _missingCharacter;

    /// <summary>
    /// 校验
    /// </summary>
    /// <param name="task"></param>
    /// <returns></returns>
    private async Task<bool> ValidateGameWithTask(PathingTask task)
    {
        _missingCharacter = null;
        _combatScenes = await RunnerContext.Instance.GetCombatScenes(_runtime, _config, ct);
        if (_combatScenes == null)
        {
            return false;
        }

        // 没有强制配置的情况下，使用地图追踪内的条件配置
        // 必须放在这里，因为要通过队伍识别来得到最终结果
        var pathingConditionConfig = _config.PathingConditionConfig;
        var skipPartySwitch = PartyConfig.SkipPartySwitch;
        if (PartyConfig is { Enabled: false })
        {
            PartyConfig = pathingConditionConfig.BuildPartyConfigByCondition(_combatScenes);
            PartyConfig.SkipPartySwitch = skipPartySwitch;
        }
        else if (PartyConfig.PartyByCondition)
        {
            // 共享设置的条件选队只替换行走位与生存位，战斗、赶路、拾取等设置保持不变；四项每条路线都重新计算。
            var byCondition = pathingConditionConfig.BuildPartyConfigByCondition(_combatScenes);
            PartyConfig.MainAvatarIndex = byCondition.MainAvatarIndex;
            PartyConfig.GuardianAvatarIndex = byCondition.GuardianAvatarIndex;
            PartyConfig.GuardianElementalSkillSecondInterval = byCondition.GuardianElementalSkillSecondInterval;
            PartyConfig.GuardianElementalSkillLongPress = byCondition.GuardianElementalSkillLongPress;
        }

        // 校验角色是否存在
        if (task.HasAction(ActionEnum.NahidaCollect.Code))
        {
            var avatar = _combatScenes.SelectAvatar("纳西妲");
            if (avatar == null)
            {
                Logger.LogError("此路径存在纳西妲收集动作，队伍中没有纳西妲角色，无法执行此路径！");
                _missingCharacter = "纳西妲";
                return false;
            }

            // _actionAvatarIndexMap.Add("nahida_collect", avatar.Index.ToString());
        }

        // 没有能挖矿的角色时挖矿动作什么都不做，走完也是白跑，因此和缺少纳西妲一样不执行
        if (task.HasAction(ActionEnum.Mining.Code)
            && MiningHandler.AvatarNames.All(name => _combatScenes.SelectAvatar(name) == null))
        {
            Logger.LogError("此路径存在挖矿动作，队伍中没有能挖矿的角色:{Names}，无法执行此路径！", string.Join(",", MiningHandler.AvatarNames));
            _missingCharacter = "能挖矿的角色";
            return false;
        }

        if (task.HasAction(ActionEnum.LinneaMining.Code) && _combatScenes.SelectAvatar("莉奈娅") == null)
        {
            Logger.LogError("此路径存在莉奈娅挖矿动作，队伍中没有莉奈娅，无法执行此路径！");
            _missingCharacter = "莉奈娅";
            return false;
        }

        // 把所有需要切换的角色编号记录下来
        Dictionary<string, ElementalType> map = new()
        {
            { ActionEnum.HydroCollect.Code, ElementalType.Hydro },
            { ActionEnum.ElectroCollect.Code, ElementalType.Electro },
            { ActionEnum.AnemoCollect.Code, ElementalType.Anemo },
            { ActionEnum.PyroCollect.Code, ElementalType.Pyro }
        };

        foreach (var (action, el) in map)
        {
            if (!ValidateElementalActionAvatarIndex(task, action, el, _combatScenes))
            {
                return false;
            }
        }

        return true;
    }

    private bool ValidateElementalActionAvatarIndex(PathingTask task, string action, ElementalType el,
        CombatScenes combatScenes)
    {
        if (task.HasAction(action))
        {
            foreach (var avatar in combatScenes.GetAvatars())
            {
                if (ElementalCollectAvatarConfigs.Get(avatar.Name, el) != null)
                {
                    return true;
                }
            }

            Logger.LogError("此路径存在 {El}元素采集 动作，队伍中没有对应元素角色:{Names}，无法执行此路径！", el.ToChinese(),
                string.Join(",", ElementalCollectAvatarConfigs.GetAvatarNameList(el)));
            _missingCharacter = $"能进行{el.ToChinese()}元素采集的角色";
            return false;
        }
        else
        {
            return true;
        }
    }

    private List<List<WaypointForTrack>> ConvertWaypointsForTrack(List<Waypoint> positions, PathingTask task)
    {
        // 把 X Y 转换为 MatX MatY
        var allList = positions.Select(waypoint =>
        {
            WaypointForTrack wft = new WaypointForTrack(waypoint, task.Info.MapName, task.Info.MapMatchMethod);
            wft.Misidentification=waypoint.PointExtParams.Misidentification;
            return wft;
        }).ToList();

        // 按照WaypointType.Teleport.Code切割数组
        var result = new List<List<WaypointForTrack>>();
        var tempList = new List<WaypointForTrack>();
        foreach (var waypoint in allList)
        {
            if (waypoint.Type == WaypointType.Teleport.Code)
            {
                if (tempList.Count > 0)
                {
                    result.Add(tempList);
                    tempList = new List<WaypointForTrack>();
                }
            }

            tempList.Add(waypoint);
        }

        result.Add(tempList);

        return result;
    }

    /// <summary>
    /// 尝试队伍回血，如果单人回血，由于记录检查时是哪位残血，则当作行走位处理。
    /// </summary>
    private async Task<bool> TryPartyHealing()
    {
        if (_combatScenes is null) return false;
        foreach (var avatar in _combatScenes.GetAvatars())
        {
            if (avatar.Name == "白术")
            {
                if (avatar.TrySwitch())
                {
                    //1命白术能两次
                    InputHub.Foreground.SimulateAction(GIActions.ElementalSkill);
                    await _runtime.Delay(800, ct);
                    InputHub.Foreground.SimulateAction(GIActions.ElementalSkill);
                    await _runtime.Delay(800, ct);
                    await SwitchAvatar(PartyConfig.MainAvatarIndex);
                    await _runtime.Delay(4000, ct);
                    return true;
                }

                break;
            }
            else if (avatar.Name == "希格雯")
            {
                if (avatar.TrySwitch())
                {
                    InputHub.Foreground.SimulateAction(GIActions.ElementalSkill);
                    await _runtime.Delay(11000, ct);
                    await SwitchAvatar(PartyConfig.MainAvatarIndex);
                    return true;
                }

                break;
            }
            else if (avatar.Name == "珊瑚宫心海")
            {
                if (avatar.TrySwitch())
                {
                    InputHub.Foreground.SimulateAction(GIActions.ElementalSkill);
                    await _runtime.Delay(500, ct);
                    //尝试Q全队回血
                    InputHub.Foreground.SimulateAction(GIActions.ElementalBurst);
                    //单人血只给行走位加血
                    await SwitchAvatar(PartyConfig.MainAvatarIndex);
                    await _runtime.Delay(5000, ct);
                    return true;
                }
            }
        }

        return false;
    }

    private async Task RecoverWhenLowHp(WaypointForTrack waypoint)
    {
        var timing = PartyConfig.RecoverTiming;
        if (timing == RecoverTiming.Never)
        {
            return;
        }

        if (timing == RecoverTiming.OnlyTeleport && waypoint.Type != WaypointType.Teleport.Code)
        {
            return;
        }

        using var region = _runtime.CaptureToRectArea();
        if (Bv.CurrentAvatarIsLowHp(region) && !(await TryPartyHealing() && Bv.CurrentAvatarIsLowHp(region)))
        {
            Logger.LogInformation("当前角色血量过低，去七天神像恢复");
            await TpStatueOfTheSeven();
            throw new RetryException("回血完成后重试路线");
        }
        else if (Bv.ClickIfInReviveModal(region))
        {
            await Bv.WaitForMainUi(_runtime, ct); // 等待主界面加载完成
            Logger.LogInformation("复苏完成");
            await _runtime.Delay(4000, ct);
            // 血量肯定不满，直接去七天神像回血
            await TpStatueOfTheSeven();
            throw new RetryException("回血完成后重试路线");
        }
    }

    private async Task TpStatueOfTheSeven()
    {
        // tp 到七天神像回血
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct);
        await RunnerContext.Instance.StopAutoPickRunTask(async () => await tpTask.TpToStatueOfTheSeven(), 5);
        Logger.LogInformation("血量恢复完成。【设置】-【七天神像设置】可以修改回血相关配置。");
    }

    /// <summary>
    /// 尝试自动领取派遣奖励，
    /// </summary>
    /// <returns>是否可以领取派遣奖励</returns>
    private async Task<bool> TryGetExpeditionRewardsDispatch(ITpTask? tpTask = null)
    {
        if (tpTask == null)
        {
            tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct);
        }
        
        // 最小5分钟间隔
        if ( _combatScenes?.CurrentMultiGameStatus?.IsInMultiGame == true || (DateTime.UtcNow - _lastGetExpeditionRewardsTime).TotalMinutes < 5)
        {
            return false;
        }

        //打开大地图操作
        await tpTask.OpenBigMapUi();
        bool changeBigMap = false;
        string adventurersGuildCountry =
            _config.AccountGeneralConfig.AutoFetchDispatchAdventurersGuildCountry;
        if (!RunnerContext.Instance.isAutoFetchDispatch && adventurersGuildCountry != "无" && !string.IsNullOrEmpty(adventurersGuildCountry))
        {
            using var ra1 = _runtime.CaptureToRectArea();
            var textRect = new Rect(60, 20, 160, 260);
            using var textMat = new Mat(ra1.SrcMat, textRect);
            string text = OcrFactory.Paddle.Ocr(textMat);
            if (text.Contains("探索派遣奖励"))
            {
                changeBigMap = true;
                Logger.LogInformation("开始自动领取派遣任务！");
                try
                {
                    RunnerContext.Instance.isAutoFetchDispatch = true;
                    await RunnerContext.Instance.StopAutoPickRunTask(
                        async () => await new GoToAdventurersGuildTask(_runtime, _config).Start(adventurersGuildCountry, ct, null, true),
                        5);
                    Logger.LogInformation("自动领取派遣结束，回归原任务！");
                }
                catch (Exception e)
                {
                    Logger.LogInformation("未知原因，发生异常，尝试继续执行任务！");
                }
                finally
                {
                    RunnerContext.Instance.isAutoFetchDispatch = false;
                    _lastGetExpeditionRewardsTime = DateTime.UtcNow; // 无论成功与否都更新时间
                }
            }
        }

        return changeBigMap;
    }

    private async Task HandleTeleportWaypoint(WaypointForTrack waypoint)
    {
        var forceTp = waypoint.Action == ActionEnum.ForceTp.Code;
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct);
        await TryGetExpeditionRewardsDispatch(tpTask);
        var (tpX, tpY) = await tpTask.Tp(waypoint.GameX, waypoint.GameY, waypoint.MapName, forceTp);
        var (tprX, tprY) = MapManager.GetMap(waypoint.MapName, waypoint.MapMatchMethod)
            .ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f((float)tpX, (float)tpY));
        _lastKnownValidPosition = new Point2f(tprX, tprY);
        prePosition = default;
        Navigation.SetPrevPosition(tprX, tprY); // 通过上一个位置直接进行局部特征匹配
        await _runtime.Delay(500, ct); // 多等一会
    }

    public async Task FaceTo(WaypointForTrack waypoint)
    {
        Point2f position;
        using (var screen = _runtime.CaptureToRectArea())
        {
            position = await GetPosition(screen, waypoint);
        }
        var targetOrientation = Navigation.GetTargetOrientation(waypoint, position);
        Logger.LogDebug("朝向点，位置({x2},{y2})", $"{waypoint.GameX:F1}", $"{waypoint.GameY:F1}");
        await WaitUntilRotatedTo(targetOrientation, 2);
        await _runtime.Delay(500, ct);
    }

    public DateTime moveToStartTime;

    /// <summary>粗略接近路径点，卡住时自动脱困</summary>
    /// <param name="waypoint">路径点</param>
    public Task MoveTo(WaypointForTrack waypoint) => MoveTo(waypoint, true);

    /// <summary>粗略接近路径点</summary>
    /// <param name="waypoint">路径点</param>
    /// <param name="enableUnstuck">是否监测卡死并自动脱困。调用方自己处理移动失败时关闭</param>
    public async Task MoveTo(WaypointForTrack waypoint, bool enableUnstuck)
    {
        // 切人
        await SwitchAvatar(PartyConfig.MainAvatarIndex);
        // 切人完成时刻：切人后有约1秒CD，期间无法切换到其他角色（用于生存位）
        var switchAvatarTime = DateTime.UtcNow;

        Point2f position;
        using (var initialScreen = _runtime.CaptureToRectArea())
        {
            position = await GetPosition(initialScreen, waypoint);
        }
        var hasConfirmedValidPosition = IsPositionWithinTrackRange(position, waypoint);
        var prevNotTooFarPosition = ResolveInitialValidPosition(position, _lastKnownValidPosition, waypoint);
        int targetOrientation = 0;
        Logger.LogDebug("粗略接近途经点，位置({x2},{y2})", $"{waypoint.GameX:F1}", $"{waypoint.GameY:F1}");
        if (hasConfirmedValidPosition)
        {
            _lastKnownValidPosition = position;
            targetOrientation = Navigation.GetTargetOrientation(waypoint, position);
            await WaitUntilRotatedTo(targetOrientation, 5);
        }
        else
        {
            // 初始定位已超出有效范围（如跨区传送到地下分层锚点时小地图尚未切层），避免用错误坐标反向转向或污染恢复锚点。
            prePosition = default;
            if (prevNotTooFarPosition != default)
            {
                Navigation.SetPrevPosition(prevNotTooFarPosition.X, prevNotTooFarPosition.Y);
            }
            else
            {
                Navigation.Reset();
            }
        }
        moveToStartTime = DateTime.UtcNow;
        var fastMode = false;
        var fastModeColdTime = DateTime.MinValue;
        int num = 0, distanceTooFarRetryCount = 0, consecutiveRotationCountBeyondAngle = 0;
        // 连续偏角>5°持续状态的起始时间（配合帧数下限使用，替代原纯帧计数）
        DateTime beyondAngleStartTime = DateTime.MinValue;
        var hurryOnState = new HurryOnState();

        // 卡死监测。运动状态需要识图，降低频率避免影响赶路的帧率
        var monitor = enableUnstuck ? new MovementMonitor(waypoint.MoveMode == MoveModeEnum.Climb.Code) : null;
        _movementMonitor = monitor;
        var unstuckCounter = new UnstuckCounter();
        var motion = MotionStatus.Normal;
        var motionTime = DateTime.MinValue;
        Point2f? lastTrackPosition = null;
        double lastDiff = 0;

        // 仅在确认初始定位有效后按下w，避免定位未就绪时盲走撞墙或坠崖
        if (hasConfirmedValidPosition)
        {
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
        }
        // 赶路帧间隔：始终使用配置值（5-150 钳制），不依赖是否配置赶路角色（空选也可用）
        // 选瓦雷莎时钳制上限 50ms：夜魂疾冲的 E 窗口检测依赖高频帧，间隔再大也不生效
        var hurryFrameIntervalUpper = _hurryOnAvatar == "瓦雷莎" ? 50 : 150;
        var hurryFrameInterval = Math.Clamp(PartyConfig.HurryOnFrameInterval, 5, hurryFrameIntervalUpper);
        while (!ct.IsCancellationRequested)
        {
            if (hasConfirmedValidPosition && !InputHub.Foreground.IsKeyDown(GIActions.MoveForward.ToActionKey().ToVK()))
            {
                InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
            }

            num++;
            if ((DateTime.UtcNow - moveToStartTime).TotalSeconds > 240)
            {
                Logger.LogWarning("执行超时，放弃此次追踪");
                throw new RetryException("路径点执行超时，放弃整条路径");
            }

            using var screen = _runtime.CaptureToRectArea();

            EndJudgment(screen);

            (position, var isLocated) = await LocateAsync(screen, waypoint);
            var distance = Navigation.GetDistance(waypoint, position);
            Debug.WriteLine($"接近目标点中，距离为{distance}");

            // 提交监测样本。沿用旧坐标时不算识别到新坐标，避免定位失败被当成没动
            var locatedPosition = isLocated ? ToTrackPoint(waypoint, position) : null;
            var movementState = MovementState.Normal;
            if (monitor != null)
            {
                if ((DateTime.UtcNow - motionTime).TotalMilliseconds > 300)
                {
                    motion = Bv.GetMotionStatus(screen);
                    motionTime = DateTime.UtcNow;
                }

                movementState = monitor.Observe(new MovementSample(_activeClock.Elapsed, locatedPosition,
                    locatedPosition?.DistanceTo(ToTrackPoint(waypoint)) ?? 0, motion, Math.Abs(lastDiff) > UnstuckOptions.TurningAngle));
                if (movementState == MovementState.PositionLost)
                {
                    await RecoverLostPositionAsync(waypoint);
                    // 恢复定位时已松开冲刺键
                    fastMode = false;
                    continue;
                }
            }

            if (position != default && distance < ArriveDistance)
            {
                Logger.LogDebug("到达路径点附近");
                break;
            }

            if (position == default || distance > DistanceTooFarThreshold)
            {
                if (pathExecutorSuspend.CheckAndResetSuspendPoint())
                {
                    throw new RetryNoCountException("可能暂停导致路径过远，重试一次此路线！");
                }
                else
                {
                    distanceTooFarRetryCount++;
                    if (distanceTooFarRetryCount > 50)
                    {
                        if (position == new Point2f())
                        {
                            throw new HandledException("重试多次后，当前点位无法被识别，放弃此路径！");
                        }
                        else
                        {
                            Logger.LogWarning($"距离过远（{position.X},{position.Y}）->（{waypoint.X},{waypoint.Y}）={distance}，重试多次后仍然失败，放弃此路径点！");
                            throw new HandledException("目标距离过远，可能是当前点位无法识别，放弃此路径！");
                        }
                    }
                    else
                    {
                        // 取余减少日志输出频率
                        if (distanceTooFarRetryCount % 5 == 0)
                        {
                            Logger.LogWarning($"距离过远（{position.X},{position.Y}）->（{waypoint.X},{waypoint.Y}）={distance}，重试");
                        }
                        // 取余减少判断频率
                        if (distanceTooFarRetryCount % 10 == 0)
                        {
                            // 停下等待定位恢复，恢复后重新转向再前进
                            hasConfirmedValidPosition = false;
                            ReleaseMovementKeys();
                            fastMode = false;
                            await ResolveAnomalies(screen);
                            prePosition = default;
                            var (recoveryAction, recoveryTarget) = DecideTooFarRecovery(distanceTooFarRetryCount, prevNotTooFarPosition, waypoint);
                            if (recoveryAction == TooFarRecoveryAction.ResetToPosition)
                            {
                                Logger.LogInformation($"重置到上次正确识别的坐标 ({recoveryTarget.X},{recoveryTarget.Y})");
                                Navigation.SetPrevPosition(recoveryTarget.X, recoveryTarget.Y);
                            }
                            else
                            {
                                Logger.LogInformation("上次正确坐标不可用或局部重置未恢复，清空局部位置以触发全局地图匹配");
                                Navigation.Reset();
                            }
                            // 淡入淡出特效
                            await _runtime.Delay(500, ct);
                        }
                        await _runtime.Delay(50, ct);
                        continue;
                    }
                }
            }
            else
            {
                prevNotTooFarPosition = position;
                _lastKnownValidPosition = position;
                if (!hasConfirmedValidPosition)
                {
                    targetOrientation = Navigation.GetTargetOrientation(waypoint, position);
                    var isRotated = await WaitUntilRotatedTo(targetOrientation, 5);
                    // 等待定位和转向时人站着不动，不能计入卡死监测
                    monitor?.Reset();
                    if (!isRotated)
                    {
                        // 转向失败时保持停止并在下一轮重新尝试，避免未朝向目标就恢复前进
                        await _runtime.Delay(hurryFrameInterval, ct);
                        continue;
                    }

                    hasConfirmedValidPosition = true;
                    num = 0;
                    hurryOnState = new HurryOnState();
                    consecutiveRotationCountBeyondAngle = 0;
                    beyondAngleStartTime = DateTime.MinValue;
                    lastDiff = 0;
                    InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
                    // 避免复用转向前的旧 screen 触发 RotateToApproach 导致恢复当帧转向超调，按正常帧间隔进入下一轮重新截图。
                    await _runtime.Delay(hurryFrameInterval, ct);
                    continue;
                }
            }

            // 卡住时脱困；上次卡过且有有效绕行方式的位置提前绕行
            if (monitor != null)
            {
                if (locatedPosition is { } trackPosition)
                {
                    _trail.Add(trackPosition);
                    lastTrackPosition = trackPosition;
                }

                if (lastTrackPosition is { } stuckPosition &&
                    (movementState != MovementState.Normal || ShouldDetourProactively(unstuckCounter, stuckPosition)))
                {
                    if (await HandleStuckAsync(waypoint, movementState, stuckPosition, unstuckCounter))
                    {
                        break;
                    }

                    // 脱困时已松开前进和冲刺键，移动相关的状态需要重新开始
                    fastMode = false;
                    hurryOnState = new HurryOnState();
                    consecutiveRotationCountBeyondAngle = 0;
                    beyondAngleStartTime = DateTime.MinValue;
                    lastDiff = 0;
                    continue;
                }
            }

            // 旋转视角
            targetOrientation = Navigation.GetTargetOrientation(waypoint, position);
            //执行旋转
            var diff = _rotateTask.RotateToApproach(targetOrientation, screen);
            lastDiff = diff;
            // 进入MoveTo超过2秒且至少5帧后才启用旋转纠正（绕过起步阶段的抖动）
            if ((DateTime.UtcNow - moveToStartTime).TotalSeconds > 2 && num >= 5)
            {
                if (Math.Abs(diff) > 5)
                {
                    consecutiveRotationCountBeyondAngle++;
                    if (beyondAngleStartTime == DateTime.MinValue)
                    {
                        beyondAngleStartTime = DateTime.UtcNow;
                    }
                }
                else
                {
                    consecutiveRotationCountBeyondAngle = 0;
                    beyondAngleStartTime = DateTime.MinValue;
                }

                // 连续偏角>5°持续超过2秒（且至少3帧）时，说明边走边转不动，松W站定转向
                if (consecutiveRotationCountBeyondAngle >= 3
                    && (DateTime.UtcNow - beyondAngleStartTime).TotalSeconds > 2)
                {
                    // 松W键，站定好转向，转完重新按下W继续走
                    InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
                    await WaitUntilRotatedTo(targetOrientation, 2);
                    InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
                }
            }

            // 赶路逻辑（使用角色技能加速赶路）
            var hurryOnResult = await TryHurryOnAsync(diff, waypoint, distance, screen, num, hurryOnState);
            if (hurryOnResult)
            {
                // continue 会跳过底部 await Delay(...)，
                // 导致 async state machine 的 MoveNext() 永不返回，调用栈逐轮叠加直到溢出。
                // 在此处显式等待以展开栈。
                await _runtime.Delay(hurryFrameInterval, ct);
                continue;
            }

            // 根据指定方式进行移动
            if (waypoint.MoveMode == MoveModeEnum.Fly.Code)
            {
                var isFlying = Bv.GetMotionStatus(screen) == MotionStatus.Fly;
                if (!isFlying)
                {
                    Debug.WriteLine("未进入飞行状态，按下空格");
                    InputHub.Foreground.SimulateAction(GIActions.Jump);
                    await _runtime.Delay(200, ct);
                }

                await _runtime.Delay(100, ct);
                continue;
            }

            if (waypoint.MoveMode == MoveModeEnum.Jump.Code)
            {
                InputHub.Foreground.SimulateAction(GIActions.Jump);
                await _runtime.Delay(200, ct);
                continue;
            }

            // 只有设置为run才会一直疾跑
            if (waypoint.MoveMode == MoveModeEnum.Run.Code)
            {
                if (distance > 20 != fastMode) // 距离大于20时可以使用疾跑/自由泳
                {
                    if (fastMode)
                    {
                        InputHub.Foreground.SimulateAction(GIActions.SprintMouse, KeyType.KeyUp);
                    }
                    else
                    {
                        InputHub.Foreground.SimulateAction(GIActions.SprintMouse, KeyType.KeyDown);
                    }

                    fastMode = !fastMode;
                }
            }
            else if (waypoint.MoveMode == MoveModeEnum.Dash.Code)
            {
                if (distance > 20) // 距离大于25时可以使用疾跑
                {
                    if (Math.Abs((fastModeColdTime - DateTime.UtcNow).TotalMilliseconds) > 1000) //冷却一会
                    {
                        fastModeColdTime = DateTime.UtcNow;
                        InputHub.Foreground.SimulateAction(GIActions.SprintMouse);
                    }
                }
            }
            else if (waypoint.MoveMode != MoveModeEnum.Climb.Code) //否则自动短疾跑
            {
                // 使用 E 技能
                if (distance > 10 && !string.IsNullOrEmpty(PartyConfig.GuardianAvatarIndex) &&
                    double.TryParse(PartyConfig.GuardianElementalSkillSecondInterval, out var s))
                {
                    if (s < 1)
                    {
                        Logger.LogWarning("元素战技冷却时间设置太短，不执行！");
                        return;
                    }

                    var ms = s * 1000;
                    if ((DateTime.UtcNow - _elementalSkillLastUseTime).TotalMilliseconds > ms)
                    {
                        // 可能刚切过人在冷却时间内
                        if ((DateTime.UtcNow - switchAvatarTime).TotalSeconds < 1 &&
                            (!string.IsNullOrEmpty(PartyConfig.MainAvatarIndex) &&
                             PartyConfig.GuardianAvatarIndex != PartyConfig.MainAvatarIndex))
                        {
                            await _runtime.Delay(800, ct); // 总共1s
                        }

                        await UseElementalSkill();
                        _elementalSkillLastUseTime = DateTime.UtcNow;
                    }
                }

                // 自动疾跑
                if (distance > 20 && PartyConfig.AutoRunEnabled)
                {
                    if (Math.Abs((fastModeColdTime - DateTime.UtcNow).TotalMilliseconds) > 2500) //冷却时间2.5s，回复体力用
                    {
                        fastModeColdTime = DateTime.UtcNow;
                        InputHub.Foreground.SimulateAction(GIActions.SprintMouse);
                    }
                }
            }

            // 使用小道具
            if (PartyConfig.UseGadgetIntervalMs > 0)
            {
                if ((DateTime.UtcNow - _useGadgetLastUseTime).TotalMilliseconds > PartyConfig.UseGadgetIntervalMs)
                {
                    InputHub.Foreground.SimulateAction(GIActions.QuickUseGadget);
                    _useGadgetLastUseTime = DateTime.UtcNow;
                }
            }

            await _runtime.Delay(hurryFrameInterval, ct);
        }

        // 抬起w键
        InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
    }

    private async Task UseElementalSkill()
    {
        if (string.IsNullOrEmpty(PartyConfig.GuardianAvatarIndex))
        {
            return;
        }

        await _runtime.Delay(200, ct);

        // 切人
        Logger.LogInformation("切换盾、回血角色，使用元素战技");
        var avatar = await SwitchAvatar(PartyConfig.GuardianAvatarIndex, true);
        if (avatar == null)
        {
            return;
        }

        // 钟离往身后放柱子
        if (avatar.Name == "钟离")
        {
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
            await _runtime.Delay(50, ct);
            InputHub.Foreground.SimulateAction(GIActions.MoveBackward);
            await _runtime.Delay(200, ct);
        }

        avatar.UseSkill(PartyConfig.GuardianElementalSkillLongPress);

        // 钟离往身后放柱子 后继续走路
        if (avatar.Name == "钟离")
        {
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
        }
    }

    private async Task MoveCloseTo(WaypointForTrack waypoint)
    {
        Point2f position;
        int targetOrientation;
        Logger.LogDebug("精确接近目标点，位置({x2},{y2})", $"{waypoint.GameX:F1}", $"{waypoint.GameY:F1}");

        var stepsTaken = 0;
        while (!ct.IsCancellationRequested)
        {
            stepsTaken++;
            if (stepsTaken > 25)
            {
                Logger.LogWarning("精确接近超时");
                break;
            }

            using var screen = _runtime.CaptureToRectArea();

            EndJudgment(screen);

            position = await GetPosition(screen, waypoint);
            if (Navigation.GetDistance(waypoint, position) < 2)
            {
                Logger.LogDebug("已到达路径点");
                break;
            }

            targetOrientation = Navigation.GetTargetOrientation(waypoint, position);
            await WaitUntilRotatedTo(targetOrientation, 2);
            // 小碎步接近
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyDown);
            Thread.Sleep(60);
            InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
            // InputHub.Foreground.Keyboard.KeyDown(User32.VK.VK_W).Sleep(60).KeyUp(User32.VK.VK_W);
            await _runtime.Delay(20, ct);
        }

        InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);

        // 到达目的地后停顿一秒
        await _runtime.Delay(1000, ct);
    }

    private async Task BeforeMoveCloseToTarget(WaypointForTrack waypoint)
    {
        if (waypoint.MoveMode == MoveModeEnum.Fly.Code && waypoint.Action == ActionEnum.StopFlying.Code)
        {
            await _actionFactory.GetBeforeHandler(ActionEnum.StopFlying.Code).RunAsync(ct, waypoint);
        }
    }

    private async Task BeforeMoveToTarget(WaypointForTrack waypoint)
    {
        if (waypoint.Action == ActionEnum.UpDownGrabLeaf.Code)
        {
            InputHub.Foreground.Mouse.MiddleButtonClick();
            await _runtime.Delay(300, ct);
            using var screen = _runtime.CaptureToRectArea();
            var position = await GetPosition(screen, waypoint);
            var targetOrientation = Navigation.GetTargetOrientation(waypoint, position);
            await WaitUntilRotatedTo(targetOrientation, 10);
            var handler = _actionFactory.GetBeforeHandler(waypoint.Action);
            await handler.RunAsync(ct, waypoint);
        }
        else if (waypoint.Action == ActionEnum.LogOutput.Code)
        {
            Logger.LogInformation(waypoint.LogInfo);
        }
    }

    private async Task AfterMoveToTarget(WaypointForTrack waypoint)
    {
        if (waypoint.Action == ActionEnum.NahidaCollect.Code
            || waypoint.Action == ActionEnum.PickAround.Code
            || waypoint.Action == ActionEnum.Fight.Code
            || waypoint.Action == ActionEnum.HydroCollect.Code
            || waypoint.Action == ActionEnum.ElectroCollect.Code
            || waypoint.Action == ActionEnum.AnemoCollect.Code
            || waypoint.Action == ActionEnum.PyroCollect.Code
            || waypoint.Action == ActionEnum.CombatScript.Code
            || waypoint.Action == ActionEnum.Mining.Code
            || waypoint.Action == ActionEnum.LinneaMining.Code
            || waypoint.Action == ActionEnum.Fishing.Code
            || waypoint.Action == ActionEnum.ExitAndRelogin.Code
            || waypoint.Action == ActionEnum.EnterAndExitWonderland.Code
            || waypoint.Action == ActionEnum.SetTime.Code
            || waypoint.Action == ActionEnum.UseGadget.Code
            || waypoint.Action == ActionEnum.PickUpCollect.Code)
        {
            var handler = _actionFactory.GetAfterHandler(waypoint.Action);
            //,PartyConfig
            await handler.RunAsync(ct, waypoint, PartyConfig);
            //统计结束战斗的次数
            if (waypoint.Action == ActionEnum.Fight.Code)
            {
                _successFightCount++;
            }
            await _runtime.Delay(1000, ct);
        }
    }

    private async Task<Avatar?> SwitchAvatar(string index, bool needSkill = false)
    {
        if (string.IsNullOrEmpty(index))
        {
            return null;
        }

        var avatar = _combatScenes?.SelectAvatar(int.Parse(index));
        if (avatar == null) return null;
        if (needSkill && !avatar.IsSkillReady())
        {
            Logger.LogInformation("角色{Name}技能未冷却，跳过。", avatar.Name);
            return null;
        }

        var success = avatar.TrySwitch(5);//多切换一次，否则如果切人纠正要等下一个循环
        if (success)
        {
            await _runtime.Delay(100, ct);
            return avatar;
        }

        Logger.LogInformation("尝试切换角色{Name}失败！", avatar.Name);
        return null;
    }
    
    /// <summary>
    /// 根据时间在两个点之间插值。
    /// </summary>
    /// <param name="startPoint">起点坐标</param>
    /// <param name="endPoint">终点坐标</param>
    /// <param name="startTime">起始时间</param>
    /// <param name="midTime">中间时间</param>
    /// <param name="endTime">结束时间</param>
    /// <returns>中间点坐标</returns>
    public static Point2f InterpolatePointByTime(
        Point2f startPoint,
        Point2f endPoint,
        DateTime startTime,
        DateTime midTime,
        DateTime endTime)
    {
        // 计算时间差
        double totalMillis = (endTime - startTime).TotalMilliseconds;
        double midMillis = (midTime - startTime).TotalMilliseconds;

        // 防止除以0
        if (totalMillis == 0)
            return startPoint;

        // 计算比例
        float t = (float)(midMillis / totalMillis);
        if (t>1.0f)
        {
            t = 1.0f;
        }
        // 插值计算
        float x = startPoint.X + (endPoint.X - startPoint.X) * t;
        float y = startPoint.Y + (endPoint.Y - startPoint.Y) * t;

        return new Point2f(x, y);
    }
    
    private  Point2f prePosition;
    private  DateTime preTime;
    //自动构造点位的最大时间
    private int maxAutoPositionTime=10000; 
    private async Task WaitForCloseMap(int maxAttempts, int delayMs)
    {
        await _runtime.Delay(delayMs, ct);
        for (var i = 0; i < maxAttempts; i++)
        {
            using var capture = _runtime.CaptureToRectArea();
            if (Bv.IsInMainUi(capture))
            {
                return;
            }

            await _runtime.Delay(delayMs, ct);
        }
        
    }

    private async Task<Point2f> GetPosition(ImageRegion imageRegion, WaypointForTrack waypoint)
    {
        return (await LocateAsync(imageRegion, waypoint)).Position;
    }

    /// <summary>小地图持续识别失败时，已连续打开大地图识别的次数</summary>
    private int _bigMapRecognitionTimes;

    public bool GetPositionAndTimeSuspendFlag = false;

    /// <summary>识别当前坐标，识别失败时按路径点的异常识别设置处理</summary>
    /// <param name="imageRegion">当前截图</param>
    /// <param name="waypoint">当前路径点</param>
    /// <returns>坐标，以及它是否为本次识别所得（沿用旧坐标或识别失败时为 false）</returns>
    private async Task<(Point2f Position, bool IsLocated)> LocateAsync(ImageRegion imageRegion, WaypointForTrack waypoint)
    {
        var position = Navigation.GetPosition(imageRegion, waypoint.MapName, waypoint.MapMatchMethod);
        var isLocated = position != new Point2f();
        if (position == new Point2f())
        {
            if (!Bv.IsInMainUi(imageRegion))
            {
                Logger.LogDebug("小地图位置定位失败，且当前不是主界面，进入异常处理");
                await ResolveAnomalies(imageRegion);
            }
        }

        var distance = Navigation.GetDistance(waypoint, position);
        //中途暂停过，地图未识别到
        if (position is {X:0,Y:0} && GetPositionAndTimeSuspendFlag)
        {
            GetPositionAndTimeSuspendFlag = false;
            throw new RetryNoCountException("可能暂停导致路径过远，重试一次此路线！");
        }
        //何时处理   pathTooFar  路径过远  unrecognized 未识别
        if ((position is {X:0,Y:0} && waypoint.Misidentification.Type.Contains("unrecognized")) || (distance>500 && waypoint.Misidentification.Type.Contains("pathTooFar")))
        {
            if (waypoint.Misidentification.HandlingMode == "previousDetectedPoint")
            {
                if (prePosition != default)
                {
                    position = prePosition;
                    isLocated = false;
                    Logger.LogInformation(@$"未识别到具体路径，取上次点位");
                }
            }else if (waypoint.Misidentification.HandlingMode == "mapRecognition"){
                // 小地图一直认不出来时不无限次开地图，超过次数后沿用上次坐标，由卡死监测按定位丢失处理
                if (_bigMapRecognitionTimes >= UnstuckOptions.MaxBigMapRecognitions)
                {
                    position = prePosition;
                    isLocated = false;
                }
                else
                {
                    _bigMapRecognitionTimes++;
                    var bigMapPosition = await LocateByBigMapAsync(waypoint);
                    isLocated = bigMapPosition != default;
                    if (isLocated)
                    {
                        position = bigMapPosition;
                        if (IsPositionWithinTrackRange(position, waypoint))
                        {
                            prePosition = position;
                            preTime = DateTime.Now;
                        }
                    }
                    else
                    {
                        // 大地图也识别失败时沿用上次坐标，避免用无效坐标计算方向
                        position = prePosition;
                    }
                }
            }
            
            /*if (prePosition!=default)
            {*/
                //position = InterpolatePointByTime(prePosition,new Point2f((float)waypoint.GameX,(float)waypoint.GameY),preTime,DateTime.Now,preTime.AddMilliseconds(maxAutoPositionTime));
                //Logger.LogInformation(@$"未识别到具体路径，预测其路径为（{position.X},{position.Y}）,开始结束点位为：（{prePosition.X},{prePosition.Y}）（{waypoint.GameX},{waypoint.GameY}）");
                //Point2f GetBigMapCenterPoint(string mapName)

               // Logger.LogInformation(@$"未识别到具体路径，打开地图计算中心点({position.X},{position.Y})");
                //position =prePosition;
           // }

        }
        else
        {
            // 超距的坐标多为误匹配，不作为上次坐标
            if (IsPositionWithinTrackRange(position, waypoint))
            {
                prePosition = position;
                preTime = DateTime.Now;
            }

            if (isLocated)
            {
                _bigMapRecognitionTimes = 0;
            }
        }

        //Logger.LogDebug("识别到路径："+position.X+","+position.Y);
        return (position, isLocated);
    }

    /// <summary>打开大地图，用地图中心点识别当前坐标，完成后关闭地图</summary>
    /// <param name="waypoint">当前路径点，提供地图信息</param>
    /// <returns>地图图像坐标，识别失败时为默认值</returns>
    private async Task<Point2f> LocateByBigMapAsync(WaypointForTrack waypoint)
    {
        //大地图识别坐标
        Point2f position = default;
        var tpTask = Pluggable.Get<ITpTaskFactory>().Create(_runtime, _config, ct);
        await tpTask.OpenBigMapUi(mapName: waypoint.MapName);
        try
        {
            position = MapManager.GetMap(waypoint.MapName, waypoint.MapMatchMethod).ConvertGenshinMapCoordinatesToImageCoordinates(tpTask.GetPositionFromBigMap(waypoint.MapName));
            if (position != default)
            {
                // 小地图接着在大地图识别到的位置附近匹配
                Navigation.SetPrevPosition(position.X, position.Y);
            }
        }
        catch (Exception e)
        {
            Logger.LogInformation(@$"地图中心点识别失败！");
            Logger.LogDebug(e, "地图中心点识别失败");
        }

        InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
        //Bv.IsInMainUi(imageRegion);
        await WaitForCloseMap(10,200);
        Logger.LogInformation(@$"未识别到具体路径，打开地图计算中心点({position.X},{position.Y})");
        return position;
    }

    private async Task<bool> WaitUntilRotatedTo(int targetOrientation, int maxDiff)
    {
        if (await _rotateTask.WaitUntilRotatedTo(targetOrientation, maxDiff))
        {
            return true;
        }
        await ResolveAnomalies();
        return await _rotateTask.WaitUntilRotatedTo(targetOrientation, maxDiff);
    }

    /**
     * 处理各种异常场景
     * 需要保证耗时不能太高
     */
    private async Task ResolveAnomalies(ImageRegion? imageRegion = null)
    {
        using var ownedImageRegion = imageRegion == null ? _runtime.CaptureToRectArea() : null;
        imageRegion ??= ownedImageRegion!;

        // 一些异常界面处理
        var cookRa = imageRegion.Find(GetAutoSkipRecognitionObject("Cook", imageRegion));
        var closeRa = imageRegion.Find(GetAutoSkipRecognitionObject("PageCloseMain", imageRegion));
        var closeRa2 = imageRegion.Find(ElementRecognition.Get("PageCloseWhite", imageRegion));
        var closeRa3 = imageRegion.Find(GetAutoSkipRecognitionObject("PageClose", imageRegion));
        if (cookRa.IsExist() || closeRa.IsExist() || closeRa2.IsExist() || closeRa3.IsExist())
        {
            // 排除大地图
            if (Bv.IsInBigMapUi(imageRegion))
            {
                return;
            }

            Logger.LogInformation("检测到其他界面，使用ESC关闭界面");
            InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
            await _runtime.Delay(1000, ct); // 等待界面关闭
        }


        // 处理月卡
        await _blessingOfTheWelkinMoonTask.Start(ct);

        if (PartyConfig.AutoSkipEnabled)
        {
            // 判断是否进入剧情
            await AutoSkip();
        }
    }

    private async Task AutoSkip()
    {
        using var ra = _runtime.CaptureToRectArea();
        var disabledUiButtonRa = ra.Find(GetAutoSkipRecognitionObject("DisabledUiButton", ra));
        if (disabledUiButtonRa.IsExist())
        {
            Logger.LogWarning("进入剧情，自动点击剧情直到结束");

            if (_autoSkipTrigger == null)
            {
                _autoSkipTrigger = new AutoSkipTrigger(_runtime, _config, new AutoSkipConfig
                {
                    Enabled = true,
                    QuicklySkipConversationsEnabled = true, // 快速点击过剧情
                    ClosePopupPagedEnabled = true,
                    ClickChatOption = "优先选择最后一个选项",
                });
                // 这个实例由路径追踪自己驱动，不经过调度器，需要手动进入启用状态
                _autoSkipTrigger.OnEnabled(null);
            }

            int noDisabledUiButtonTimes = 0;

            while (true)
            {
                using var captureContent = new CaptureContent(_runtime.CaptureToRectArea());
                var currentCapture = captureContent.CaptureRectArea;
                disabledUiButtonRa = currentCapture.Find(GetAutoSkipRecognitionObject("DisabledUiButton", currentCapture));
                if (disabledUiButtonRa.IsExist())
                {
                    _autoSkipTrigger.OnCapture(captureContent);
                    noDisabledUiButtonTimes = 0;
                }
                else
                {
                    noDisabledUiButtonTimes++;
                    if (noDisabledUiButtonTimes > 10)
                    {
                        Logger.LogInformation("自动剧情结束");
                        break;
                    }
                }

                await _runtime.Delay(210, ct);
            }
        }
    }

    private void EndJudgment(ImageRegion ra)
    {
        if (EndAction != null && EndAction(ra))
        {
            throw new HandledException("达成结束条件，结束地图追踪");
        }
    }
}
