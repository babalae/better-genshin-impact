using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Script.Dependence;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Exceptions;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.QuickTeleport.Assets;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using Fischless.GameCapture;
using BetterGenshinImpact.GameTask.I18n;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

/// <summary>
/// 传送任务，是 <see cref="ITpTask"/> 的内置实现。调用方通过 <see cref="ITpTaskFactory"/> 创建，不直接 new
/// </summary>
public class TpTask : ITpTask
{
    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根
    /// </summary>
    private readonly AllConfig _config;

    private readonly QuickTeleportAssets _assets;
    private readonly Rect _captureRect;
    private readonly double _zoomOutMax1080PRatio;
    private readonly TpConfig _tpConfig;
    private readonly string _mapMatchingMethod;
    private readonly BlessingOfTheWelkinMoonTask _blessingOfTheWelkinMoonTask;

    private readonly CancellationToken ct;
    /// <summary>
    /// 游戏语言，用于获取地区名的游戏内文本
    /// </summary>
    private readonly string _gameLanguage;

    /// <summary>
    /// 地区中文名（传送点数据中的 country、尘歌壶等）→ 游戏文本 key
    /// </summary>
    private static readonly FrozenDictionary<string, string> AreaNameGameTextKeys = new Dictionary<string, string>
    {
        ["蒙德"] = GameTextKeys.Map.Area.Mondstadt,
        ["璃月"] = GameTextKeys.Map.Area.Liyue,
        ["稻妻"] = GameTextKeys.Map.Area.Inazuma,
        ["须弥"] = GameTextKeys.Map.Area.Sumeru,
        ["枫丹"] = GameTextKeys.Map.Area.Fontaine,
        ["纳塔"] = GameTextKeys.Map.Area.Natlan,
        ["挪德卡莱"] = GameTextKeys.Map.Area.NodKrai,
        ["至冬"] = GameTextKeys.Map.Area.Snezhnaya,
        ["尘歌壶"] = GameTextKeys.Map.Area.SereniteaPot,
    }.ToFrozenDictionary();

    private const double DefaultDisplayTpPointZoomLevel = 4.4; // 传送点显示时的默认地图比例
    private const double MoonCanonDisplayTpPointZoomLevel = 3.0;
    private const double TeleportMaxZoomLevel = 6.0;
    private const double TeleportFinalZoomDistanceFactor = 36d;
    private const double MinTeleportZoomLevel = 1.0;
    private const int MaxMapZoomWheelBatchNotches = 16;
    private const int MapZoomWheelSignForZoomLevelIncrease = -1;
    private const int MapZoomWheelBurstIntervalMs = 15;
    private const int MapZoomWheelMeasureMinDelayMs = 120;
    private const double DefaultMapZoomLevelPerWheelNotch = 0.085;
    private const double MapDragPixelsPerStep = 48d;
    private const double MapDragFastStepRatio = 0.42d;
    private const double MapDragFastDistanceRatio = 0.85d;
    private const double MapClickSafeMargin = 35d;
    private const double MapUiForbiddenAreaWidth = 360d;
    private const double MapUiForbiddenAreaHeight = 430d;
    private const double MapLayerPanelWidth = 140d;
    private const double MapLayerPanelTop = 250d;
    private const double MapLayerPanelHeight = 570d;
    private const double NearbyMapIconPatternMinSearchRadius = 120d;
    private const double NearbyMapIconPatternMaxSearchRadius = 260d;
    private const double NearbyMapIconPatternNeighborDistanceRatio = 1.3d;
    private const double AbsoluteMapIconMaxCorrection = 60d;
    private const double AbsoluteMapIconInlierRadius = 14d;
    private const double AbsoluteMapIconOffsetBucketSize = 4d;
    private const int AbsoluteMapIconMaxTranslationHypotheses = 64;
    private const int AbsoluteMapIconCostScale = 1000;
    private const int AbsoluteMapIconDummyCost = 1_000_000;
    private const int AbsoluteMapIconInvalidCost = 10_000_000;
    private const double AbsoluteMapClickBaseUncertainty = 16d;
    private const double AbsoluteMapClickNeighborErrorRatio = 0.25d;
    private const double NearbyMapIconTemplateThreshold = 0.65d;
    private const double TeleportDragIconThreshold = 0.8d;
    private const int MapChooseCandidateClickRetryCount = 2;
    private const double TeleportFinalZoomMinNeighborScreenDistance = 96d;
    private const int TeleportClickableAreaRetryCount = 5;
    private const int TeleportClickableAreaRetryDelayMs = 80;
    private const int BigMapRectRetryIntervalMs = 150;
    private const int TeleportTimeoutMs = 60_000;
    private const double MapPositionRecognitionRecoveryZoomStep = 1.0;
    private static string? s_lastSuccessfulTeleportMapName;
    private double _mapZoomLevelPerWheelNotch = DefaultMapZoomLevelPerWheelNotch;
    private Point2f? _lastAreaSwitchCenterPoint;
    private string? _lastAreaSwitchCenterMapName;

    private sealed class MapChooseCandidate
    {
        public int Index { get; set; }
        public required string IconFileName { get; init; }
        public required string IconType { get; init; }
        public required string Text { get; init; }
        public required Rect IconRect { get; init; }
        public required Rect TextRect { get; init; }
        public required Rect ClickRect { get; init; }
    }

    private sealed class NearbyMapIcon
    {
        public required HashSet<string> IconTypes { get; init; }
        public required Rect Rect { get; init; }
        public required double Score { get; init; }
        public required double CenterX { get; init; }
        public required double CenterY { get; init; }
        public required double DistanceToTarget { get; init; }
    }

    private sealed class ExpectedVisibleMapIcon
    {
        public required GiTpPosition Tp { get; init; }
        public required double ScreenX { get; init; }
        public required double ScreenY { get; init; }
        public required HashSet<string> IconTypes { get; init; }
    }

    private sealed class AbsoluteMapIconPair
    {
        public required ExpectedVisibleMapIcon Expected { get; init; }
        public required NearbyMapIcon Observed { get; init; }
        public required double Error { get; init; }
    }

    internal readonly record struct MapProjectionTransform(
        double ScaleX,
        double ScaleY,
        double OffsetX,
        double OffsetY)
    {
        public static MapProjectionTransform Identity => new(1d, 1d, 0d, 0d);

        public (double X, double Y) Apply(double x, double y)
        {
            return (x * ScaleX + OffsetX, y * ScaleY + OffsetY);
        }
    }

    private sealed class AbsoluteMapIconAlignment
    {
        public required MapProjectionTransform Transform { get; init; }
        public required List<AbsoluteMapIconPair> Pairs { get; init; }
        public required double MeanError { get; init; }
    }

    private readonly record struct AbsoluteMapClickCandidate(double ClickX, double ClickY);

    private enum AbsoluteMapClickFailure
    {
        None,
        OutsideClickableArea,
        InsufficientPrecision,
        NeighborSafetyDistance,
    }

    private sealed class TeleportPanelNotOpenedException(string message) : TpPointNotActivate(message)
    {
    }

    // 点击前的定位失败不需要关闭面板，保留当前地图供下一次缩放重试。
    private class TeleportLocationException(string message, double zoomLevel) : Exception(message)
    {
        public double ZoomLevel { get; } = zoomLevel;
    }

    private sealed class TeleportClickAreaException(string reason, double x, double y, double zoomLevel, bool corrected = false)
        : TeleportLocationException(reason, zoomLevel)
    {
        public double X { get; } = x;
        public double Y { get; } = y;
        public bool Corrected { get; } = corrected;
    }

    private sealed class TeleportTargetContext
    {
        public required string MapName { get; init; }
        public bool Force { get; init; }
        public double RequestX { get; init; }
        public double RequestY { get; init; }
        public required GiTpPosition TargetTp { get; init; }
        public required GiTpPosition NearTp { get; init; }
        public double X { get; init; }
        public double Y { get; init; }
        public string? Country { get; init; }
        public double DistanceToNear { get; init; }
        public double FinalClickZoomLevel { get; init; }
    }

    private sealed class TeleportClickView
    {
        public required string MapName { get; init; }
        public required Rect BigMapInAllMapRect { get; init; }
        public double TargetX { get; init; }
        public double TargetY { get; init; }
        public double ClickX { get; init; }
        public double ClickY { get; init; }
        public double ZoomLevel { get; init; }
        public double NearestNeighborScreenDistance { get; init; }
        public double SearchRadius { get; init; }
        public double RequiredVisibleRadius { get; init; }
    }

    private sealed class TeleportClickViewEvaluation
    {
        public TeleportClickView? View { get; init; }
        public double RequiredVisibleRadius { get; init; }
        public double ZoomLevel { get; init; }
        public double ClickX { get; init; }
        public double ClickY { get; init; }
        public string FailureReason { get; init; } = "";
    }

    private enum TeleportPanelResult
    {
        Waiting,    // 没传送按钮、也没有匹配候选：继续等
        Confirmed,  // 已确认传送或已离开大地图
        RetryPoint  // 未激活/标点/候选无效：需要重新点地图
    }

    private readonly record struct MapMoveState(
        Point2f CenterPoint,
        double XOffset,
        double YOffset,
        double MouseDeltaX,
        double MouseDeltaY,
        double MouseDistance)
    {
        public MapMoveState ScaleMouseDelta(double scale)
        {
            return this with
            {
                MouseDeltaX = MouseDeltaX * scale,
                MouseDeltaY = MouseDeltaY * scale,
                MouseDistance = MouseDistance * scale
            };
        }
    }

    /// <summary>
    /// 创建传送任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="ct">取消令牌</param>
    internal TpTask(GameRuntime runtime, AllConfig config, CancellationToken ct)
    {
        _runtime = runtime;
        _config = config;
        // 构造期快照：实例生命周期在运行环境之内，快照不会过期
        _captureRect = runtime.SystemInfo.ScaleMax1080PCaptureRect;
        _zoomOutMax1080PRatio = runtime.SystemInfo.ZoomOutMax1080PRatio;
        _tpConfig = config.TpConfig;
        _mapMatchingMethod = config.PathingConditionConfig.MapMatchingMethod;
        _blessingOfTheWelkinMoonTask = new BlessingOfTheWelkinMoonTask(runtime);
        this.ct = ct;
        _assets = QuickTeleportAssets.Get(_captureRect.Width, _captureRect.Height);
        _gameLanguage = config.OtherConfig.GameCultureInfoName;
    }

    private RecognitionObject GetQuickTeleportRecognitionObject(string objectName)
    {
        return RecognitionAssets.Get("QuickTeleport", objectName, _runtime.SystemInfo);
    }

    private static RecognitionObject GetQuickTeleportRecognitionObject(string objectName, Region region)
    {
        return RecognitionAssets.Get("QuickTeleport", objectName, region);
    }

    /// <summary>
    /// 传送到七天神像
    /// </summary>
    public async Task TpToStatueOfTheSeven()
    {
        await CheckInBigMapUi();

        string? country = _tpConfig.ReviveStatueOfTheSevenCountry;
        string? area = _tpConfig.ReviveStatueOfTheSevenArea;
        double x = _tpConfig.ReviveStatueOfTheSevenPointX;
        double y = _tpConfig.ReviveStatueOfTheSevenPointY;
        GiTpPosition revivePoint = _tpConfig.ReviveStatueOfTheSeven ?? GetNearestGoddess(x, y);
        if (_tpConfig.IsReviveInNearestStatueOfTheSeven)
        {
            var center = GetBigMapCenterPoint(MapTypes.Teyvat.ToString());
            var giTpPoint = GetNearestGoddess(center.X, center.Y);
            country = giTpPoint.Country;
            area = giTpPoint.Level1Area;
            x = giTpPoint.X;
            y = giTpPoint.Y;
            revivePoint = giTpPoint;
        }

        Logger.LogInformation("将传送至 {country} {area} 七天神像", country, area);
        await Tp(x, y, MapTypes.Teyvat.ToString(), false);
        if (_tpConfig.ShouldMove || _tpConfig.IsReviveInNearestStatueOfTheSeven)
        {
            (x, y) = GetClosestPoint(revivePoint.TranX, revivePoint.TranY, x, y, 5);
            var waypoint = new Waypoint
            {
                X = x,
                Y = y,
                Type = WaypointType.Path.Code,
                MoveMode = MoveModeEnum.Walk.Code
            };
            var waypointForTrack = new WaypointForTrack(waypoint, nameof(MapTypes.Teyvat), _mapMatchingMethod);
            await new PathExecutor(_runtime, _config, ct).MoveTo(waypointForTrack);
            InputHub.Foreground.SimulateAction(GIActions.Drop);
        }

        await _runtime.Delay((int)(_tpConfig.HpRestoreDuration * 1000), ct);
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="tranX"> 传送后实际到达的点X坐标 </param>
    /// <param name="tranY"> 传送后实际到达的点Y坐标 </param>
    /// <param name="x"> 传送点 X 坐标 </param>
    /// <param name="y"> 传送点 Y 坐标 </param>
    /// <param name="d"> 期望最终离传送点的距离 </param>
    /// <returns>  </returns>
    private static (double X, double Y) GetClosestPoint(double tranX, double tranY, double x, double y, double d)
    {
        double dx = x - tranX;
        double dy = y - tranY;
        double distanceSquared = dx * dx + dy * dy;
        double distance = Math.Sqrt(distanceSquared);
        d = d > 0 ? d : 0;
        if (distance < d)
        {
            return (tranX, tranY);
        }

        double ratio = d / distance;
        double px = (x - dx * ratio);
        double py = (y - dy * ratio);
        return (px, py);
    }

    /// <summary>
    /// 获取离 x,y 最近的七天神像
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <returns></returns>
    private GiTpPosition GetNearestGoddess(double x, double y)
    {
        GiTpPosition? nearestGiTpPosition = null;
        double minDistance = double.MaxValue;
        foreach (var (_, goddessPosition) in MapLazyAssets.Get().GoddessPositions)
        {
            var distance = Math.Sqrt(Math.Pow(goddessPosition.X - x, 2) + Math.Pow(goddessPosition.Y - y, 2));
            if (distance < minDistance)
            {
                minDistance = distance;
                nearestGiTpPosition = goddessPosition;
            }
        }

        // 获取最近的神像位置
        return nearestGiTpPosition ?? throw new InvalidOperationException("没找到最近的七天神像");
    }

    /// <summary>
    ///释放所有按键，并打开大地图界面
    /// </summary>
    /// <param name="retryCount">重试次数</param>
    public async Task OpenBigMapUi(int retryCount = 3, string? mapName = null)
    {
        for (var i = 0; i < retryCount; i++)
        {
            try
            {
                // 打开地图前释放所有按键
                InputHub.ReleaseAll();
                await _runtime.Delay(GetTeleportOperationDelay(20), ct);
                await CheckInBigMapUi(mapName);
                return;
            }
            catch (Exception e) when (IsTaskStopException(e))
            {
                throw;
            }
            catch (Exception)
            {
                if (retryCount > 1)
                {
                    await _blessingOfTheWelkinMoonTask.Start(ct);
                }

                if (i + 1 >= retryCount)
                {
                    throw;
                }
            }
        }
    }

    /// <summary>
    /// 通过大地图传送到指定坐标最近的传送点，然后移动到指定坐标
    /// </summary>
    /// <param name="tpX"></param>
    /// <param name="tpY"></param>
    /// <param name="mapName">独立地图名称</param>
    /// <param name="force">强制以当前的tpX,tpY坐标进行自动传送</param>
    /// <param name="retryZoomLevel">定位失败后，在当前大地图上重新识别的缩放等级</param>
    private async Task<(double, double)> TpOnce(
        double tpX,
        double tpY,
        string mapName,
        bool force,
        double? retryZoomLevel)
    {
        ct.ThrowIfCancellationRequested();
        var target = ResolveTeleportTarget(tpX, tpY, mapName, force);
        var finalZoomLevel = target.FinalClickZoomLevel;
        if (retryZoomLevel is double retryZoom && IsInBigMapUi())
        {
            // 缩放后重新识别地图范围和图标，避免点击前又自动放大回失败的比例。
            await AdjustTeleportZoomLevelTo(retryZoom);
            await _runtime.Delay(BigMapRectRetryIntervalMs, ct);
            finalZoomLevel = retryZoom;
        }
        else
        {
            ClearRememberedAreaSwitchCenterPoint();
            // 1. 确认在地图界面，并在传送入口统一切回地表图层
            await OpenBigMapUi(1, mapName);
            await SwitchToGroundMapLayerIfNeeded();
            LogTeleportTarget(target);
            await SwitchToTeleportTargetMap(target);
        }

        var fallbackCandidate = await LocateAndClickTeleportTarget(target, finalZoomLevel);
        await ClickTpPointAfterMapPointSelected(target, fallbackCandidate);
        await WaitForTeleportCompletion();

        s_lastSuccessfulTeleportMapName = target.MapName;
        return (target.X, target.Y);
    }

    private TeleportTargetContext ResolveTeleportTarget(double tpX, double tpY, string mapName, bool force)
    {
        var nTpPoints = GetNearestNTpPoints(tpX, tpY, mapName, 2);
        var targetTp = nTpPoints[0];
        var nearTp = nTpPoints[1];
        var (x, y, country) = force ? (tpX, tpY, null) : (targetTp.X, targetTp.Y, targetTp.Country);
        var distanceToNear = Math.Sqrt(Math.Pow(targetTp.X - nearTp.X, 2) + Math.Pow(targetTp.Y - nearTp.Y, 2));

        return new TeleportTargetContext
        {
            MapName = mapName,
            Force = force,
            RequestX = tpX,
            RequestY = tpY,
            TargetTp = targetTp,
            NearTp = nearTp,
            X = x,
            Y = y,
            Country = country,
            DistanceToNear = distanceToNear,
            FinalClickZoomLevel = GetTeleportFinalClickZoomLevel(distanceToNear, mapName),
        };
    }

    private static void LogTeleportTarget(TeleportTargetContext target)
    {
        Logger.LogInformation(
            "开始传送：{Target}",
            GetTeleportTargetLogText(target));
    }

    private static string GetTeleportTargetLogText(TeleportTargetContext target)
    {
        var tp = target.TargetTp;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(tp.Country))
        {
            parts.Add(tp.Country);
        }

        parts.AddRange(tp.Areas.Where(area => !string.IsNullOrWhiteSpace(area)));
        var location = parts.Count > 0
            ? string.Join(" / ", parts.Distinct())
            : GetMapDisplayName(target.MapName);
        var pointName = GetTeleportPointDisplayName(tp);
        var text = $"{location} - {pointName}";
        return text;
    }

    private static string GetTeleportPointDisplayName(GiTpPosition tp)
    {
        var typeName = GetTeleportTypeDisplayName(tp.Type);
        var name = tp.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name, typeName, StringComparison.Ordinal))
        {
            return typeName;
        }

        return $"{typeName}「{name}」";
    }

    private static string GetTeleportTypeDisplayName(string? type)
    {
        return type switch
        {
            "TeleportWaypoint" => "传送锚点",
            "Goddess" => "七天神像",
            "OneTimeDomain" => "一次性秘境",
            "BlessDomain" => "祝圣秘境",
            "ForgeryDomain" => "炼武秘境",
            "MasteryDomain" => "精通秘境",
            "TrounceDomain" => "征讨领域",
            "NatlanObsidianTotemPole" => "曜石图腾柱",
            "NodKraiMeetingPoint" => "挪德卡莱集会所",
            "SnezhnayaMeetingPoint" => "至冬聚所",
            "Novokitezhgrad" => "新基捷城",
            "Train" => "列车",
            "TheCatsTail" => "猫尾酒馆",
            "StygianOnslaught" => "幽境危战",
            "SnezhnayaReputation" => "特殊招募计划",
            "FirmamentMnemo" => "空之神殿·摹忆中枢",
            "FDBook" => "揭示之书",
            "Alcor" => "南十字·死兆星",
            "NatlanWq_TKC" => "天蛇船",
            "OfferingNatlanTemple" => "神庙·煅石之轮",
            "Prison" => "梅洛彼得堡",
            "Qunyuge" => "群玉阁",
            "Recluse" => "隐居处",
            "ZapolyarnyPalace" => "至冬宫",
            "Other" => "特殊点位",
            null or "" => "传送点",
            _ => type
        };
    }

    private static string GetMapDisplayName(string mapName)
    {
        return MapTypesExtensions.ParseFromName(mapName).GetDescription();
    }

    private async Task SwitchToTeleportTargetMap(TeleportTargetContext target)
    {
        if (target.MapName == MapTypes.Teyvat.ToString())
        {
            if (!string.IsNullOrWhiteSpace(target.Country) && ShouldForceSwitchFromIndependentMapToTeyvat())
            {
                await SwitchArea(target.Country);
                return;
            }

            await SwitchRecentlyCountryMap(target.X, target.Y, target.Country);
        }
        else
        {
            var areaName = MapTypesExtensions.ParseFromName(target.MapName).GetDescription();
            // 独立地图（远古圣山、层岩等）：上次成功传送已在该图时跳过，避免同图连续传送反复打开区域列表
            if (string.Equals(s_lastSuccessfulTeleportMapName, target.MapName, StringComparison.Ordinal))
            {
                return;
            }

            await SwitchArea(areaName);
        }
    }

    private static bool ShouldForceSwitchFromIndependentMapToTeyvat()
    {
        return !string.IsNullOrEmpty(s_lastSuccessfulTeleportMapName) &&
               !string.Equals(s_lastSuccessfulTeleportMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal);
    }

    private async Task<AbsoluteMapClickCandidate?> LocateAndClickTeleportTarget(TeleportTargetContext target, double finalZoomLevel)
    {
        try
        {
            var view = await PrepareTeleportClickView(target.MapName, target.TargetTp, target.X, target.Y, finalZoomLevel);
            return ClickTeleportTargetMapPoint(target, view);
        }
        catch (TeleportClickAreaException e)
        {
            // 预计位置和图标校正后的位置共用一次补拖机会，不重复执行整套移图流程。
            ct.ThrowIfCancellationRequested();
            (double X, double Y)? icon = null;
            using (var capture = _runtime.CaptureToRectArea())
            {
                if (!Bv.IsInBigMapUi(capture))
                {
                    throw;
                }

                if (!e.Corrected && !target.Force)
                {
                    icon = FindTeleportDragIcon(capture, target.TargetTp, e.X, e.Y);
                }
            }

            var (dx, dy) = GetTeleportClickAreaDrag(e.X, e.Y, _captureRect.Width, _captureRect.Height, _zoomOutMax1080PRatio, icon);
            if (dx == 0 && dy == 0)
            {
                throw;
            }

            ct.ThrowIfCancellationRequested();
            Logger.LogInformation("{Reason:l}，向地图中心补拖一次", e.Message);
            var drag = await MouseMoveMap(dx, dy);
            if (RuntimeHelper.IsDebuggerAttached)
            {
                var (x, y) = icon ?? (e.X, e.Y);
                Logger.LogDebug("按{Source:l} ({X:0.0}, {Y:0.0}) 补拖，发送位移 ({DX}, {DY})",
                    icon.HasValue ? "图标位置" : "定位结果", x, y, drag.SentDeltaX, drag.SentDeltaY);
            }
            await _runtime.Delay(BigMapRectRetryIntervalMs, ct);

            var updated = EvaluateTeleportClickView(target.MapName, target.TargetTp, target.X, target.Y);
            return ClickTeleportTargetMapPoint(target, RequireTeleportClickView(updated));
        }
    }

    private (double X, double Y)? FindTeleportDragIcon(ImageRegion capture, GiTpPosition target, double x, double y)
    {
        var types = GetMapIconTypesForTargetType(target.Type ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        if (types.Count == 0)
        {
            return null;
        }

        // 地图边缘的特征点可能让投影落在屏幕另一侧。唯一的同类图标只用于决定补拖方向，不能据此点击。
        var icons = GetMapIconsInRect(capture, new Rect(0, 0, capture.Width, capture.Height), x, y, double.PositiveInfinity, types);
        return icons is [{ Score: >= TeleportDragIconThreshold } icon] ? (icon.CenterX, icon.CenterY) : null;
    }

    private TeleportClickView RequireTeleportClickView(TeleportClickViewEvaluation evaluation)
    {
        if (evaluation.View is { } view)
        {
            if (IsTeleportPointDisplayZoomLevelReached(view.ZoomLevel, view.MapName))
            {
                return view;
            }

            TrySaveTeleportFailureScreenshot("地图放大不足");
            throw new TeleportLocationException("地图放大不足", view.ZoomLevel);
        }

        if (RuntimeHelper.IsDebuggerAttached)
        {
            Logger.LogDebug(
                "地图推算位置 ({ClickX:0.0}, {ClickY:0.0})，所需半径 {Radius:0.0} 像素，缩放等级 {ZoomLevel:0.00}",
                evaluation.ClickX, evaluation.ClickY, evaluation.RequiredVisibleRadius, evaluation.ZoomLevel);
        }

        TrySaveTeleportFailureScreenshot(evaluation.FailureReason);
        throw new TeleportClickAreaException(evaluation.FailureReason, evaluation.ClickX, evaluation.ClickY, evaluation.ZoomLevel);
    }

    private async Task<TeleportClickView> PrepareTeleportClickView(
        string mapName,
        GiTpPosition? targetTp,
        double targetX,
        double targetY,
        double finalZoomLevel)
    {
        var moveZoomAdjusted = false;
        var stopAtDisplayZoomLevel = false;
        for (var retryCount = 0; retryCount <= TeleportClickableAreaRetryCount; retryCount++)
        {
            var evaluation = EvaluateTeleportClickView(mapName, targetTp, targetX, targetY);
            if (evaluation.View != null)
            {
                var targetFinalZoomLevel = ClampTeleportFinalZoomLevel(finalZoomLevel, mapName);
                if (stopAtDisplayZoomLevel || !ShouldAdjustTeleportFinalZoom(evaluation.View, targetFinalZoomLevel))
                {
                    return evaluation.View;
                }

                if (!IsTeleportClickViewSafeAfterZoom(evaluation.View, targetFinalZoomLevel))
                {
                    await MoveTeleportTargetTowardZoomCenter(evaluation.View);
                    await _runtime.Delay(TeleportClickableAreaRetryDelayMs, ct);
                    continue;
                }

                var adjustedZoomLevel = await AdjustTeleportZoomLevelTo(targetFinalZoomLevel);
                if (!IsZoomCloseEnough(adjustedZoomLevel, targetFinalZoomLevel))
                {
                    if (!IsTeleportPointDisplayZoomLevelReached(adjustedZoomLevel, mapName))
                    {
                        if (RuntimeHelper.IsDebuggerAttached)
                        {
                            Logger.LogDebug(
                                "当前地图缩放等级 {ZoomLevel:0.00}，显示传送点需要 {RequiredZoomLevel:0.00} 或更低",
                                adjustedZoomLevel, GetDisplayTpPointZoomLevel(mapName));
                        }

                        TrySaveTeleportFailureScreenshot("地图放大不足");
                        throw new TpPointNotActivate("地图放大不足，传送点尚未显示");
                    }

                    stopAtDisplayZoomLevel = true;
                }

                continue;
            }

            if (retryCount >= TeleportClickableAreaRetryCount)
            {
                return RequireTeleportClickView(evaluation);
            }

            if (!moveZoomAdjusted)
            {
                moveZoomAdjusted = true;
                if (await AdjustInitialTeleportMoveZoomLevel(mapName, targetX, targetY))
                {
                    continue;
                }
            }

            await MoveMapToTeleportClickArea(targetX, targetY, mapName, evaluation.RequiredVisibleRadius);
            await _runtime.Delay(TeleportClickableAreaRetryDelayMs, ct);
        }

        // 最后一轮仍可能执行了缩放或居中，必须检查操作后的画面。
        return RequireTeleportClickView(EvaluateTeleportClickView(mapName, targetTp, targetX, targetY));
    }

    private TeleportClickViewEvaluation EvaluateTeleportClickView(
        string mapName,
        GiTpPosition? targetTp,
        double targetX,
        double targetY)
    {
        var zoomLevel = GetCurrentBigMapZoomLevel();
        Rect bigMapInAllMapRect;
        try
        {
            bigMapInAllMapRect = GetBigMapRect(mapName);
        }
        catch (RetryException)
        {
            TrySaveTeleportFailureScreenshot("大地图范围识别失败");
            throw new TeleportLocationException("大地图范围识别失败", zoomLevel);
        }

        var (clickX, clickY) = ConvertToGameRegionPosition(mapName, bigMapInAllMapRect, targetX, targetY);
        var nearestNeighborScreenDistance = GetNearestNeighborScreenDistance(
            mapName,
            bigMapInAllMapRect,
            targetTp,
            targetX,
            targetY,
            clickX,
            clickY);
        var searchRadius = GetNearbyMapIconPatternSearchRadius(nearestNeighborScreenDistance);
        var requiredVisibleRadius = GetTeleportClickRequiredVisibleRadius(nearestNeighborScreenDistance, searchRadius);
        if (!bigMapInAllMapRect.Contains(targetX, targetY))
        {
            return new TeleportClickViewEvaluation
            {
                RequiredVisibleRadius = requiredVisibleRadius,
                ZoomLevel = zoomLevel,
                ClickX = clickX,
                ClickY = clickY,
                FailureReason = "目标不在当前地图视野"
            };
        }

        if (!IsGameRegionPointInClickableArea(clickX, clickY, requiredVisibleRadius))
        {
            return new TeleportClickViewEvaluation
            {
                RequiredVisibleRadius = requiredVisibleRadius,
                ZoomLevel = zoomLevel,
                ClickX = clickX,
                ClickY = clickY,
                FailureReason = "目标位于不可点击区域"
            };
        }

        return new TeleportClickViewEvaluation
        {
            View = new TeleportClickView
            {
                MapName = mapName,
                BigMapInAllMapRect = bigMapInAllMapRect,
                TargetX = targetX,
                TargetY = targetY,
                ClickX = clickX,
                ClickY = clickY,
                ZoomLevel = zoomLevel,
                NearestNeighborScreenDistance = nearestNeighborScreenDistance,
                SearchRadius = searchRadius,
                RequiredVisibleRadius = requiredVisibleRadius,
            },
            RequiredVisibleRadius = requiredVisibleRadius,
            ZoomLevel = zoomLevel,
            ClickX = clickX,
            ClickY = clickY,
        };
    }

    private bool ShouldAdjustTeleportFinalZoom(TeleportClickView clickView, double targetZoomLevel)
    {
        if (!_tpConfig.MapZoomEnabled)
        {
            return false;
        }

        if (!IsTeleportPointDisplayZoomLevelReached(clickView.ZoomLevel, clickView.MapName))
        {
            return true;
        }

        if (!IsFinite(clickView.NearestNeighborScreenDistance) || clickView.NearestNeighborScreenDistance <= 0)
        {
            return false;
        }

        var minNeighborScreenDistance = TeleportFinalZoomMinNeighborScreenDistance * _zoomOutMax1080PRatio;
        if (clickView.NearestNeighborScreenDistance >= minNeighborScreenDistance)
        {
            return false;
        }

        if (clickView.ZoomLevel <= targetZoomLevel + _tpConfig.PrecisionThreshold)
        {
            return false;
        }

        return !IsZoomCloseEnough(clickView.ZoomLevel, targetZoomLevel);
    }

    private bool IsTeleportPointDisplayZoomLevelReached(double zoomLevel, string mapName)
    {
        return IsFinite(zoomLevel) &&
               zoomLevel <= GetDisplayTpPointZoomLevel(mapName) + _tpConfig.PrecisionThreshold;
    }

    private bool IsTeleportClickViewSafeAfterZoom(TeleportClickView clickView, double targetZoomLevel)
    {
        var (predictedClickX, predictedClickY) = PredictTeleportClickPositionAfterZoom(clickView, targetZoomLevel);
        var predictedRequiredVisibleRadius = GetTeleportRequiredVisibleRadiusAfterZoom(clickView, targetZoomLevel);
        return IsGameRegionPointInClickableArea(predictedClickX, predictedClickY, predictedRequiredVisibleRadius);
    }

    private (double ClickX, double ClickY) PredictTeleportClickPositionAfterZoom(TeleportClickView clickView, double targetZoomLevel)
    {
        if (!IsFinite(clickView.ZoomLevel) || !IsFinite(targetZoomLevel) || targetZoomLevel <= 0)
        {
            return (clickView.ClickX, clickView.ClickY);
        }

        var scale = clickView.ZoomLevel / targetZoomLevel;
        var centerX = _captureRect.Width / 2d;
        var centerY = _captureRect.Height / 2d;
        return (
            centerX + (clickView.ClickX - centerX) * scale,
            centerY + (clickView.ClickY - centerY) * scale);
    }

    private double GetTeleportRequiredVisibleRadiusAfterZoom(TeleportClickView clickView, double targetZoomLevel)
    {
        if (!IsFinite(clickView.ZoomLevel) ||
            !IsFinite(targetZoomLevel) ||
            targetZoomLevel <= 0 ||
            !IsFinite(clickView.NearestNeighborScreenDistance) ||
            clickView.NearestNeighborScreenDistance <= 0)
        {
            return clickView.RequiredVisibleRadius;
        }

        var scale = clickView.ZoomLevel / targetZoomLevel;
        var predictedNeighborScreenDistance = clickView.NearestNeighborScreenDistance * scale;
        var predictedSearchRadius = GetNearbyMapIconPatternSearchRadius(predictedNeighborScreenDistance);
        return GetTeleportClickRequiredVisibleRadius(predictedNeighborScreenDistance, predictedSearchRadius);
    }

    private async Task MoveTeleportTargetTowardZoomCenter(TeleportClickView clickView)
    {
        var centerX = _captureRect.Width / 2d;
        var centerY = _captureRect.Height / 2d;
        var moveMouseX = (int)Math.Round(centerX - clickView.ClickX);
        var moveMouseY = (int)Math.Round(centerY - clickView.ClickY);
        if (Math.Abs(moveMouseX) < 3 && Math.Abs(moveMouseY) < 3)
        {
            return;
        }

        await MouseMoveMap(
            GetDisplayScaleAdjustedMouseDelta(moveMouseX),
            GetDisplayScaleAdjustedMouseDelta(moveMouseY));
    }

    private async Task<bool> AdjustInitialTeleportMoveZoomLevel(string mapName, double targetX, double targetY)
    {
        if (!_tpConfig.MapZoomEnabled)
        {
            return false;
        }

        var currentZoomLevel = GetCurrentBigMapZoomLevel();
        MapMoveState moveState;
        if (TryGetRememberedAreaSwitchCenterPoint(mapName, out var rememberedCenterPoint))
        {
            moveState = GetMoveMapState(rememberedCenterPoint, targetX, targetY, currentZoomLevel);
        }
        else if (!TryGetRecognizedMoveMapState(
                     mapName,
                     targetX,
                     targetY,
                     currentZoomLevel,
                     out moveState))
        {
            return false;
        }

        var targetZoomLevel = GetInitialTeleportMoveZoomLevel(currentZoomLevel, moveState.MouseDistance);
        if (IsZoomCloseEnough(currentZoomLevel, targetZoomLevel))
        {
            return false;
        }

        await AdjustMapZoomLevel(currentZoomLevel, targetZoomLevel);
        return true;
    }

    private double GetInitialTeleportMoveZoomLevel(double currentZoomLevel, double moveMouseDistance)
    {
        if (!IsFinite(moveMouseDistance) || moveMouseDistance <= _tpConfig.MapZoomOutDistance)
        {
            return currentZoomLevel;
        }

        var targetZoomLevel = currentZoomLevel * moveMouseDistance / _tpConfig.MapZoomOutDistance;
        return ClampTeleportZoomLevel(targetZoomLevel);
    }

    private async Task<double> AdjustTeleportZoomLevelTo(double targetZoomLevel)
    {
        var currentZoomLevel = GetCurrentBigMapZoomLevel();
        if (!_tpConfig.MapZoomEnabled)
        {
            return currentZoomLevel;
        }

        await AdjustMapZoomLevel(currentZoomLevel, targetZoomLevel);
        return GetCurrentBigMapZoomLevel();
    }

    private AbsoluteMapClickCandidate? ClickTeleportTargetMapPoint(
        TeleportTargetContext target,
        TeleportClickView clickView)
    {

        using var clickCapture = _runtime.CaptureToRectArea();
        if (TryGetAbsoluteTeleportClickPosition(
                clickCapture,
                target,
                clickView,
                out var clickX,
                out var clickY,
                out var failureReason,
                out var failure))
        {
            clickCapture.ClickTo(clickX, clickY);
            return null;
        }

        // 校正点与邻近传送点的距离不足以安全区分时，先尝试未经校正的原始点。
        // 若面板未出现，调用方会在不移动地图的前提下回退到本次已算出的候选校正点。
        if (failure == AbsoluteMapClickFailure.NeighborSafetyDistance)
        {
            clickCapture.ClickTo(clickView.ClickX, clickView.ClickY);
            return new AbsoluteMapClickCandidate(clickX, clickY);
        }

        TrySaveTeleportFailureScreenshot(failureReason, clickCapture);
        if (failure == AbsoluteMapClickFailure.OutsideClickableArea)
        {
            throw new TeleportClickAreaException(failureReason, clickX, clickY, clickView.ZoomLevel, corrected: true);
        }

        if (failure == AbsoluteMapClickFailure.InsufficientPrecision)
        {
            throw new TeleportLocationException(failureReason, clickView.ZoomLevel);
        }

        throw new TpPointNotActivate(failureReason);
    }

    private void TrySaveTeleportFailureScreenshot(string reason, ImageRegion? capture = null)
    {
        if (!RuntimeHelper.IsDebuggerAttached)
        {
            return;
        }

        try
        {
            // 优先保存识别时的原图，其他异常在关闭地图或重试前截取当前画面。
            using var current = capture == null ? _runtime.CaptureToRectArea() : null;
            var frame = capture ?? current!;
            var directory = Global.Absolute(@"log\teleport");
            Directory.CreateDirectory(directory);
            // 异常消息可能包含路径、换行或很长的错误详情。
            var invalidChars = Path.GetInvalidFileNameChars();
            var label = new string(reason.Take(48).Select(c => invalidChars.Contains(c) ? '_' : c).ToArray());
            var path = Path.Combine(directory, $"match_{DateTime.Now:yyyyMMdd_HHmmss_fffffff}_{label}.png");
            if (!Cv2.ImEncode(".png", frame.SrcMat, out var imageBytes))
            {
                Logger.LogDebug("传送截图编码失败");
                return;
            }

            File.WriteAllBytes(path, imageBytes);
            Logger.LogInformation("传送失败截图已保存到 {Path:l}", path);
        }
        catch (Exception e)
        {
            Logger.LogDebug(e, "未能保存传送截图");
        }
    }

    private double GetTeleportFinalClickZoomLevel(double nearestTpDistance, string mapName)
    {
        var targetZoomLevel = Math.Max(nearestTpDistance / TeleportFinalZoomDistanceFactor, MinTeleportZoomLevel);
        return ClampTeleportFinalZoomLevel(targetZoomLevel, mapName);
    }

    private double GetTeleportTravelZoomLevel()
    {
        return GetTeleportMaxZoomLevel();
    }

    private static double GetTeleportMaxZoomLevel()
    {
        return TeleportMaxZoomLevel;
    }

    private double ClampTeleportZoomLevel(double zoomLevel)
    {
        return Math.Clamp(zoomLevel, MinTeleportZoomLevel, GetTeleportMaxZoomLevel());
    }

    private static double ClampTeleportFinalZoomLevel(double zoomLevel, string mapName)
    {
        return Math.Clamp(zoomLevel, MinTeleportZoomLevel, GetDisplayTpPointZoomLevel(mapName));
    }

    internal static double GetTeleportRetryZoomLevel(double currentZoom, double? previousFailedZoom, string mapName)
    {
        // 等级越大视野越宽。优先缩小地图获取更多特征，但要保证传送点仍然显示。
        var maxZoom = GetDisplayTpPointZoomLevel(mapName);
        const double step = MapPositionRecognitionRecoveryZoomStep;
        if (currentZoom + step / 2 <= maxZoom &&
            (previousFailedZoom == null || currentZoom >= previousFailedZoom.Value))
        {
            return Math.Min(currentZoom + step, maxZoom);
        }

        // 缩小空间不足时，从已尝试的最低等级继续放大，避免回到上次失败的比例。
        var start = Math.Min(currentZoom, previousFailedZoom ?? currentZoom);
        return ClampTeleportFinalZoomLevel(start - step, mapName);
    }

    private double GetCurrentBigMapZoomLevel()
    {
        using var capture = _runtime.CaptureToRectArea();
        return GetBigMapZoomLevel(capture);
    }

    private async Task ClickTpPointAfterMapPointSelected(
        TeleportTargetContext target,
        AbsoluteMapClickCandidate? fallbackCandidate)
    {
        // 点完地图后等右侧面板：传送按钮、候选列表，或未激活点/标点详情。
        if (await WaitForTeleportPanelAndConfirm(target.TargetTp))
        {
            return;
        }

        if (fallbackCandidate is { } candidate)
        {
            // 原始点和候选点不同，允许回退一次；不再重新计算并重复点击同一点。
            ClickAbsoluteMapCandidate(candidate);
            if (await WaitForTeleportPanelAndConfirm(target.TargetTp))
            {
                return;
            }

        }

        // 面板始终未出现：点空，或点到未激活点/标点且未弹出可交互面板。
        throw new TeleportPanelNotOpenedException("点击传送点后未出现交互面板，可能是传送点未激活");
    }

    private async Task<bool> WaitForTeleportPanelAndConfirm(GiTpPosition? targetTp)
    {
        var configuredDelay = _config.QuickTeleportConfig.WaitTeleportPanelDelay;
        var configuredWait = Math.Clamp(configuredDelay <= 0 ? 50 : configuredDelay, 50, 300);
        var maxAttemptCount = (int)Math.Ceiling(Math.Max(900, configuredWait * 18) / 80d);

        // 地图点选后，先给右侧传送面板一点弹出时间，再开始检查传送按钮 / 候选列表。
        var initialDelayMs = Math.Max(200, Math.Clamp(configuredDelay, 0, 500));
        if (initialDelayMs > 0)
        {
            await _runtime.Delay(initialDelayMs, ct);
        }

        for (var attempt = 0; attempt < maxAttemptCount; attempt++)
        {
            using var teleportCapture = _runtime.CaptureToRectArea();
            var result = await HandleTeleportPanel(teleportCapture, targetTp);
            switch (result)
            {
                case TeleportPanelResult.Confirmed:
                    return true;
                case TeleportPanelResult.RetryPoint:
                    // 点到未激活点/标点，或候选点击未生效，交给调用方换点。
                    return false;
                case TeleportPanelResult.Waiting:
                    // 本帧既没有传送按钮也没有有效候选，继续轮询。
                    break;
            }

            if (attempt + 1 < maxAttemptCount)
            {
                await _runtime.Delay(80, ct);
            }
        }

        return false;
    }

    private void ClickAbsoluteMapCandidate(AbsoluteMapClickCandidate candidate)
    {
        using var clickCapture = _runtime.CaptureToRectArea();
        clickCapture.ClickTo(candidate.ClickX, candidate.ClickY);
    }

    private double GetNearestNeighborScreenDistance(
        string mapName,
        Rect bigMapInAllMapRect,
        GiTpPosition? targetTp,
        double targetX,
        double targetY,
        double targetClickX,
        double targetClickY)
    {
        if (targetTp == null || !MapLazyAssets.Get().ScenesDic.TryGetValue(mapName, out var scene))
        {
            return double.NaN;
        }

        var nearestNeighbor = scene.Points
            .Where(tp => !string.Equals(tp.Id, targetTp.Id, StringComparison.Ordinal))
            .OrderBy(tp => Math.Pow(tp.X - targetX, 2) + Math.Pow(tp.Y - targetY, 2))
            .FirstOrDefault();
        if (nearestNeighbor == null)
        {
            return double.NaN;
        }

        var (nearClickX, nearClickY) = ConvertToGameRegionPosition(mapName, bigMapInAllMapRect, nearestNeighbor.X, nearestNeighbor.Y);
        return GetDistance(targetClickX, targetClickY, nearClickX, nearClickY);
    }

    /// <summary>
    ///     检查传送是否完成，未完成则等待
    /// </summary>
    private async Task WaitForTeleportCompletion()
    {
        var observedLoadingState = false;
        var consecutiveNonUiChecks = 0;
        var consecutiveMainUiChecks = 0;
        var blessingCheckCountdown = 10;
        for (var attempt = 0; attempt < 600; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            var capture = _runtime.CaptureToRectArea();
            using var ownedCapture = capture;
            var isInMainUi = Bv.IsInMainUi(capture);

            if (isInMainUi)
            {
                consecutiveNonUiChecks = 0;
                if (observedLoadingState &&
                    attempt >= 10 &&
                    ++consecutiveMainUiChecks >= 1)
                {
                    Logger.LogInformation("传送完成");
                    return;
                }
            }
            else
            {
                consecutiveMainUiChecks = 0;
                if (!observedLoadingState)
                {
                    var isInBigMapUi = Bv.IsInBigMapUi(capture);

                    // 地图关闭后出现的黑屏、白屏或加载界面均不属于大地图和主界面。
                    // 必须先观察到这个中间态，避免把传送尚未开始时短暂出现的主界面误判为完成。
                    consecutiveNonUiChecks = isInBigMapUi ? 0 : consecutiveNonUiChecks + 1;
                    observedLoadingState = consecutiveNonUiChecks >= 1;
                }
            }
            if (attempt + 1 >= 600)
            {
                break;
            }

            await _runtime.Delay(100, ct);
            if (blessingCheckCountdown > 0)
            {
                blessingCheckCountdown--;
            }

            // 打开大地图期间推送的月卡会在传送之后直接显示，导致检测不到传送完成。
            if (observedLoadingState && !isInMainUi && blessingCheckCountdown == 0)
            {
                await _blessingOfTheWelkinMoonTask.Start(ct);
                ct.ThrowIfCancellationRequested();
                blessingCheckCountdown = 10;
            }
        }

        TrySaveTeleportFailureScreenshot("等待传送完成超时");
        Logger.LogWarning("等待传送完成超时");
    }

    private bool IsGameRegionPointInClickableArea(double clickX, double clickY, double requiredVisibleRadius = 0)
    {
        return IsInMapContentArea(clickX, clickY, _captureRect.Width, _captureRect.Height, _zoomOutMax1080PRatio, requiredVisibleRadius);
    }

    internal static bool IsInMapContentArea(double x, double y, int width, int height, double scale, double radius = 0)
    {
        // 屏蔽左上角 UI 遮挡区域；如果需要识别周围图标，则把目标点周围的可见半径也让出来。
        radius = Math.Max(0, radius);
        var margin = MapClickSafeMargin * scale + radius;
        return x >= margin && x <= width - margin && y >= margin && y <= height - margin &&
               (x >= MapUiForbiddenAreaWidth * scale + radius || y >= MapUiForbiddenAreaHeight * scale + radius);
    }

    internal static (int X, int Y) GetTeleportClickAreaDrag(
        double x, double y, int width, int height, double scale, (double X, double Y)? icon = null)
    {
        (x, y) = icon ?? (x, y);
        if (!IsFinite(x) || !IsFinite(y) || x < 0 || y < 0 || x >= width || y >= height || !IsFinite(scale) || scale <= 0)
        {
            return default;
        }

        // 直接向画面中心拖。MouseMoveMap 会按游戏分辨率缩放，截图坐标无需再除以 Windows DPI。
        var dx = (int)Math.Round((width / 2d - x) / scale);
        var dy = (int)Math.Round((height / 2d - y) / scale);
        return Math.Abs(dx) < MapClickSafeMargin && Math.Abs(dy) < MapClickSafeMargin ? default : (dx, dy);
    }

    private static double GetTeleportClickRequiredVisibleRadius(double nearestNeighborScreenDistance, double searchRadius)
    {
        if (!IsFinite(nearestNeighborScreenDistance) || nearestNeighborScreenDistance <= 0)
        {
            return 0;
        }

        return Math.Max(0, searchRadius);
    }

    private bool TryGetClickableTargetPosition(
        string mapName,
        double x,
        double y,
        double requiredVisibleRadius,
        out Rect bigMapInAllMapRect,
        out double clickX,
        out double clickY,
        bool marker = false)
    {
        bigMapInAllMapRect = default;
        clickX = 0;
        clickY = 0;

        try
        {
            bigMapInAllMapRect = GetBigMapRect(mapName);
            if (!bigMapInAllMapRect.Contains(x, y))
            {
                return false;
            }

            (clickX, clickY) = ConvertToGameRegionPosition(mapName, bigMapInAllMapRect, x, y);
            if (marker)
                return MarkerPlacement.CanSearch(new Point((int)Math.Round(clickX), (int)Math.Round(clickY)),
                    _captureRect.Width, _captureRect.Height);
            if (!IsGameRegionPointInClickableArea(clickX, clickY, requiredVisibleRadius))
            {
                return false;
            }

            return true;
        }
        catch (Exception e) when (!IsTaskStopException(e))
        {
            return false;
        }
    }

    /// <summary>
    /// 转换传送点坐标到窗体内需要点击的坐标
    /// </summary>
    /// <param name="mapName"></param>
    /// <param name="bigMapInAllMapRect">大地图在整个游戏地图中的矩形位置（原神坐标系）</param>
    /// <param name="x">传送点x坐标（原神坐标系）</param>
    /// <param name="y">传送点y坐标（原神坐标系）</param>
    /// <returns></returns>
    private (double clickX, double clickY) ConvertToGameRegionPosition(string mapName, Rect bigMapInAllMapRect, double x, double y)
    {
        var map = MapManager.GetMap(mapName, _mapMatchingMethod);
        var (picX, picY) = map.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f((float)x, (float)y));
        var picRect = map.ConvertGenshinMapCoordinatesToImageCoordinates(bigMapInAllMapRect);
        var clickX = (picX - picRect.X) / picRect.Width * _captureRect.Width;
        var clickY = (picY - picRect.Y) / picRect.Height * _captureRect.Height;
        return (clickX, clickY);
    }

    public async Task CheckInBigMapUi(string? mapName = null)
    {
        // 尝试打开地图失败后，先回到主界面后再次尝试打开地图
        if (!await TryToOpenBigMapUi(mapName))
        {
            await new ReturnMainUiTask(_runtime).Start(ct);
            await _runtime.Delay(500, ct);
            if (!await TryToOpenBigMapUi(mapName))
            {
                throw new RetryException("打开大地图失败，请检查按键绑定中「打开地图」按键设置是否和原神游戏中一致！");
            }
        }
    }

    /// <summary>
    /// 尝试打开地图界面
    /// </summary>
    private async Task<bool> TryToOpenBigMapUi(string? mapName)
    {
        if (IsInBigMapUi())
        {
            return true;
        }

        InputHub.Foreground.SimulateAction(GIActions.OpenMap);
        await _runtime.Delay(100, ct);
        var opened = await WaitForBigMapUiAppear(
            string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal) ? 100 : 63);
        return opened;
    }

    private bool IsInBigMapUi()
    {
        using var capture = _runtime.CaptureToRectArea();
        return Bv.IsInBigMapUi(capture);
    }

    private async Task<bool> WaitForBigMapUiAppear(int maxAttemptCount)
    {
        for (var attempt = 0; attempt < maxAttemptCount; attempt++)
        {
            if (IsInBigMapUi())
            {
                return true;
            }

            if (attempt + 1 < maxAttemptCount)
            {
                await _runtime.Delay(80, ct);
            }
        }

        return false;
    }


    public async Task<(double, double)> Tp(double tpX, double tpY, string mapName = "Teyvat", bool force = false)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TeleportTimeoutMs);
        try
        {
            return await new TpTask(_runtime, _config, timeoutCts.Token).TpWithRetries(tpX, tpY, mapName, force);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            TrySaveTeleportFailureScreenshot("单次传送超时");
            throw new TimeoutException($"单次传送超过 {TeleportTimeoutMs / 1000} 秒", e);
        }
    }

    private async Task<(double, double)> TpWithRetries(double tpX, double tpY, string mapName, bool force)
    {
        const int maxAttempts = 3;
        double? retryZoomLevel = null;
        double? previousFailedZoom = null;
        for (var i = 0; i < maxAttempts; i++)
        {
            try
            {
                return await TpOnce(tpX, tpY, mapName, force, retryZoomLevel);
            }
            catch (TeleportLocationException e)
            {
                if (i + 1 >= maxAttempts)
                {
                    throw;
                }

                retryZoomLevel = _tpConfig.MapZoomEnabled
                    ? GetTeleportRetryZoomLevel(e.ZoomLevel, previousFailedZoom, mapName)
                    : e.ZoomLevel;
                previousFailedZoom = e.ZoomLevel;
                Logger.LogWarning("{Reason:l}，{Action:l}", e.Message, _tpConfig.MapZoomEnabled ? "调整缩放后重试" : "重新定位");
                continue;
            }
            catch (TeleportPanelNotOpenedException)
            {
                // 同一视野内点击后未出现面板，重试只会重复点击同一位置。
                TrySaveTeleportFailureScreenshot("传送面板未打开");

                // 抛出异常按下 ESC 退出大地图，避免影响后续路径追踪任务
                InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                await _runtime.Delay(300, ct);
                
                throw;
            }
            catch (TpPointNotActivate e)
            {
                // 未激活点位的详情面板会遮挡后续地图操作，重试前先关闭。
                // 最后一次失败也需要执行清理，避免影响脚本组中的下一个任务。
                InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                await _runtime.Delay(300, ct);
                // throw; // 不抛出异常，继续重试
                Logger.LogWarning("{Reason:l}{Retry:l}", e.Message, i + 1 < maxAttempts ? "，准备重试" : "");
            }
            catch (Exception e) when (IsTaskStopException(e))
            {
                throw;
            }
            catch (Exception e)
            {
                if (RuntimeHelper.IsDebuggerAttached)
                {
                    var reason = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
                    TrySaveTeleportFailureScreenshot($"第{i + 1}次_{reason}");
                }

                Logger.LogDebug(e, e.Message);
                Logger.LogWarning("第 {Attempt} 次传送失败，{Reason:l}", i + 1, e.Message);
                await _runtime.Delay(300, ct);
            }

            retryZoomLevel = null;
            previousFailedZoom = null;
        }

        throw new InvalidOperationException("传送失败");
    }

    /// <summary>
    /// 移动地图到指定传送点位置
    /// 可能会移动不对，所以可以重试此方法
    /// </summary>
    /// <param name="x">目标x坐标</param>
    /// <param name="y">目标y坐标</param>
    /// <param name="mapName">地图名称</param>
    /// <param name="finalZoomLevel">到达目标点的最小缩放等级，只在 MapZoomEnabled 为 True 生效</param>
    public async Task MoveMapTo(double x, double y, string mapName, double finalZoomLevel = 2)
    {
        await MoveMapToCore(x, y, mapName, finalZoomLevel, true, 0);
    }

    // 标记导航需要整圈搜索区域安全，拖图后不能按普通传送的可见范围提前结束。
    internal Task MoveMapToMarker(double x, double y, string mapName, double finalZoomLevel) =>
        MoveMapToCore(x, y, mapName, finalZoomLevel, true, 0, marker: true);

    /// <summary>
    /// 点击大地图上的指定坐标。
    /// </summary>
    /// <remarks>
    /// 先将目标移动到可点击安全区域，
    /// 再将原神地图坐标转换为游戏截图区域坐标并点击。
    /// </remarks>
    /// <param name="x">目标 x 坐标。</param>
    /// <param name="y">目标 y 坐标。</param>
    /// <param name="mapName">大地图名称。</param>
    public async Task ClickMapPoint(double x, double y, string mapName)
    {
        await MoveMapTo(x, y, mapName);
        if (!TryGetClickableTargetPosition(mapName, x, y, 0, out _, out var clickX, out var clickY))
        {
            throw new Exception($"目标点未移动到可点击区域：map={mapName}, target=({x:0.##},{y:0.##})");
        }

        using var clickCapture = _runtime.CaptureToRectArea();
        clickCapture.ClickTo(clickX, clickY);
    }

    private async Task MoveMapToTeleportClickArea(double x, double y, string mapName, double requiredVisibleRadius)
    {
        try
        {
            await MoveMapToCore(x, y, mapName, MinTeleportZoomLevel, false, requiredVisibleRadius);
        }
        catch (MapPositionNotRecognizedException e)
        {
            TrySaveTeleportFailureScreenshot(e.Message);
            throw new TeleportLocationException(e.Message, GetCurrentBigMapZoomLevel());
        }
    }

    private async Task MoveMapToCore(
        double x,
        double y,
        string mapName,
        double finalZoomLevel,
        bool allowZoom,
        double requiredVisibleRadius,
        bool marker = false)
    {
        // 参数初始化
        double minZoomLevel = ClampTeleportZoomLevel(finalZoomLevel);
        double maxZoomLevel = GetTeleportTravelZoomLevel();
        double currentZoomLevel = GetCurrentBigMapZoomLevel();
        int exceptionTimes = 0;
        var initialMoveState = await GetInitialMoveMapState(x, y, mapName, currentZoomLevel);
        var moveState = initialMoveState.MoveState;
        currentZoomLevel = initialMoveState.ZoomLevel;
        // 缩小地图到恰当的缩放
        if (allowZoom && _tpConfig.MapZoomEnabled)
        {
            if (moveState.MouseDistance > _tpConfig.MapZoomOutDistance)
            {
                double targetZoomLevel = currentZoomLevel * moveState.MouseDistance / _tpConfig.MapZoomOutDistance;
                targetZoomLevel = Math.Min(targetZoomLevel, maxZoomLevel);
                await AdjustMapZoomLevel(currentZoomLevel, targetZoomLevel);
                double nextZoomLevel = GetCurrentBigMapZoomLevel();
                moveState = moveState.ScaleMouseDelta(currentZoomLevel / nextZoomLevel);
                currentZoomLevel = nextZoomLevel;
            }
        }

        // 开始移动并放大地图
        for (var iteration = 0; iteration < _tpConfig.MaxIterations; iteration++)
        {
            var targetClickable = TryGetClickableTargetPosition(mapName, x, y, requiredVisibleRadius, out var targetBigMapRect, out _, out _, marker);
            if (targetClickable)
            {
                if (allowZoom && _tpConfig.MapZoomEnabled && currentZoomLevel > minZoomLevel + _tpConfig.PrecisionThreshold)
                {
                    await AdjustMapZoomLevel(currentZoomLevel, minZoomLevel);
                    currentZoomLevel = GetCurrentBigMapZoomLevel();
                    if (TryGetRecognizedMoveMapState(mapName, x, y, currentZoomLevel, out var recognizedState))
                    {
                        moveState = recognizedState;
                        exceptionTimes = 0;
                    }

                    if (!TryGetClickableTargetPosition(mapName, x, y, requiredVisibleRadius, out _, out _, out _, marker))
                    {
                        continue;
                    }
                }

                break;
            }

            if (allowZoom && _tpConfig.MapZoomEnabled)
            {
                if (moveState.MouseDistance < _tpConfig.MapZoomInDistance)
                {
                    double targetZoomLevel = currentZoomLevel * moveState.MouseDistance / _tpConfig.MapZoomInDistance;
                    targetZoomLevel = Math.Max(targetZoomLevel, minZoomLevel);
                    if (currentZoomLevel > minZoomLevel + _tpConfig.PrecisionThreshold)
                    {
                        await AdjustMapZoomLevel(currentZoomLevel, targetZoomLevel);
                        double nextZoomLevel = GetCurrentBigMapZoomLevel();
                        moveState = moveState.ScaleMouseDelta(currentZoomLevel / nextZoomLevel);
                        currentZoomLevel = nextZoomLevel;
                    }
                }
            }

            // 非常接近目标点，不再进一步调整
            if (moveState.MouseDistance < _tpConfig.Tolerance)
            {
                if (!marker && requiredVisibleRadius <= 0 ||
                    !TryGetMoveStateForTargetScreenPosition(
                        mapName,
                        targetBigMapRect,
                        x,
                        y,
                        _captureRect.Width / 2d,
                        _captureRect.Height / 2d,
                        currentZoomLevel,
                        out moveState) ||
                    moveState.MouseDistance < 3)
                {
                    break;
                }
            }

            int moveMouseX = (int)Math.Round(moveState.MouseDeltaX) * Math.Sign(moveState.XOffset);
            int moveMouseY = (int)Math.Round(moveState.MouseDeltaY) * Math.Sign(moveState.YOffset);
            // DpiScale 是 Windows 显示缩放倍率，实际拖动和预测必须使用同一口径。
            int effectiveMoveMouseX = GetDisplayScaleAdjustedMouseDelta(moveMouseX);
            int effectiveMoveMouseY = GetDisplayScaleAdjustedMouseDelta(moveMouseY);

            var mouseMoveResult = await MouseMoveMap(effectiveMoveMouseX, effectiveMoveMouseY);
            await _runtime.Delay(30, ct);

            // 推算理论上的移动后坐标 (惯性预测)
            Point2f predictedPoint = moveState.CenterPoint + new Point2f(
                (float)(mouseMoveResult.SentDeltaX * currentZoomLevel / _tpConfig.MapScaleFactor),
                (float)(mouseMoveResult.SentDeltaY * currentZoomLevel / _tpConfig.MapScaleFactor));

            try
            {
                var newCenterPoint = GetPositionFromBigMap(mapName, predictedPoint); // 随循环更新的地图中心

                // 计算识别坐标与预测坐标的偏差
                double jumpDistance = Math.Sqrt(Math.Pow(newCenterPoint.X - predictedPoint.X, 2) + Math.Pow(newCenterPoint.Y - predictedPoint.Y, 2));
                double expectedMoveLen = Math.Sqrt(mouseMoveResult.SentDeltaX * mouseMoveResult.SentDeltaX + mouseMoveResult.SentDeltaY * mouseMoveResult.SentDeltaY) * currentZoomLevel / _tpConfig.MapScaleFactor;
                double predictedDeltaX = predictedPoint.X - moveState.CenterPoint.X;
                double predictedDeltaY = predictedPoint.Y - moveState.CenterPoint.Y;
                double actualDeltaX = newCenterPoint.X - moveState.CenterPoint.X;
                double actualDeltaY = newCenterPoint.Y - moveState.CenterPoint.Y;
                double actualMoveLen = Math.Sqrt(actualDeltaX * actualDeltaX + actualDeltaY * actualDeltaY);
                double moveRatio = expectedMoveLen > 0 ? actualMoveLen / expectedMoveLen : 0;
                double moveDirectionCos = GetMoveDirectionCos(predictedDeltaX, predictedDeltaY, actualDeltaX, actualDeltaY);
                // 如果识别结果和本次拖动的距离/方向明显不一致，则判定为低特征区域误识别，进入盲走推算。
                if (IsMapMoveRecognitionAnomaly(expectedMoveLen, actualMoveLen, moveRatio, moveDirectionCos, jumpDistance))
                {
                    throw new MapPositionNotRecognizedException("中心点识别坐标异常跳跃");
                }

                moveState = GetMoveMapState(newCenterPoint, x, y, currentZoomLevel);
                exceptionTimes = 0;
            }
            catch (MapPositionNotRecognizedException)
            {
                exceptionTimes++;
                if (exceptionTimes > 5)
                {
                    throw new MapPositionNotRecognizedException("多次识别地图中心失败");
                }

                moveState = GetMoveMapState(predictedPoint, x, y, currentZoomLevel);
            }
        }
    }

    private MapMoveState GetMoveMapState(
        Point2f mapCenterPoint,
        double x,
        double y,
        double currentZoomLevel)
    {
        var xOffset = x - mapCenterPoint.X;
        var yOffset = y - mapCenterPoint.Y;
        double totalMoveMouseX = _tpConfig.MapScaleFactor * Math.Abs(xOffset) / currentZoomLevel;
        double totalMoveMouseY = _tpConfig.MapScaleFactor * Math.Abs(yOffset) / currentZoomLevel;
        double mouseDistance = Math.Sqrt(totalMoveMouseX * totalMoveMouseX + totalMoveMouseY * totalMoveMouseY);
        return new MapMoveState(mapCenterPoint, xOffset, yOffset, totalMoveMouseX, totalMoveMouseY, mouseDistance);
    }

    private bool TryGetMoveStateForTargetScreenPosition(
        string mapName,
        Rect bigMapInAllMapRect,
        double targetX,
        double targetY,
        double desiredClickX,
        double desiredClickY,
        double currentZoomLevel,
        out MapMoveState moveState)
    {
        moveState = default;
        if (bigMapInAllMapRect == default || bigMapInAllMapRect.Width <= 0 || bigMapInAllMapRect.Height <= 0)
        {
            return false;
        }

        try
        {
            var map = MapManager.GetMap(mapName, _mapMatchingMethod);
            var (targetPicX, targetPicY) = map.ConvertGenshinMapCoordinatesToImageCoordinates(new Point2f((float)targetX, (float)targetY));
            var picRect = map.ConvertGenshinMapCoordinatesToImageCoordinates(bigMapInAllMapRect);
            if (picRect.Width <= 0 || picRect.Height <= 0)
            {
                return false;
            }

            var desiredPicRectX = targetPicX - desiredClickX / _captureRect.Width * picRect.Width;
            var desiredPicRectY = targetPicY - desiredClickY / _captureRect.Height * picRect.Height;
            var desiredCenterPic = new Point2f(
                (float)(desiredPicRectX + picRect.Width / 2d),
                (float)(desiredPicRectY + picRect.Height / 2d));
            var desiredCenter = map.ConvertImageCoordinatesToGenshinMapCoordinates(desiredCenterPic);
            if (desiredCenter == null)
            {
                return false;
            }

            var currentCenter = new Point2f(
                (float)(bigMapInAllMapRect.X + bigMapInAllMapRect.Width / 2d),
                (float)(bigMapInAllMapRect.Y + bigMapInAllMapRect.Height / 2d));
            moveState = GetMoveMapState(currentCenter, desiredCenter.Value.X, desiredCenter.Value.Y, currentZoomLevel);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryGetRecognizedMoveMapState(
        string mapName,
        double x,
        double y,
        double currentZoomLevel,
        out MapMoveState moveState)
    {
        try
        {
            var mapCenterPoint = GetPositionFromBigMap(mapName);
            moveState = GetMoveMapState(mapCenterPoint, x, y, currentZoomLevel);
            return true;
        }
        catch (MapPositionNotRecognizedException)
        {
            moveState = default;
            return false;
        }
    }

    private async Task<(MapMoveState MoveState, double ZoomLevel)> GetInitialMoveMapState(
        double x,
        double y,
        string mapName,
        double currentZoomLevel)
    {
        if (TryConsumeLastAreaSwitchCenterPoint(mapName, out var switchedCenterPoint))
        {
            return (GetMoveMapState(switchedCenterPoint, x, y, currentZoomLevel), currentZoomLevel);
        }

        if (TryGetRecognizedMoveMapState(mapName, x, y, currentZoomLevel, out var moveState))
        {
            return (moveState, currentZoomLevel);
        }

        var recoveredState = await TryRecoverMoveMapStateByZoom(mapName, x, y, currentZoomLevel);
        if (recoveredState.Success)
        {
            return (recoveredState.MoveState, recoveredState.ZoomLevel);
        }

        var jumpedCenterPoint = await ForceJumpToTargetArea(x, y, mapName);
        if (jumpedCenterPoint != null)
        {
            return (GetMoveMapState(jumpedCenterPoint.Value, x, y, recoveredState.ZoomLevel), recoveredState.ZoomLevel);
        }

        if (TryGetRecognizedMoveMapState(mapName, x, y, recoveredState.ZoomLevel, out moveState))
        {
            return (moveState, recoveredState.ZoomLevel);
        }

        recoveredState = await TryRecoverMoveMapStateByZoom(mapName, x, y, recoveredState.ZoomLevel);
        if (recoveredState.Success)
        {
            return (recoveredState.MoveState, recoveredState.ZoomLevel);
        }

        throw new MapPositionNotRecognizedException("切换区域后仍无法定位地图中心");
    }

    private async Task<(bool Success, MapMoveState MoveState, double ZoomLevel)> TryRecoverMoveMapStateByZoom(
        string mapName,
        double x,
        double y,
        double currentZoomLevel)
    {
        if (!_tpConfig.MapZoomEnabled)
        {
            return (false, default, currentZoomLevel);
        }

        var targetZoomLevel = GetMapPositionRecognitionRecoveryZoomLevel(currentZoomLevel, mapName);
        if (IsZoomCloseEnough(currentZoomLevel, targetZoomLevel))
        {
            return (false, default, currentZoomLevel);
        }

        await AdjustMapZoomLevel(currentZoomLevel, targetZoomLevel);
        var nextZoomLevel = GetCurrentBigMapZoomLevel();
        return TryGetRecognizedMoveMapState(mapName, x, y, nextZoomLevel, out var moveState)
            ? (true, moveState, nextZoomLevel)
            : (false, default, nextZoomLevel);
    }

    private double GetMapPositionRecognitionRecoveryZoomLevel(double currentZoomLevel, string mapName)
    {
        currentZoomLevel = ClampTeleportZoomLevel(currentZoomLevel);
        var displayTpPointZoomLevel = GetDisplayTpPointZoomLevel(mapName);
        if (IsZoomCloseEnough(currentZoomLevel, displayTpPointZoomLevel))
        {
            return currentZoomLevel >= (MinTeleportZoomLevel + TeleportMaxZoomLevel) / 2d
                ? Math.Max(MinTeleportZoomLevel, currentZoomLevel - MapPositionRecognitionRecoveryZoomStep)
                : Math.Min(TeleportMaxZoomLevel, currentZoomLevel + MapPositionRecognitionRecoveryZoomStep);
        }

        if (currentZoomLevel < displayTpPointZoomLevel)
        {
            return Math.Min(displayTpPointZoomLevel, currentZoomLevel + MapPositionRecognitionRecoveryZoomStep);
        }

        return Math.Max(displayTpPointZoomLevel, currentZoomLevel - MapPositionRecognitionRecoveryZoomStep);
    }

    internal static double GetDisplayTpPointZoomLevel(string mapName)
    {
        return string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal)
            ? MoonCanonDisplayTpPointZoomLevel
            : DefaultDisplayTpPointZoomLevel;
    }

    /// <summary>
    /// 点击并移动鼠标
    /// </summary>
    /// <param name="x1">鼠标初始位置x</param>
    /// <param name="y1">鼠标初始位置y</param>
    /// <param name="x2">鼠标移动后位置x</param> 
    /// <param name="y2">鼠标移动后位置y</param>
    public async Task MouseClickAndMove(int x1, int y1, int x2, int y2)
    {
        // GlobalMethod.MoveMouseTo(x1, y1);
        _runtime.GameRegionMove((rect, scale) => (x1 * scale, y1 * scale));
        await _runtime.Delay(GetTeleportOperationDelay(50), ct);
        GlobalMethod.LeftButtonDown();
        await _runtime.Delay(GetTeleportOperationDelay(50), ct);
        // GlobalMethod.MoveMouseTo(x2, y2);
        _runtime.GameRegionMove((rect, scale) => (x2 * scale, y2 * scale));
        await _runtime.Delay(GetTeleportOperationDelay(50), ct);
        GlobalMethod.LeftButtonUp();
        await _runtime.Delay(GetTeleportOperationDelay(50), ct);
        _runtime.GameRegionMove((rect, scale) => (rect.Width / 2d, rect.Height / 2d));
    }

    /// <summary>
    /// 调整地图的缩放等级（整数缩放级别）。
    /// </summary>
    /// <param name="zoomLevel">目标等级：1-6。整数。随着数字变大地图越小，细节越少。</param>
    [Obsolete]
    public async Task AdjustMapZoomLevel(int zoomLevel)
    {
        await AdjustMapZoomLevel(GetCurrentBigMapZoomLevel(), zoomLevel);
    }

    /// <summary>
    /// 将大地图缩放等级设置为指定值
    /// </summary>
    /// <remarks>
    /// 缩放等级说明：
    /// - 数值范围：1.0(最大地图) 到 6.0(最小地图)
    /// - 缩放效果：数值越大，地图显示范围越广，细节越少
    /// - 缩放位置：1.0 对应缩放条最上方，6.0 对应缩放条最下方
    /// - 推荐范围：建议在 2.0 到 5.0 之间调整，过大或过小可能影响操作
    /// </remarks>
    /// <param name="zoomLevel">当前缩放等级：1.0-6.0，浮点数。</param>
    /// <param name="targetZoomLevel">目标缩放等级：1.0-6.0，浮点数。</param>
    public Task AdjustMapZoomLevel(double zoomLevel, double targetZoomLevel) =>
        AdjustMapZoomLevelWithResult(zoomLevel, targetZoomLevel);

    // 保留公开接口。标记导航仅在确实操作了滚轮或滑块后等待地图稳定。
    internal async Task<bool> AdjustMapZoomLevelWithResult(double zoomLevel, double targetZoomLevel)
    {
        targetZoomLevel = ClampBigMapZoomLevel(targetZoomLevel);
        zoomLevel = IsFinite(zoomLevel) ? ClampBigMapZoomLevel(zoomLevel) : GetCurrentBigMapZoomLevel();
        var currentZoomLevel = zoomLevel;
        if (IsZoomCloseEnough(currentZoomLevel, targetZoomLevel))
        {
            return false;
        }

        bool scrolled = false;
        var noProgressTimes = 0;
        while (!IsZoomCloseEnough(currentZoomLevel, targetZoomLevel))
        {
            var diff = targetZoomLevel - currentZoomLevel;
            var desiredZoomDirection = Math.Sign(diff);
            if (desiredZoomDirection == 0)
            {
                break;
            }

            var perNotch = Math.Max(_mapZoomLevelPerWheelNotch, _tpConfig.PrecisionThreshold);
            var notchCount = Math.Clamp((int)Math.Round(Math.Abs(diff) / perNotch), 1, MaxMapZoomWheelBatchNotches);
            var wheelNotches = MapZoomWheelSignForZoomLevelIncrease * desiredZoomDirection * notchCount;
            var beforeZoomLevel = currentZoomLevel;
            currentZoomLevel = await ScrollMapZoomAndMeasure(wheelNotches);
            scrolled = true;
            var actualDelta = currentZoomLevel - beforeZoomLevel;
            UpdateMapZoomWheelCalibration(wheelNotches, actualDelta);

            if (Math.Abs(actualDelta) < _tpConfig.PrecisionThreshold / 2d ||
                Math.Abs(targetZoomLevel - currentZoomLevel) >= Math.Abs(targetZoomLevel - beforeZoomLevel) - _tpConfig.PrecisionThreshold / 2d)
            {
                noProgressTimes++;
                if (noProgressTimes >= 2)
                {
                    break;
                }
            }
            else
            {
                noProgressTimes = 0;
            }
        }
        return scrolled;
    }

    private async Task<double> ScrollMapZoomAndMeasure(int wheelNotches)
    {
        _runtime.GameRegionMove((rect, scale) => (rect.Width / 2d, rect.Height / 2d));
        await _runtime.Delay(GetTeleportOperationDelay(20), ct);
        var singleWheelNotch = Math.Sign(wheelNotches);
        for (var i = 0; i < Math.Abs(wheelNotches); i++)
        {
            InputHub.Foreground.Mouse.VerticalScroll(singleWheelNotch);
            if (i + 1 < Math.Abs(wheelNotches))
            {
                await _runtime.Delay(GetTeleportOperationDelay(MapZoomWheelBurstIntervalMs), ct);
            }
        }

        await _runtime.Delay(GetMapZoomWheelDelay(wheelNotches), ct);
        var afterZoomLevel = GetCurrentBigMapZoomLevel();
        return afterZoomLevel;
    }

    private int GetMapZoomWheelDelay(int wheelNotches)
    {
        var delay = 90 + Math.Min(120, Math.Abs(wheelNotches) * 8);
        return Math.Max(MapZoomWheelMeasureMinDelayMs, delay);
    }

    private int GetTeleportOperationDelay(int defaultDelayMilliseconds)
    {
        var configuredDelay = Math.Clamp(
            _tpConfig.TeleportOperationDelayMilliseconds,
            TpConfig.MinTeleportOperationDelayMilliseconds,
            TpConfig.MaxTeleportOperationDelayMilliseconds);
        var scaledDelay = defaultDelayMilliseconds * configuredDelay / (double)TpConfig.DefaultTeleportOperationDelayMilliseconds;
        return Math.Max(1, (int)Math.Round(scaledDelay));
    }

    private void UpdateMapZoomWheelCalibration(int wheelNotches, double zoomDelta)
    {
        if (wheelNotches == 0 || Math.Abs(zoomDelta) < _tpConfig.PrecisionThreshold / 2d)
        {
            return;
        }

        var measuredPerNotch = Math.Abs(zoomDelta) / Math.Abs(wheelNotches);
        _mapZoomLevelPerWheelNotch = _mapZoomLevelPerWheelNotch * 0.7d + measuredPerNotch * 0.3d;
    }

    private bool IsZoomCloseEnough(double zoomLevel, double targetZoomLevel)
    {
        var wheelTolerance = Math.Max(_tpConfig.PrecisionThreshold, _mapZoomLevelPerWheelNotch * 0.75d);
        return Math.Abs(zoomLevel - targetZoomLevel) <= wheelTolerance;
    }

    private static double ClampBigMapZoomLevel(double zoomLevel)
    {
        return Math.Clamp(zoomLevel, 1d, 6d);
    }

    private int GetDisplayScaleAdjustedMouseDelta(int pixelDelta)
    {
        double displayScale = _runtime.SystemInfo.DpiScale;
        return (int)(pixelDelta / displayScale);
    }

    private (double X, double Y) GetCursorPositionInCapture()
    {
        User32.GetCursorPos(out var cursor);
        var captureRect = _runtime.SystemInfo.CaptureAreaRect;
        return (cursor.X - captureRect.X, cursor.Y - captureRect.Y);
    }

    private static bool TryPickSafeMapDragStart(
        double preferredX,
        double preferredY,
        double startMinX,
        double startMaxX,
        double startMinY,
        double startMaxY,
        double deltaX,
        double deltaY,
        double safeMinX,
        double safeMaxX,
        double safeMinY,
        double safeMaxY,
        double forbiddenWidth,
        double forbiddenHeight,
        Rect2d layerPanel,
        double avoidPadding,
        out double startX,
        out double startY)
    {
        startX = 0;
        startY = 0;
        double bestX = 0;
        double bestY = 0;
        double bestDistance = double.MaxValue;

        bool IsSafePoint(double x, double y)
        {
            return x >= safeMinX && x <= safeMaxX &&
                   y >= safeMinY && y <= safeMaxY &&
                   !(x < forbiddenWidth && y < forbiddenHeight) &&
                   !layerPanel.Contains(x, y);
        }

        void TryCandidate(double x, double y)
        {
            x = Math.Clamp(x, startMinX, startMaxX);
            y = Math.Clamp(y, startMinY, startMaxY);
            if (!IsSafePoint(x, y) || !IsSafePoint(x + deltaX, y + deltaY))
            {
                return;
            }

            double distance = Math.Pow(x - preferredX, 2) + Math.Pow(y - preferredY, 2);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestX = x;
                bestY = y;
            }
        }

        double safeForbiddenX = forbiddenWidth + avoidPadding;
        double safeForbiddenY = forbiddenHeight + avoidPadding;
        // 同时尝试让起点或终点绕到分层按钮栏的左侧、上方或下方，尽量保留原拖动位移。
        double leftOfLayerPanel = layerPanel.Left - avoidPadding;
        double aboveLayerPanel = layerPanel.Top - avoidPadding;
        double belowLayerPanel = layerPanel.Bottom + avoidPadding;
        double[] candidateXs =
        [
            preferredX,
            startMinX,
            startMaxX,
            safeForbiddenX,
            safeForbiddenX - deltaX,
            leftOfLayerPanel,
            leftOfLayerPanel - deltaX
        ];
        double[] candidateYs =
        [
            preferredY,
            startMinY,
            startMaxY,
            safeForbiddenY,
            safeForbiddenY - deltaY,
            aboveLayerPanel,
            aboveLayerPanel - deltaY,
            belowLayerPanel,
            belowLayerPanel - deltaY
        ];

        foreach (double x in candidateXs)
        {
            foreach (double y in candidateYs)
            {
                TryCandidate(x, y);
            }
        }

        if (bestDistance >= double.MaxValue)
        {
            return false;
        }

        startX = bestX;
        startY = bestY;
        return true;
    }

    private async Task<(int SentDeltaX, int SentDeltaY, int Steps, double StartX, double StartY, double EndX, double EndY, double ActualDeltaX, double ActualDeltaY)> MouseMoveMap(int pixelDeltaX, int pixelDeltaY)
    {
        // 起点向预期拖动方向的反方向偏移，并保留随机性；位移按可拖动地图区域裁剪。
        double startX = 0;
        double startY = 0;
        double endX = 0;
        double endY = 0;
        int sentDeltaX = 0;
        int sentDeltaY = 0;
        _runtime.GameRegionMove((rect, scale) =>
        {
            double expectedDeltaX = pixelDeltaX * scale;
            double expectedDeltaY = pixelDeltaY * scale;
            double edgePadding = Math.Max(8d * scale, 115d * scale);
            double minX = edgePadding;
            double maxX = rect.Width - edgePadding;
            double minY = edgePadding;
            double maxY = rect.Height - edgePadding;
            double availableX = Math.Max(0, maxX - minX);
            double availableY = Math.Max(0, maxY - minY);
            double dragRatioByX = expectedDeltaX == 0 ? 1 : availableX / Math.Abs(expectedDeltaX);
            double dragRatioByY = expectedDeltaY == 0 ? 1 : availableY / Math.Abs(expectedDeltaY);
            double dragRatio = Math.Min(1, Math.Min(dragRatioByX, dragRatioByY));
            double forbiddenWidth = MapUiForbiddenAreaWidth * scale;
            double forbiddenHeight = MapUiForbiddenAreaHeight * scale;
            // 纵向沿用分层按钮的识别范围，横向从右侧对齐并向内多留一点余量。
            double layerPanelWidth = MapLayerPanelWidth * scale;
            var layerPanel = new Rect2d(
                rect.Width - layerPanelWidth,
                MapLayerPanelTop * scale,
                layerPanelWidth,
                MapLayerPanelHeight * scale);
            double avoidPadding = Math.Max(4d, 6d * scale);

            for (var attempt = 0; attempt < 12; attempt++)
            {
                sentDeltaX = (int)(pixelDeltaX * dragRatio);
                sentDeltaY = (int)(pixelDeltaY * dragRatio);
                double sentActualDeltaX = sentDeltaX * scale;
                double sentActualDeltaY = sentDeltaY * scale;
                double startMinX = Math.Max(minX, minX - sentActualDeltaX);
                double startMaxX = Math.Min(maxX, maxX - sentActualDeltaX);
                double startMinY = Math.Max(minY, minY - sentActualDeltaY);
                double startMaxY = Math.Min(maxY, maxY - sentActualDeltaY);
                if (startMinX > startMaxX || startMinY > startMaxY)
                {
                    dragRatio *= 0.85d;
                    continue;
                }

                double jitterX = (Random.Shared.NextDouble() - 0.5d) * rect.Width / 12d;
                double jitterY = (Random.Shared.NextDouble() - 0.5d) * rect.Height / 12d;
                double centeredStartX = rect.Width / 2d - sentActualDeltaX / 2d + jitterX;
                double centeredStartY = rect.Height / 2d - sentActualDeltaY / 2d + jitterY;
                if (TryPickSafeMapDragStart(
                        centeredStartX,
                        centeredStartY,
                        startMinX,
                        startMaxX,
                        startMinY,
                        startMaxY,
                        sentActualDeltaX,
                        sentActualDeltaY,
                        minX,
                        maxX,
                        minY,
                        maxY,
                        forbiddenWidth,
                        forbiddenHeight,
                        layerPanel,
                        avoidPadding,
                        out startX,
                        out startY))
                {
                    endX = startX + sentActualDeltaX;
                    endY = startY + sentActualDeltaY;
                    return (startX, startY);
                }

                dragRatio *= 0.85d;
            }

            sentDeltaX = 0;
            sentDeltaY = 0;
            startX = Math.Clamp(rect.Width / 2d, minX, maxX);
            startY = Math.Clamp(rect.Height / 2d, minY, maxY);
            endX = startX;
            endY = startY;
            return (startX, startY);
        });

        // 位移被安全区域裁剪为零时，按下再松开会变成一次地图点击。
        if (sentDeltaX == 0 && sentDeltaY == 0)
        {
            return (0, 0, 0, startX, startY, endX, endY, 0, 0);
        }

        double moveMouseLength = Math.Sqrt(sentDeltaX * sentDeltaX + sentDeltaY * sentDeltaY);
        int steps = GetMapDragStepCount(moveMouseLength);
        int[] stepX = GenerateSteps(sentDeltaX, steps);
        int[] stepY = GenerateSteps(sentDeltaY, steps);
        var startCursor = GetCursorPositionInCapture();
        InputHub.Foreground.Mouse.LeftButtonDown();
        try
        {
            int movedX = 0;
            int movedY = 0;
            for (var i = 0; i < steps; i++)
            {
                var i1 = i;
                await _runtime.Delay(GetTeleportOperationDelay(TpConfig.DefaultTeleportOperationDelayMilliseconds), ct);
                movedX += stepX[i1];
                movedY += stepY[i1];
                if (_tpConfig.MapDragUseRelativeMove)
                {
                    _runtime.GameRegionMoveBy((_, scale) => (stepX[i1] * scale, stepY[i1] * scale));
                }
                else
                {
                    _runtime.GameRegionMove((_, scale) => (startX + movedX * scale, startY + movedY * scale));
                }
            }

            await _runtime.Delay(60, ct);
        }
        finally
        {
            InputHub.Foreground.Mouse.LeftButtonUp();
        }

        var endCursor = GetCursorPositionInCapture();
        return (sentDeltaX, sentDeltaY, steps, startX, startY, endX, endY, endCursor.X - startCursor.X, endCursor.Y - startCursor.Y);
    }

    private static int GetMapDragStepCount(double moveMouseLength)
    {
        if (moveMouseLength <= 0)
        {
            return 3;
        }

        return Math.Clamp((int)Math.Ceiling(moveMouseLength / MapDragPixelsPerStep), 5, 60);
    }

    private static int[] GenerateSteps(int delta, int steps)
    {
        if (steps <= 1)
        {
            return [delta];
        }

        var fastSteps = Math.Clamp((int)Math.Ceiling(steps * MapDragFastStepRatio), 1, steps);
        var slowSteps = steps - fastSteps;
        if (slowSteps == 0)
        {
            return DistributeSteps(delta, steps, _ => 1d);
        }

        var fastDelta = (int)Math.Round(delta * MapDragFastDistanceRatio);
        var slowDelta = delta - fastDelta;
        var fastPart = DistributeSteps(fastDelta, fastSteps, _ => 1d);
        var slowPart = DistributeSteps(
            slowDelta,
            slowSteps,
            i =>
            {
                var t = slowSteps <= 1 ? 1d : i / (double)(slowSteps - 1);
                return 0.2d + 0.8d * Math.Cos(t * Math.PI / 2d);
            });

        var result = new int[steps];
        Array.Copy(fastPart, 0, result, 0, fastPart.Length);
        Array.Copy(slowPart, 0, result, fastPart.Length, slowPart.Length);
        return result;
    }

    private static int[] DistributeSteps(int delta, int steps, Func<int, double> weightFactory)
    {
        var result = new int[steps];
        if (steps == 0)
        {
            return result;
        }

        var weights = new double[steps];
        var sum = 0d;
        for (var i = 0; i < steps; i++)
        {
            weights[i] = Math.Max(0.001d, weightFactory(i));
            sum += weights[i];
        }

        var remaining = delta;
        for (var i = 0; i < steps; i++)
        {
            result[i] = (int)(delta * weights[i] / sum);
            remaining -= result[i];
        }

        for (var i = 0; i < Math.Abs(remaining); i++)
        {
            result[i % steps] += remaining > 0 ? 1 : -1;
        }

        return result;
    }

    private static double GetMoveDirectionCos(
        double expectedDeltaX,
        double expectedDeltaY,
        double actualDeltaX,
        double actualDeltaY)
    {
        var expectedLen = Math.Sqrt(expectedDeltaX * expectedDeltaX + expectedDeltaY * expectedDeltaY);
        var actualLen = Math.Sqrt(actualDeltaX * actualDeltaX + actualDeltaY * actualDeltaY);
        if (expectedLen <= 1 || actualLen <= 1)
        {
            return 1;
        }

        return (expectedDeltaX * actualDeltaX + expectedDeltaY * actualDeltaY) / (expectedLen * actualLen);
    }

    private static bool IsMapMoveRecognitionAnomaly(
        double expectedMoveLen,
        double actualMoveLen,
        double moveRatio,
        double moveDirectionCos,
        double jumpDistance)
    {
        if (jumpDistance > Math.Max(200, expectedMoveLen * 2))
        {
            return true;
        }

        if (expectedMoveLen > 1200 && (moveRatio < 0.55 || moveRatio > 1.85))
        {
            return true;
        }

        return expectedMoveLen > 1200 && actualMoveLen > 120 && moveDirectionCos < 0.65;
    }

    public Point2f GetPositionFromBigMap(string mapName)
    {
        return GetBigMapCenterPoint(mapName);
    }

    private Point2f GetPositionFromBigMap(string mapName, Point2f expectedCenterPoint)
    {
        return GetBigMapCenterPoint(mapName, expectedCenterPoint);
    }

    public Point2f? GetPositionFromBigMapNullable(string mapName)
    {
        try
        {
            return GetBigMapCenterPoint(mapName);
        }
        catch (Exception e) when (!IsTaskStopException(e))
        {
            return null;
        }
    }

    public Rect GetBigMapRect(string mapName)
    {
        var rect = new Rect();
        NewRetry.Do(() =>
        {
            ct.ThrowIfCancellationRequested();
            // 判断是否在地图界面
            using var ra = _runtime.CaptureToRectArea();
            using var mapScaleButtonRa = ra.Find(GetQuickTeleportRecognitionObject("MapScaleButton", ra));
            if (mapScaleButtonRa.IsExist())
            {
                try
                {
                    if (!TryGetBigMapRect(ra, mapName, out rect))
                    {
                        throw new RetryException("大地图范围识别失败");
                    }
                }
                catch (Exception e) when (!IsTaskStopException(e))
                {
                    rect = default; // 发生异常视为识别失败
                }

                if (rect == default)
                {
                    throw new RetryException("识别大地图位置失败");
                }
            }
            else
            {
                throw new RetryException("当前不在地图界面");
            }
        }, TimeSpan.FromMilliseconds(BigMapRectRetryIntervalMs), 5);

        if (rect == default)
        {
            throw new InvalidOperationException("多次重试后，识别大地图位置失败");
        }

        return rect;
    }

    public Point2f GetBigMapCenterPoint(string mapName)
    {
        return GetBigMapCenterPoint(mapName, null);
    }

    private Point2f GetBigMapCenterPoint(string mapName, Point2f? expectedCenterPoint)
    {
        // 判断是否在地图界面
        using var ra = _runtime.CaptureToRectArea();
        using var mapScaleButtonRa = ra.Find(GetQuickTeleportRecognitionObject("MapScaleButton", ra));
        if (mapScaleButtonRa.IsExist())
        {
            var point = RecognizeBigMapCenterPoint(mapName, ra.CacheGreyMat, expectedCenterPoint);

            if (point.IsEmpty())
            {
                throw new MapPositionNotRecognizedException("大地图特征点匹配识别位置失败");
            }

            return point;
        }
        else
        {
            throw new InvalidOperationException("当前不在地图界面");
        }
    }

    private Point2f RecognizeBigMapCenterPoint(string mapName, Mat greyMat, Point2f? expectedCenterPoint = null)
    {
        Point2f imagePoint;
        try
        {
            var map = MapManager.GetMap(mapName, _mapMatchingMethod);
            imagePoint = expectedCenterPoint is Point2f expectedPoint
                ? map.GetBigMapPosition(greyMat, map.ConvertGenshinMapCoordinatesToImageCoordinates(expectedPoint))
                : map.GetBigMapPosition(greyMat);
        }
        catch (Exception ex) when (!IsTaskStopException(ex))
        {
            throw new MapPositionNotRecognizedException("大地图特征点匹配引发异常：" + ex.Message, ex);
        }

        if (imagePoint.IsEmpty())
        {
            throw new MapPositionNotRecognizedException("大地图特征点匹配识别位置失败");
        }

        var (x, y) = (imagePoint.X, imagePoint.Y);
        if (mapName == MapTypes.Teyvat.ToString())
        {
            (x, y) = (imagePoint.X * TeyvatMap.BigMap256ScaleTo2048, imagePoint.Y * TeyvatMap.BigMap256ScaleTo2048);
        }

        return MapManager.GetMap(mapName, _mapMatchingMethod)
            .ConvertImageCoordinatesToGenshinMapCoordinates(new Point2f(x, y))!.Value;
    }

    // 标记操作只使用调用方提供的这一帧，禁止在定位与识别图标之间重新截图。
    internal bool TryGetBigMapView(ImageRegion frame, string mapName, out Rect worldRect, out double zoom)
    {
        ct.ThrowIfCancellationRequested();
        worldRect = default;
        zoom = GetBigMapZoomLevel(frame);
        var located = zoom is >= .95 and <= 6.05 && TryGetBigMapRect(frame, mapName, out worldRect);
        // 原范围识别会把异常转换成失败，取消不能被视为需要换档重试。
        ct.ThrowIfCancellationRequested();
        return located;
    }

    // 批量删除不可撤回。复用传送点击前的独立图标配对，拒绝仅靠背景匹配放行。
    internal (MapProjectionTransform Transform, double Residual)? CalibrateMarkerLocation(
        ImageRegion frame, string mapName, Rect worldRect, Point target)
    {
        ct.ThrowIfCancellationRequested();
        var expected = GetVisibleExpectedMapIcons(mapName, worldRect);
        var observed = GetVisibleMapIcons(frame, target.X, target.Y, expected);
        var alignment = EstimateAbsoluteMapIconAlignment(expected, observed);
        var (x, y) = alignment.Transform.Apply(target.X, target.Y);
        if (!IsMarkerLocationVerified(alignment.Pairs.Count, alignment.MeanError,
                GetDistance(x, y, target.X, target.Y), _zoomOutMax1080PRatio)) return null;

        // 保留完整变换，最差配对残差用于判定牛头点击是否仍满足角色净距。
        return (alignment.Transform, alignment.Pairs.Max(pair => pair.Error));
    }

    // 至少两个配对且整体误差、实际点击位置修正均足够小，才允许清理。
    internal static bool IsMarkerLocationVerified(int pairs, double meanError, double correction, double scale)
    {
        var limit = 3 * scale;
        return pairs >= 2 && double.IsFinite(limit) && limit > 0 &&
               meanError >= 0 && meanError <= limit && correction >= 0 && correction <= limit;
    }

    private bool TryGetBigMapRect(
        ImageRegion imageRegion,
        string mapName,
        out Rect bigMapInAllMapRect)
    {
        bigMapInAllMapRect = default;
        try
        {
            var map = MapManager.GetMap(mapName, _mapMatchingMethod);
            var imageRect = map.GetBigMapRect(imageRegion.CacheGreyMat);
            if (!TryConvertBigMapImageRect(mapName, map, imageRect, out var recognizedRect))
            {
                return false;
            }

            bigMapInAllMapRect = recognizedRect;
            return true;
        }
        catch (Exception e) when (!IsTaskStopException(e))
        {
            return false;
        }
    }

    private static bool TryConvertBigMapImageRect(
        string mapName,
        ISceneMap map,
        Rect imageRect,
        out Rect bigMapInAllMapRect)
    {
        bigMapInAllMapRect = default;
        if (imageRect.Width <= 0 || imageRect.Height <= 0)
        {
            return false;
        }

        if (mapName == MapTypes.Teyvat.ToString())
        {
            const int scale = TeyvatMap.BigMap256ScaleTo2048;
            imageRect = new Rect(
                imageRect.X * scale,
                imageRect.Y * scale,
                imageRect.Width * scale,
                imageRect.Height * scale);
        }

        var converted = map.ConvertImageCoordinatesToGenshinMapCoordinates(imageRect);
        if (converted is not { } rect || rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }

        bigMapInAllMapRect = rect;
        return true;
    }

    /// <summary>
    /// 当无法获取当前位置时，直接根据目标坐标强制计算并跃迁到对应区域的地图
    /// </summary>
    private async Task<Point2f?> ForceJumpToTargetArea(double x, double y, string mapName)
    {
        if (mapName == MapTypes.Teyvat.ToString())
        {
            string targetCountry = "当前位置";
            double minDistance = double.MaxValue;
            foreach (var (country, position) in MapLazyAssets.Get().CountryPositions)
            {
                var distance = Math.Sqrt(Math.Pow(position[0] - x, 2) + Math.Pow(position[1] - y, 2));
                if (distance < minDistance)
                {
                    minDistance = distance;
                    targetCountry = country;
                }
            }

            if (targetCountry != "当前位置")
            {
                await SwitchArea(targetCountry);
                if (TryGetCountryCenterPoint(targetCountry, out var centerPoint))
                {
                    return centerPoint;
                }
            }
        }
        else
        {
            await SwitchArea(MapTypesExtensions.ParseFromName(mapName).GetDescription());
        }

        return null;
    }

    private static bool TryGetCountryCenterPoint(string country, out Point2f centerPoint)
    {
        if (MapLazyAssets.Get().CountryPositions.TryGetValue(country, out var position) && position.Length >= 2)
        {
            centerPoint = new Point2f((float)position[0], (float)position[1]);
            return true;
        }

        centerPoint = default;
        return false;
    }

    private void RememberAreaSwitchCenterPoint(string areaName)
    {
        if (TryGetCountryCenterPoint(areaName, out var centerPoint))
        {
            _lastAreaSwitchCenterPoint = centerPoint;
            _lastAreaSwitchCenterMapName = MapTypes.Teyvat.ToString();
        }
    }

    private bool TryConsumeLastAreaSwitchCenterPoint(string mapName, out Point2f centerPoint)
    {
        if (TryGetRememberedAreaSwitchCenterPoint(mapName, out centerPoint))
        {
            ClearRememberedAreaSwitchCenterPoint();
            return true;
        }

        return false;
    }

    private bool TryGetRememberedAreaSwitchCenterPoint(string mapName, out Point2f centerPoint)
    {
        if (_lastAreaSwitchCenterPoint is { } rememberedCenterPoint &&
            string.Equals(_lastAreaSwitchCenterMapName, mapName, StringComparison.Ordinal))
        {
            centerPoint = rememberedCenterPoint;
            return true;
        }

        centerPoint = default;
        return false;
    }

    private void ClearRememberedAreaSwitchCenterPoint()
    {
        _lastAreaSwitchCenterPoint = null;
        _lastAreaSwitchCenterMapName = null;
    }

    /// <summary>
    /// 获取最接近的N个传送点坐标和所处区域
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <param name="n">获取最近的 n 个传送点</param>
    /// <returns></returns>
    public List<GiTpPosition> GetNearestNTpPoints(double x, double y, string mapName, int n = 1)
    {
        // 检查 n 的合法性
        if (n < 1)
        {
            throw new ArgumentException("The value of n must be greater than or equal to 1.", nameof(n));
        }

        // 按距离排序并选择前 n 个点
        return MapLazyAssets.Get().ScenesDic[mapName].Points
            .OrderBy(tp => Math.Pow(tp.X - x, 2) + Math.Pow(tp.Y - y, 2))
            .Take(n)
            .ToList();
    }

    private async Task<Point2f?> GetMapCenterBeforeAreaSwitch(string mapName)
    {
        const int maxRetries = 2;
        var center = GetPositionFromBigMapNullable(mapName);
        int? zoomDirection = null;
        for (var retry = 1; center == null && retry <= maxRetries; retry++)
        {
            ct.ThrowIfCancellationRequested();
            if (_tpConfig.MapZoomEnabled)
            {
                try
                {
                    var currentZoom = GetCurrentBigMapZoomLevel();
                    // 两次重试沿同一方向缩放，避免第二次回到最初识别失败的比例。
                    var targetZoom = zoomDirection is int direction
                        ? currentZoom + direction * MapPositionRecognitionRecoveryZoomStep
                        : GetMapPositionRecognitionRecoveryZoomLevel(currentZoom, mapName);
                    zoomDirection ??= Math.Sign(targetZoom - currentZoom);
                    await AdjustMapZoomLevel(currentZoom, targetZoom);
                }
                catch (Exception e) when (!IsTaskStopException(e))
                {
                    Logger.LogDebug(e, "切换地区前调整地图缩放失败，将继续重试中心点识别");
                }
            }

            await _runtime.Delay(BigMapRectRetryIntervalMs, ct);
            center = GetPositionFromBigMapNullable(mapName);
        }

        return center;
    }

    public async Task<bool> SwitchRecentlyCountryMap(double x, double y, string? forceCountry = null)
    {
        // 识别当前位置
        var minDistance = double.MaxValue;
        var bigMapCenterPointNullable = await GetMapCenterBeforeAreaSwitch(MapTypes.Teyvat.ToString());

        if (bigMapCenterPointNullable != null)
        {
            var bigMapCenterPoint = bigMapCenterPointNullable.Value;
            minDistance = Math.Sqrt(Math.Pow(bigMapCenterPoint.X - x, 2) + Math.Pow(bigMapCenterPoint.Y - y, 2));
            if (minDistance < 50)
            {
                // 点位很近的情况下不切换
                return false;
            }
        }

        string minCountry = "当前位置";
        foreach (var (country, position) in MapLazyAssets.Get().CountryPositions)
        {
            var distance = Math.Sqrt(Math.Pow(position[0] - x, 2) + Math.Pow(position[1] - y, 2));
            if (distance < minDistance)
            {
                minDistance = distance;
                minCountry = country;
            }
        }

        if (minCountry != "当前位置")
        {
            if (forceCountry != null)
            {
                minCountry = forceCountry;
            }

            await SwitchArea(minCountry);
            return true;
        }

        return false;
    }

    public async Task SwitchArea(string areaName)
    {
        if (await TrySwitchArea(areaName))
        {
            return;
        }

        throw new Exception($"切换区域[{areaName}]失败");
    }

    /// <summary>
    /// 地区中文名对应的游戏内显示文本。未登记的地区（如层岩巨渊等子地图）按原文匹配，与改造前行为一致。
    /// </summary>
    private string GetAreaGameText(string areaName)
    {
        return AreaNameGameTextKeys.TryGetValue(areaName, out var key)
            ? GameTextService.Instance.Get(key, _gameLanguage)
            : areaName;
    }

    private static Point? FindAreaDrawerCloseButton(ImageRegion capture)
    {
        // 1080P 下抽屉的浅色叉号距右边约 43px，地图的深色叉号约 77px。滑入时两者可能同时出现。
        using var drawerClose = capture.Find(RecognitionAssets.Get("AutoSkip", "MapAreaDrawerClose", capture));
        if (drawerClose.IsEmpty())
        {
            return null;
        }

        using var mapClose = capture.Find(GetQuickTeleportRecognitionObject("MapCloseButton", capture));
        return mapClose.IsEmpty() ? drawerClose.ToRect().Location : null;
    }

    private async Task<bool> TrySwitchArea(string areaName)
    {
        Point? previousDrawerClose;
        using (var capture = _runtime.CaptureToRectArea())
        {
            previousDrawerClose = FindAreaDrawerCloseButton(capture);
        }

        // 重试时抽屉可能已经展开，避免再次点击右下角的列表项。
        ct.ThrowIfCancellationRequested();
        if (previousDrawerClose == null)
        {
            _runtime.GameRegionClick((rect, scale) => (rect.Width - 160 * scale, rect.Height - 60 * scale));
        }

        var minCountryLocalized = GetAreaGameText(areaName);
        string? candidatesText = null;
        for (var attempt = 0; attempt < 19; attempt++)
        {
            await _runtime.Delay(80, ct);
            using var ra = _runtime.CaptureToRectArea();
            // 只在抽屉关闭按钮连续两帧位置一致时，对当前帧做 OCR，避免点击滑入前的底图文字。
            var drawerClose = FindAreaDrawerCloseButton(ra);
            if (drawerClose == null || drawerClose != previousDrawerClose)
            {
                previousDrawerClose = drawerClose;
                continue;
            }

            var list = FindSwitchAreaCandidates(ra);
            candidatesText = FormatSwitchAreaCandidateTexts(list);
            var matchRect = list
                .OrderByDescending(r => r.Y)
                .FirstOrDefault(r => IsSwitchAreaCandidateMatch(r.Text, minCountryLocalized, areaName));
            if (matchRect != null)
            {
                var clickedCandidateRect = new Rect(matchRect.X, matchRect.Y, matchRect.Width, matchRect.Height);
                matchRect.Click();
                await _runtime.Delay(50, ct);
                await WaitForAreaSelectionApplied(areaName, minCountryLocalized, clickedCandidateRect);
                RememberAreaSwitchCenterPoint(areaName);
                Logger.LogInformation("切换到区域：{Country}", areaName);
                return true;
            }
        }

        if (candidatesText == null)
        {
            Logger.LogWarning("等待地图区域选择抽屉展开超时：{Country}", areaName);
            return false;
        }

        Logger.LogWarning(
            "切换区域失败：{Country}，OCR候选：{Candidates}",
            areaName,
            string.IsNullOrWhiteSpace(candidatesText) ? "无" : candidatesText);
        return false;
    }

    private async Task WaitForAreaSelectionApplied(
        string areaName,
        string localizedAreaName,
        Rect clickedCandidateRect)
    {
        var consecutiveMissingChecks = 0;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var capture = _runtime.CaptureToRectArea();
            var clickedCandidateStillVisible = FindSwitchAreaCandidates(capture).Any(candidate =>
                IsSwitchAreaCandidateMatch(candidate.Text, localizedAreaName, areaName) &&
                IsSameSwitchAreaCandidatePosition(clickedCandidateRect, candidate));

            if (!clickedCandidateStillVisible &&
                attempt >= 2)
            {
                consecutiveMissingChecks++;
                if (consecutiveMissingChecks >= 2)
                {
                    return;
                }
            }
            else
            {
                consecutiveMissingChecks = 0;
            }

            if (attempt + 1 < 8)
            {
                await _runtime.Delay(80, ct);
            }
        }

        Logger.LogDebug("区域选择动画等待达到上限：{Country}", areaName);
    }

    private static bool IsSameSwitchAreaCandidatePosition(Rect clickedCandidateRect, Region candidate)
    {
        var tolerance = Math.Max(24d, clickedCandidateRect.Height * 1.5d);
        var clickedCenterX = clickedCandidateRect.X + clickedCandidateRect.Width / 2d;
        var clickedCenterY = clickedCandidateRect.Y + clickedCandidateRect.Height / 2d;
        var candidateCenterX = candidate.X + candidate.Width / 2d;
        var candidateCenterY = candidate.Y + candidate.Height / 2d;
        return Math.Abs(clickedCenterX - candidateCenterX) <= tolerance &&
               Math.Abs(clickedCenterY - candidateCenterY) <= tolerance;
    }

    private List<Region> FindSwitchAreaCandidates(ImageRegion imageRegion)
    {
        return imageRegion.FindMulti(new RecognitionObject
        {
            RecognitionType = RecognitionTypes.Ocr,
            RegionOfInterest = new Rect(imageRegion.Width * 2 / 3, 0, imageRegion.Width / 3, imageRegion.Height),
            ReplaceDictionary = GetSwitchAreaOcrReplaceDictionary(),
        });
    }

    private static Dictionary<string, string[]> GetSwitchAreaOcrReplaceDictionary()
    {
        return new Dictionary<string, string[]>
        {
            ["渊下宫"] = ["渊下宮"],
            ["蒙德"] = ["蒙徳"],
            ["纳塔"] = ["娜塔"],
        };
    }

    private static bool IsSwitchAreaCandidateMatch(string candidateText, string localizedAreaName, string areaName)
    {
        var normalizedCandidate = NormalizeSwitchAreaCandidateText(candidateText);
        return normalizedCandidate.Contains(NormalizeSwitchAreaCandidateText(localizedAreaName)) ||
               normalizedCandidate.Contains(NormalizeSwitchAreaCandidateText(areaName));
    }

    private static string NormalizeSwitchAreaCandidateText(string text)
    {
        return StringUtils.RemoveAllSpace(text)
            .Replace("\"", "")
            .Replace("“", "")
            .Replace("”", "")
            .Replace("「", "")
            .Replace("」", "");
    }

    private static string FormatSwitchAreaCandidateTexts(List<Region> candidates)
    {
        return string.Join(
            " / ",
            candidates
                .Select(candidate => NormalizeSwitchAreaCandidateText(candidate.Text))
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct()
                .Take(12));
    }

    private async Task SwitchToGroundMapLayerIfNeeded()
    {
        var layerSwitchClicked = false;
        var groundLayerClicked = false;
        // 图层按钮的出现、展开和选中都有固定时长的界面动画，不能随传送操作速度缩短。
        for (var attempt = 0; attempt < 38; attempt++)
        {
            using var capture = _runtime.CaptureToRectArea();
            using var groundButton = capture.Find(
                GetQuickTeleportRecognitionObject("MapUndergroundToGroundButton", capture));
            if (!groundLayerClicked && groundButton.IsExist())
            {
                groundButton.Click();
                capture.MoveTo(capture.Width / 2, capture.Height / 2);
                groundLayerClicked = true;
            }
            else
            {
                using var undergroundButton = capture.Find(
                    GetQuickTeleportRecognitionObject("MapUndergroundSwitchButton", capture));
                var isUnderground = undergroundButton.IsExist();

                if (groundLayerClicked)
                {
                    if (!isUnderground)
                    {
                        return;
                    }
                }
                else if (!isUnderground)
                {
                    if (!layerSwitchClicked && attempt >= 2)
                    {
                        return;
                    }
                }
                else if (!layerSwitchClicked)
                {
                    undergroundButton.Click();
                    capture.MoveTo(capture.Width / 2, capture.Height / 2);
                    layerSwitchClicked = true;
                }
            }

            if (attempt + 1 < 38)
            {
                await _runtime.Delay(80, ct);
            }
        }

        Logger.LogWarning("切换到地表地图后校验超时");
        throw new TimeoutException("切换到地表地图后校验超时");
    }

    private async Task<TeleportPanelResult> HandleTeleportPanel(
        ImageRegion imageRegion,
        GiTpPosition? targetTp)
    {
        // 1. 判断是否在地图界面；已离开大地图视为传送已确认。
        var isInBigMapUi = Bv.IsInBigMapUi(imageRegion);
        if (!isInBigMapUi)
        {
            return TeleportPanelResult.Confirmed;
        }

        // 2. 判断是否已经点出传送按钮。
        var teleportButton = imageRegion.Find(GetQuickTeleportRecognitionObject("TeleportButton", imageRegion));
        using var ownedTeleportButton = teleportButton;
        if (!teleportButton.IsEmpty())
        {
            await PressTeleportConfirmKey();
            return TeleportPanelResult.Confirmed; // 可以传送了，结束
        }

        // 3. 没点出传送按钮：可能是未激活点/标点的详情面板，或选择传送点选项列表。
        //    先识别并点击与目标匹配的候选；本帧没有有效候选则继续等待，
        //    避免把地图 UI 误匹配当候选点。超时后由调用方视为面板未打开。
        var candidate = await TryClickMapChooseCandidate(imageRegion, targetTp);
        if (candidate == null)
        {
            return TeleportPanelResult.Waiting;
        }

        // 4. 已点选项列表中的传送点（未激活点位也会出现在列表里），等待传送按钮。
        for (var clickAttempt = 1; clickAttempt <= MapChooseCandidateClickRetryCount; clickAttempt++)
        {
            var result = await WaitAndPressTeleportConfirm(targetTp);
            if (result == TeleportPanelResult.Confirmed)
            {
                return result;
            }

            Logger.LogWarning(
                "地图候选点击 #{Attempt} 未生效：type={IconType} text={Text}，候选列表仍然存在",
                clickAttempt,
                candidate.IconType,
                string.IsNullOrWhiteSpace(candidate.Text) ? "未识别" : candidate.Text);
            if (clickAttempt >= MapChooseCandidateClickRetryCount)
            {
                return TeleportPanelResult.RetryPoint;
            }

            using var retryCapture = _runtime.CaptureToRectArea();
            candidate = await TryClickMapChooseCandidate(retryCapture, targetTp);
            if (candidate == null)
            {
                // 重试时列表已消失或不再有匹配项：当成未激活点/标点，换点重试。
                return TeleportPanelResult.RetryPoint;
            }

        }

        return TeleportPanelResult.RetryPoint;
    }

    private async Task<TeleportPanelResult> WaitAndPressTeleportConfirm(GiTpPosition? targetTp)
    {
        var candidateVerificationCountdown = 8;
        for (var attempt = 0; attempt < 63; attempt++)
        {
            await _runtime.Delay(80, ct);

            var screen = _runtime.CaptureToRectArea();
            using var ownedScreen = screen;
            var isInBigMapUi = Bv.IsInBigMapUi(screen);

            if (!isInBigMapUi)
            {
                return TeleportPanelResult.Confirmed;
            }

            // 点完候选后出现传送按钮，或选项本身就是可传送点。
            var teleportButton = screen.Find(GetQuickTeleportRecognitionObject("TeleportButton", screen));
            using var ownedTeleportButton = teleportButton;
            if (!teleportButton.IsEmpty())
            {
                await PressTeleportConfirmKey();
                return TeleportPanelResult.Confirmed;
            }

            candidateVerificationCountdown--;
            if (candidateVerificationCountdown == 0)
            {
                // 同一截图识别一次即可；列表仍在则点击未生效（点了未激活项或点空）。
                if (GetPreferredMapChooseCandidate(screen, targetTp) != null)
                {
                    return TeleportPanelResult.RetryPoint;
                }

                candidateVerificationCountdown = 2;
            }
        }

        return TeleportPanelResult.RetryPoint;
    }

    private async Task PressTeleportConfirmKey()
    {
        InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_F);
        await _runtime.Delay(30, ct);
    }

    private List<NearbyMapIcon> GetMapIconsInRect(
        ImageRegion imageRegion,
        Rect searchRect,
        double targetX,
        double targetY,
        double maxDistance,
        IReadOnlySet<string>? allowedIconTypes = null)
    {
        var result = new List<NearbyMapIcon>();
        using var searchGrey = new Mat(imageRegion.CacheGreyMat, searchRect);
        for (var i = 0; i < _assets.MapChooseIconGreyMatList.Count; i++)
        {
            var template = _assets.MapChooseIconGreyMatList[i];
            if (template.Empty())
            {
                continue;
            }

            var iconFileName = GetMapChooseIconFileName(_assets.MapChooseIconRoList[i]);
            var iconType = GetMapChooseIconType(iconFileName);
            if (allowedIconTypes is not null && !allowedIconTypes.Contains(iconType))
            {
                continue;
            }

            var threshold = Math.Min(_assets.MapChooseIconRoList[i].Threshold, NearbyMapIconTemplateThreshold);
            var matches = MatchTemplateHelper.FindMatches(searchGrey, template, TemplateMatchModes.CCoeffNormed, null, threshold, -1);
            foreach (var match in matches)
            {
                var rect = new Rect(
                    searchRect.X + match.Location.X,
                    searchRect.Y + match.Location.Y,
                    template.Width,
                    template.Height);
                var centerX = rect.X + rect.Width / 2d;
                var centerY = rect.Y + rect.Height / 2d;
                var distance = GetDistance(centerX, centerY, targetX, targetY);
                if (distance > maxDistance || !IsScreenPointInMapIconSearchArea(imageRegion, centerX, centerY))
                {
                    continue;
                }

                AddNearbyMapIcon(result, new NearbyMapIcon
                {
                    IconTypes = new HashSet<string>(StringComparer.Ordinal) { iconType },
                    Rect = rect,
                    Score = match.Score,
                    CenterX = centerX,
                    CenterY = centerY,
                    DistanceToTarget = distance,
                });
            }
        }

        var ordered = result
            .OrderBy(x => x.CenterY)
            .ThenBy(x => x.CenterX)
            .ToList();

        return ordered;
    }

    private bool IsScreenPointInMapIconSearchArea(ImageRegion imageRegion, double x, double y)
    {
        return IsScreenPointInMapIconSearchArea(imageRegion.SrcMat.Width, imageRegion.SrcMat.Height, x, y);
    }

    private bool IsScreenPointInMapIconSearchArea(int width, int height, double x, double y)
    {
        return IsInMapContentArea(x, y, width, height, _zoomOutMax1080PRatio);
    }

    private double GetNearbyMapIconPatternSearchRadius(double nearestNeighborScreenDistance = double.NaN)
    {
        var minRadius = Math.Max(120, NearbyMapIconPatternMinSearchRadius * _zoomOutMax1080PRatio);
        var maxRadius = Math.Max(minRadius, NearbyMapIconPatternMaxSearchRadius * _zoomOutMax1080PRatio);
        if (!IsFinite(nearestNeighborScreenDistance) || nearestNeighborScreenDistance <= 0)
        {
            return minRadius;
        }

        var neighborPatternRadius = nearestNeighborScreenDistance * NearbyMapIconPatternNeighborDistanceRatio;
        return Math.Min(maxRadius, Math.Max(minRadius, neighborPatternRadius));
    }

    private bool TryGetAbsoluteTeleportClickPosition(
        ImageRegion imageRegion,
        TeleportTargetContext target,
        TeleportClickView clickView,
        out double clickX,
        out double clickY,
        out string failureReason,
        out AbsoluteMapClickFailure failure)
    {
        var expectedIcons = GetVisibleExpectedMapIcons(target.MapName, clickView.BigMapInAllMapRect);
        var observedIcons = GetVisibleMapIcons(
            imageRegion,
            clickView.ClickX,
            clickView.ClickY,
            expectedIcons);
        var alignment = EstimateAbsoluteMapIconAlignment(expectedIcons, observedIcons);
        (clickX, clickY) = alignment.Transform.Apply(clickView.ClickX, clickView.ClickY);

        var uncertainty = GetAbsoluteMapClickUncertainty(alignment);
        var targetCorrection = GetDistance(clickView.ClickX, clickView.ClickY, clickX, clickY);
        var maxAllowedUncertainty = IsFinite(clickView.NearestNeighborScreenDistance) &&
                                    clickView.NearestNeighborScreenDistance > 0
            ? Math.Max(8d * _zoomOutMax1080PRatio,
                clickView.NearestNeighborScreenDistance * AbsoluteMapClickNeighborErrorRatio)
            : double.PositiveInfinity;

        if (!IsGameRegionPointInClickableArea(clickX, clickY, clickView.RequiredVisibleRadius))
        {
            failureReason = "传送点不在可点击区域";
            failure = AbsoluteMapClickFailure.OutsideClickableArea;
        }
        else if (!IsTeleportLocationReliable(alignment.Pairs.Count, uncertainty, maxAllowedUncertainty))
        {
            failureReason = alignment.Pairs.Count switch
            {
                0 when expectedIcons.Count == 0 => "当前视野缺少定位参照点",
                0 when observedIcons.Count == 0 => "未识别到可供定位的地图图标",
                0 => "地图图标与预估位置对不上",
                _ => "定位误差过大，可能点错传送点"
            };
            if (RuntimeHelper.IsDebuggerAttached)
            {
                Logger.LogDebug(
                    "地图图标预计 {Expected} 个，识别 {Observed} 个，配对 {Paired} 个，预估误差 {Uncertainty:0.0} 像素，允许 {Allowed:0.0} 像素",
                    expectedIcons.Count, observedIcons.Count, alignment.Pairs.Count, uncertainty, maxAllowedUncertainty);
            }

            failure = AbsoluteMapClickFailure.InsufficientPrecision;
        }
        else if (targetCorrection > maxAllowedUncertainty)
        {
            failureReason = "校正后可能误点附近的传送点";
            failure = AbsoluteMapClickFailure.NeighborSafetyDistance;
        }
        else
        {
            failureReason = string.Empty;
            failure = AbsoluteMapClickFailure.None;
        }

        return failureReason.Length == 0;
    }

    internal static bool IsTeleportLocationReliable(int pairCount, double uncertainty, double maxAllowedUncertainty)
    {
        // 没有图标配对时，相邻点距离也来自未经验证的地图投影，不能仅凭距离放行。
        return pairCount > 0 && IsFinite(uncertainty) && uncertainty <= maxAllowedUncertainty;
    }

    private List<ExpectedVisibleMapIcon> GetVisibleExpectedMapIcons(string mapName, Rect bigMapInAllMapRect)
    {
        if (!MapLazyAssets.Get().ScenesDic.TryGetValue(mapName, out var scene))
        {
            return [];
        }

        var result = new List<ExpectedVisibleMapIcon>();
        foreach (var tp in scene.Points)
        {
            if (!bigMapInAllMapRect.Contains(tp.X, tp.Y))
            {
                continue;
            }

            var iconTypes = GetMapIconTypesForTargetType(tp.Type ?? string.Empty);
            if (iconTypes.Count == 0)
            {
                continue;
            }

            var (screenX, screenY) = ConvertToGameRegionPosition(mapName, bigMapInAllMapRect, tp.X, tp.Y);
            if (!IsScreenPointInMapIconSearchArea(_captureRect.Width, _captureRect.Height, screenX, screenY))
            {
                continue;
            }

            result.Add(new ExpectedVisibleMapIcon
            {
                Tp = tp,
                ScreenX = screenX,
                ScreenY = screenY,
                IconTypes = new HashSet<string>(iconTypes, StringComparer.Ordinal),
            });
        }

        return result;
    }

    private List<NearbyMapIcon> GetVisibleMapIcons(
        ImageRegion imageRegion,
        double targetX,
        double targetY,
        IReadOnlyCollection<ExpectedVisibleMapIcon> expectedIcons)
    {
        var allowedIconTypes = expectedIcons
            .SelectMany(x => x.IconTypes)
            .ToHashSet(StringComparer.Ordinal);
        if (allowedIconTypes.Count == 0)
        {
            return [];
        }

        var searchRect = new Rect(0, 0, imageRegion.Width, imageRegion.Height);
        return GetMapIconsInRect(
            imageRegion,
            searchRect,
            targetX,
            targetY,
            double.PositiveInfinity,
            allowedIconTypes);
    }

    private AbsoluteMapIconAlignment EstimateAbsoluteMapIconAlignment(
        List<ExpectedVisibleMapIcon> expectedIcons,
        List<NearbyMapIcon> observedIcons)
    {
        var identity = MapProjectionTransform.Identity;
        var inlierRadius = AbsoluteMapIconInlierRadius * _zoomOutMax1080PRatio;
        var identityPairs = AssignAbsoluteMapIcons(expectedIcons, observedIcons, identity, inlierRadius);
        if (expectedIcons.Count == 0 || observedIcons.Count == 0)
        {
            return CreateAbsoluteMapIconAlignment(identity, identityPairs);
        }

        var hypotheses = BuildAbsoluteMapIconTranslationHypotheses(expectedIcons, observedIcons);
        var bestTransform = identity;
        var bestPairs = identityPairs;
        foreach (var hypothesis in hypotheses)
        {
            var pairs = AssignAbsoluteMapIcons(expectedIcons, observedIcons, hypothesis, inlierRadius);
            if (IsBetterAbsoluteMapIconAlignment(hypothesis, pairs, bestTransform, bestPairs))
            {
                bestTransform = hypothesis;
                bestPairs = pairs;
            }
        }

        var correctionDistance = GetDistance(0, 0, bestTransform.OffsetX, bestTransform.OffsetY);
        var maxSinglePointCorrection = 8d * _zoomOutMax1080PRatio;
        var maxTwoPointCorrection = 10d * _zoomOutMax1080PRatio;
        if (bestPairs.Count == 0 ||
            (bestPairs.Count == 1 && correctionDistance > maxSinglePointCorrection) ||
            (bestPairs.Count == 2 && correctionDistance > maxTwoPointCorrection))
        {
            return CreateAbsoluteMapIconAlignment(identity, identityPairs);
        }

        var refinedTransform = RefineAbsoluteMapIconTransform(bestPairs);
        var refinedPairs = AssignAbsoluteMapIcons(expectedIcons, observedIcons, refinedTransform, inlierRadius);
        if (IsBetterAbsoluteMapIconAlignment(refinedTransform, refinedPairs, bestTransform, bestPairs))
        {
            bestTransform = refinedTransform;
            bestPairs = refinedPairs;
        }

        return CreateAbsoluteMapIconAlignment(bestTransform, bestPairs);
    }

    private List<MapProjectionTransform> BuildAbsoluteMapIconTranslationHypotheses(
        List<ExpectedVisibleMapIcon> expectedIcons,
        List<NearbyMapIcon> observedIcons)
    {
        var maxCorrection = AbsoluteMapIconMaxCorrection * _zoomOutMax1080PRatio;
        var bucketSize = Math.Max(1d, AbsoluteMapIconOffsetBucketSize * _zoomOutMax1080PRatio);
        var buckets = new Dictionary<(int X, int Y), List<(double X, double Y)>>();
        foreach (var expected in expectedIcons)
        {
            foreach (var observed in observedIcons)
            {
                if (!IsAbsoluteMapIconTypeCompatible(expected, observed))
                {
                    continue;
                }

                var offsetX = observed.CenterX - expected.ScreenX;
                var offsetY = observed.CenterY - expected.ScreenY;
                if (Math.Abs(offsetX) > maxCorrection || Math.Abs(offsetY) > maxCorrection)
                {
                    continue;
                }

                var key = (
                    (int)Math.Round(offsetX / bucketSize),
                    (int)Math.Round(offsetY / bucketSize));
                if (!buckets.TryGetValue(key, out var offsets))
                {
                    offsets = [];
                    buckets[key] = offsets;
                }

                offsets.Add((offsetX, offsetY));
            }
        }

        return buckets.Values
            .OrderByDescending(offsets => offsets.Count)
            .ThenBy(offsets => offsets.Average(offset => GetDistance(0, 0, offset.X, offset.Y)))
            .Take(AbsoluteMapIconMaxTranslationHypotheses)
            .Select(offsets => new MapProjectionTransform(
                1d,
                1d,
                offsets.Average(offset => offset.X),
                offsets.Average(offset => offset.Y)))
            .Prepend(MapProjectionTransform.Identity)
            .Distinct()
            .ToList();
    }

    private List<AbsoluteMapIconPair> AssignAbsoluteMapIcons(
        List<ExpectedVisibleMapIcon> expectedIcons,
        List<NearbyMapIcon> observedIcons,
        MapProjectionTransform transform,
        double maxError)
    {
        if (expectedIcons.Count == 0 || observedIcons.Count == 0)
        {
            return [];
        }

        var rowCount = expectedIcons.Count;
        var observedColumnCount = observedIcons.Count;
        var columnCount = observedColumnCount + rowCount;
        var costs = new int[rowCount, columnCount];
        for (var row = 0; row < rowCount; row++)
        {
            var expected = expectedIcons[row];
            var (expectedX, expectedY) = transform.Apply(expected.ScreenX, expected.ScreenY);
            for (var column = 0; column < observedColumnCount; column++)
            {
                var observed = observedIcons[column];
                if (!IsAbsoluteMapIconTypeCompatible(expected, observed))
                {
                    costs[row, column] = AbsoluteMapIconInvalidCost;
                    continue;
                }

                var error = GetDistance(expectedX, expectedY, observed.CenterX, observed.CenterY);
                costs[row, column] = error <= maxError
                    ? Math.Min(AbsoluteMapIconDummyCost - 1, (int)Math.Round(error * AbsoluteMapIconCostScale))
                    : AbsoluteMapIconInvalidCost;
            }

            for (var column = observedColumnCount; column < columnCount; column++)
            {
                costs[row, column] = AbsoluteMapIconDummyCost;
            }
        }

        var assignments = global::HungarianAlgorithm.HungarianAlgorithm.FindAssignments(costs);
        var result = new List<AbsoluteMapIconPair>();
        for (var row = 0; row < assignments.Length && row < rowCount; row++)
        {
            var column = assignments[row];
            if (column < 0 || column >= observedColumnCount || costs[row, column] >= AbsoluteMapIconDummyCost)
            {
                continue;
            }

            var expected = expectedIcons[row];
            var observed = observedIcons[column];
            var (expectedX, expectedY) = transform.Apply(expected.ScreenX, expected.ScreenY);
            result.Add(new AbsoluteMapIconPair
            {
                Expected = expected,
                Observed = observed,
                Error = GetDistance(expectedX, expectedY, observed.CenterX, observed.CenterY),
            });
        }

        return result;
    }

    private static bool IsAbsoluteMapIconTypeCompatible(
        ExpectedVisibleMapIcon expected,
        NearbyMapIcon observed)
    {
        return expected.IconTypes.Overlaps(observed.IconTypes);
    }

    private static bool IsBetterAbsoluteMapIconAlignment(
        MapProjectionTransform candidateTransform,
        List<AbsoluteMapIconPair> candidatePairs,
        MapProjectionTransform currentTransform,
        List<AbsoluteMapIconPair> currentPairs)
    {
        if (candidatePairs.Count != currentPairs.Count)
        {
            return candidatePairs.Count > currentPairs.Count;
        }

        var candidateError = candidatePairs.Count == 0 ? double.MaxValue : candidatePairs.Average(pair => pair.Error);
        var currentError = currentPairs.Count == 0 ? double.MaxValue : currentPairs.Average(pair => pair.Error);
        if (Math.Abs(candidateError - currentError) > 0.25d)
        {
            return candidateError < currentError;
        }

        var candidateCorrection = GetDistance(0, 0, candidateTransform.OffsetX, candidateTransform.OffsetY);
        var currentCorrection = GetDistance(0, 0, currentTransform.OffsetX, currentTransform.OffsetY);
        return candidateCorrection < currentCorrection;
    }

    private static MapProjectionTransform RefineAbsoluteMapIconTransform(List<AbsoluteMapIconPair> pairs)
    {
        var offsetX = GetMedian(pairs.Select(pair => pair.Observed.CenterX - pair.Expected.ScreenX));
        var offsetY = GetMedian(pairs.Select(pair => pair.Observed.CenterY - pair.Expected.ScreenY));
        return new MapProjectionTransform(1d, 1d, offsetX, offsetY);
    }

    private static AbsoluteMapIconAlignment CreateAbsoluteMapIconAlignment(
        MapProjectionTransform transform,
        List<AbsoluteMapIconPair> pairs)
    {
        return new AbsoluteMapIconAlignment
        {
            Transform = transform,
            Pairs = pairs,
            MeanError = pairs.Count == 0 ? 0d : pairs.Average(pair => pair.Error),
        };
    }

    private double GetAbsoluteMapClickUncertainty(AbsoluteMapIconAlignment alignment)
    {
        var scale = _zoomOutMax1080PRatio;
        return alignment.Pairs.Count switch
        {
            0 => AbsoluteMapClickBaseUncertainty * scale,
            1 => Math.Max(10d * scale, alignment.MeanError + 6d * scale),
            2 => Math.Max(7d * scale, alignment.MeanError + 4d * scale),
            _ => Math.Max(4d * scale, alignment.MeanError + 3d * scale),
        };
    }

    private static double GetMedian(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(value => value).ToList();
        if (ordered.Count == 0)
        {
            return 0d;
        }

        var middle = ordered.Count / 2;
        return ordered.Count % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2d
            : ordered[middle];
    }

    private List<string> GetMapIconTypesForTargetType(string targetType)
    {
        if (string.IsNullOrEmpty(targetType))
        {
            return [];
        }

        return _assets.MapChooseIconRoList
            .Select(ro => GetMapChooseIconType(GetMapChooseIconFileName(ro)))
            .Distinct(StringComparer.Ordinal)
            .Where(iconType => IsMapChooseIconTypeMatch(iconType, targetType))
            .ToList();
    }

    private static void AddNearbyMapIcon(List<NearbyMapIcon> icons, NearbyMapIcon newIcon)
    {
        const double sameIconMaxDistance = 18;
        var sameIcon = icons.FirstOrDefault(icon => GetDistance(icon.CenterX, icon.CenterY, newIcon.CenterX, newIcon.CenterY) <= sameIconMaxDistance);
        if (sameIcon == null)
        {
            icons.Add(newIcon);
            return;
        }

        sameIcon.IconTypes.UnionWith(newIcon.IconTypes);

        if (newIcon.DistanceToTarget < sameIcon.DistanceToTarget)
        {
            newIcon.IconTypes.UnionWith(sameIcon.IconTypes);
            icons.Remove(sameIcon);
            icons.Add(newIcon);
        }
    }

    /// <summary>
    /// 识别候选列表一次并点击；模板/OCR 对同一帧结果确定，不做稳定复检。
    /// </summary>
    private async Task<MapChooseCandidate?> TryClickMapChooseCandidate(
        ImageRegion imageRegion,
        GiTpPosition? targetTp)
    {
        var candidate = GetPreferredMapChooseCandidate(imageRegion, targetTp);
        if (candidate == null)
        {
            return null;
        }

        await ClickMapChooseCandidate(imageRegion, candidate);
        return candidate;
    }

    private MapChooseCandidate? GetPreferredMapChooseCandidate(
        ImageRegion imageRegion,
        GiTpPosition? targetTp)
    {
        // 图标+文字行优先；匹配不到再按目标名称扫整列 OCR。
        var candidates = GetMapChooseCandidates(imageRegion);
        if (candidates.Count > 0)
        {
            return ChooseMapCandidate(candidates, targetTp);
        }

        return GetMapChooseCandidateByTargetText(imageRegion, targetTp);
    }

    private MapChooseCandidate? GetMapChooseCandidateByTargetText(
        ImageRegion imageRegion,
        GiTpPosition? targetTp)
    {
        if (targetTp == null)
        {
            return null;
        }

        var targetName = NormalizeCandidateText(targetTp.Name ?? string.Empty);
        if (string.IsNullOrEmpty(targetName))
        {
            return null;
        }

        // 图标匹配失败时的回退：候选列 220 宽范围内 OCR，必须唯一命中目标名称。
        var assetScale = imageRegion.Width / 1920d;
        var textSearchRect = new Rect(
            _assets.MapChooseIconRoi.Right - (int)Math.Round(12 * assetScale),
            _assets.MapChooseIconRoi.Y,
            (int)Math.Round(220 * assetScale),
            _assets.MapChooseIconRoi.Height).ClampTo(imageRegion.SrcMat);
        if (textSearchRect.Width <= 0 || textSearchRect.Height <= 0)
        {
            return null;
        }

        var textRegions = imageRegion.FindMulti(RecognitionObject.Ocr(textSearchRect));

        try
        {
            var matchedRegions = textRegions
                .Where(region =>
                {
                    var optionName = NormalizeCandidateText(region.Text);
                    return !string.IsNullOrEmpty(optionName) && region.Text.Length < 10 &&
                           (optionName == targetName || optionName.Contains(targetName) || targetName.Contains(optionName));
                })
                .ToList();
            if (matchedRegions.Count != 1)
            {
                return null;
            }

            var matchedRegion = matchedRegions[0];
            var horizontalPadding = (int)Math.Round(12 * assetScale);
            var verticalPadding = (int)Math.Round(8 * assetScale);
            var minClickWidth = (int)Math.Round(220 * assetScale);
            var textRect = matchedRegion.ToRect().ClampTo(imageRegion.SrcMat);
            var clickRect = new Rect(
                textRect.X - horizontalPadding,
                textRect.Y - verticalPadding,
                Math.Max(minClickWidth, textRect.Width + horizontalPadding * 2),
                textRect.Height + verticalPadding * 2).ClampTo(imageRegion.SrcMat);

            return new MapChooseCandidate
            {
                IconFileName = string.Empty,
                IconType = string.Empty,
                Text = CleanCandidateText(matchedRegion.Text),
                IconRect = new Rect(
                    _assets.MapChooseIconRoi.X,
                    clickRect.Y,
                    _assets.MapChooseIconRoi.Width,
                    clickRect.Height),
                TextRect = textRect,
                ClickRect = clickRect,
            };
        }
        finally
        {
            textRegions.ForEach(region => region.Dispose());
        }
    }

    /// <summary>
    /// 在 MapChooseIconRoi 内全匹配一遍图标，并对每行做文字识别。
    /// </summary>
    private List<MapChooseCandidate> GetMapChooseCandidates(ImageRegion imageRegion)
    {
        var candidates = new List<MapChooseCandidate>();
        var isHdrCapture = _config.CaptureMode == nameof(CaptureModes.WindowsGraphicsCaptureHdr);
        var threshold = isHdrCapture ? 0.7 : 0.8;

        // 在 MapChooseIconRoi 内全匹配一遍图标。
        var mapChooseIconRoi = imageRegion.CacheGreyMat[_assets.MapChooseIconRoi];
        using var ownedMapChooseIconRoi = mapChooseIconRoi;
        for (var i = 0; i < _assets.MapChooseIconGreyMatList.Count; i++)
        {
            var iconFileName = GetMapChooseIconFileName(_assets.MapChooseIconRoList[i]);
            var iconType = GetMapChooseIconType(iconFileName);
            var iconRects = MatchTemplateHelper.MatchOnePicForOnePic(
                mapChooseIconRoi,
                _assets.MapChooseIconGreyMatList[i],
                null,
                threshold);

            // 按高度排序，自上而下处理每一行。
            foreach (var relativeIconRect in iconRects.OrderBy(x => x.Y))
            {
                var iconRect = new Rect(
                    _assets.MapChooseIconRoi.X + relativeIconRect.X,
                    _assets.MapChooseIconRoi.Y + relativeIconRect.Y,
                    relativeIconRect.Width,
                    relativeIconRect.Height);
                if (HasSameMapChooseCandidate(candidates, iconRect))
                {
                    continue;
                }

                // 图标右侧 220 宽度的文字区域。
                var textRect = new Rect(iconRect.X + iconRect.Width, iconRect.Y - 8, 220, iconRect.Height + 16).ClampTo(imageRegion.SrcMat);
                if (textRect.Width <= 0 || textRect.Height <= 0)
                {
                    continue;
                }

                string text;
                {
                    using var textRa = imageRegion.DeriveCrop(textRect);
                    using var textRegion = textRa.Find(new RecognitionObject
                    {
                        RecognitionType = RecognitionTypes.ColorRangeAndOcr,
                        ColorConversionCode = ColorConversionCodes.BGR2HLS,
                        LowerColor = new Scalar(0, 245, 0), // 只取高亮白色文字
                        UpperColor = new Scalar(180, 255, 15),
                    });
                    text = CleanCandidateText(textRegion.Text);
                }

                // 真实候选行一定有选项文字。无文字/单字匹配多半是地图 UI 误匹配（如 Domain.png），不能点。
                if (text.Length <= 1)
                {
                    continue;
                }

                var clickRect = new Rect(textRect.X, textRect.Y, Math.Min(textRect.Width, 220), textRect.Height).ClampTo(imageRegion.SrcMat);
                candidates.Add(new MapChooseCandidate
                {
                    IconFileName = iconFileName,
                    IconType = iconType,
                    Text = text,
                    IconRect = iconRect,
                    TextRect = textRect,
                    ClickRect = clickRect,
                });
            }
        }

        var orderedCandidates = candidates.OrderBy(x => x.IconRect.Y).ToList();
        for (var i = 0; i < orderedCandidates.Count; i++)
        {
            orderedCandidates[i].Index = i + 1;
        }

        return orderedCandidates;
    }

    private MapChooseCandidate? ChooseMapCandidate(
        List<MapChooseCandidate> candidates,
        GiTpPosition? targetTp)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var orderedByY = candidates.OrderBy(x => x.IconRect.Y).ToList();
        var targetName = NormalizeCandidateText(targetTp?.Name?.Trim() ?? string.Empty);
        if (string.IsNullOrEmpty(targetName))
        {
            return orderedByY[0]; // 无目标名称时与老版本一样，点最上一条
        }

        MapChooseCandidate? best = null;
        var bestScore = -1;
        foreach (var candidate in orderedByY)
        {
            var score = GetCandidateNameOverlapScore(candidate.Text, targetName);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (bestScore <= 0 || best == null)
        {
            return orderedByY[0]; // 名称对不上则回退最上一条
        }

        return best;
    }

    /// <summary>
    /// OCR 文字与 tp.json 名称的相似度：OCR 中与名称重复出现的字符个数（无下限）。
    /// </summary>
    private static int GetCandidateNameOverlapScore(string candidateText, string normalizedTargetName)
    {
        var normalizedCandidate = NormalizeCandidateText(candidateText);
        if (string.IsNullOrEmpty(normalizedCandidate) || string.IsNullOrEmpty(normalizedTargetName))
        {
            return 0;
        }

        return normalizedCandidate.Count(ch => normalizedTargetName.Contains(ch));
    }

    private static bool IsMapChooseIconTypeMatch(string iconType, string targetType)
    {
        if (string.IsNullOrEmpty(iconType) || string.IsNullOrEmpty(targetType))
        {
            return false;
        }

        return iconType switch
        {
            "Domain" => targetType is "OneTimeDomain" or "BlessDomain" or "ForgeryDomain" or "MasteryDomain" or "TrounceDomain",
            _ => string.Equals(iconType, targetType, StringComparison.Ordinal)
        };
    }

    private static string GetMapChooseIconFileName(RecognitionObject recognitionObject)
    {
        return (recognitionObject.Name ?? string.Empty).Replace("MapChooseIcon", string.Empty);
    }

    private static string GetMapChooseIconType(string iconFileName)
    {
        return iconFileName switch
        {
            "TeleportWaypoint.png" or "MarkTransPointMoonTower.png" => "TeleportWaypoint",
            "StatueOfTheSeven.png" => "Goddess",
            "Domain.png" or "Domain2.png" => "Domain",
            "ObsidianTotemPole.png" => "NatlanObsidianTotemPole",
            "NodKraiMeetingPoint.png" => "NodKraiMeetingPoint",
            "SnezhnayaMeetingPoint.png" => "SnezhnayaMeetingPoint",
            "Train.png" => "Train",
            "TheCatsTail.png" => "TheCatsTail",
            "StygianOnslaught.png" => "StygianOnslaught",
            "SnezhnayaReputation.png" => "SnezhnayaReputation",
            "FirmamentMnemo.png" => "FirmamentMnemo",
            "FDBook.png" => "FDBook",
            "Alcor.png" => "Alcor",
            "NatlanWq_TKC.png" => "NatlanWq_TKC",
            "OfferingNatlanTemple.png" => "OfferingNatlanTemple",
            "Prison.png" => "Prison",
            "Qunyuge.png" => "Qunyuge",
            "Recluse.png" => "Recluse",
            "ZapolyarnyPalace.png" => "ZapolyarnyPalace",
            _ => iconFileName.Replace(".png", string.Empty)
        };
    }

    private static bool HasSameMapChooseCandidate(List<MapChooseCandidate> candidates, Rect iconRect)
    {
        return candidates.Any(candidate =>
            Math.Abs(candidate.IconRect.X - iconRect.X) <= 6 &&
            Math.Abs(candidate.IconRect.Y - iconRect.Y) <= 6);
    }

    private async Task ClickMapChooseCandidate(ImageRegion imageRegion, MapChooseCandidate candidate)
    {
        // 候选列表有个动画，识别到以后一定要再等一会点击
        var time = _config.QuickTeleportConfig.TeleportListClickDelay;
        await _runtime.Delay(time < 200 ? 200 : time, ct);
        Logger.LogInformation("点击候选列表：{Text}", candidate.Text);
        imageRegion.ClickTo(candidate.ClickRect.X, candidate.ClickRect.Y, candidate.ClickRect.Width, candidate.ClickRect.Height);
        await _runtime.Delay(150, ct);
    }

    private static double GetDistance(double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static string CleanCandidateText(string text)
    {
        return text.Replace(">", string.Empty).Replace("＞", string.Empty).Trim();
    }

    private static string NormalizeCandidateText(string text)
    {
        var cleaned = CleanCandidateText(text);
        return new string(cleaned.Where(ch => !char.IsWhiteSpace(ch) && ch != '-' && ch != '－' && ch != '·').ToArray());
    }

    private static bool IsFinite(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static bool IsTaskStopException(Exception exception)
    {
        return exception is NormalEndException or OperationCanceledException;
    }

    /// <summary>
    /// 给定的映射关系可以表示成 (x, y) 对的形式，其中 x 是输入值，y 是输出值
    ///    1 - 1
    ///  0.8 - 2
    ///  0.6 - 3
    ///  0.4 - 4
    ///  0.2 - 5
    ///    0 - 6
    /// y=−5x+6
    /// </summary>
    /// <param name="region"></param>
    /// <returns></returns>
    public double GetBigMapZoomLevel(ImageRegion region)
    {
        var s = Bv.GetBigMapScale(region);
        // 1~6 的缩放等级
        return (-5 * s) + 6;
    }
}

public class MapPositionNotRecognizedException : Exception
{
    public MapPositionNotRecognizedException(string message) : base(message)
    {
    }

    public MapPositionNotRecognizedException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
