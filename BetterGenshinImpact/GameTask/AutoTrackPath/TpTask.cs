using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.Core.Script.Dependence;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing;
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
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using Fischless.GameCapture;
using BetterGenshinImpact.GameTask.I18n;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

internal sealed class TeleportTargetLocalizationException(string message, Exception? innerException = null)
    : Exception(message, innerException)
{
}

/// <summary>
/// 传送任务
/// </summary>
public class TpTask
{
    private readonly QuickTeleportAssets _assets;
    // 地区列表模板按需加载，避免普通传送路径承担额外的 PNG/Mat 初始化开销。
    private SwitchAreaRegionAssets? _switchAreaRegionAssets;
    private readonly Rect _captureRect = TaskContext.Instance().SystemInfo.ScaleMax1080PCaptureRect;
    private readonly double _zoomOutMax1080PRatio = TaskContext.Instance().SystemInfo.ZoomOutMax1080PRatio;
    private readonly TpConfig _tpConfig = TaskContext.Instance().Config.TpConfig;
    private readonly string _mapMatchingMethod = TaskContext.Instance().Config.PathingConditionConfig.MapMatchingMethod;
    private readonly BlessingOfTheWelkinMoonTask _blessingOfTheWelkinMoonTask = new();

    private readonly CancellationToken ct;
    private readonly string gameLanguage;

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
    private const int DefaultBigMapOpenTimeoutMs = 5000;
    private const int MoonCanonBigMapOpenTimeoutMs = 8000;
    private const int UiRecognitionPollIntervalMs = 80;
    private const int BigMapOpenCheckIntervalMs = UiRecognitionPollIntervalMs;
    private const double TeleportMaxZoomLevel = 6.0;
    private const double TeleportFinalZoomDistanceFactor = 36d;
    private const double MinTeleportZoomLevel = 1.0;
    private const double ExperimentalTeyvatFinalDragZoomCap = 4.0;
    private const double ExperimentalFinalDragZoomMargin = 0.10; // 1080p 滑轨上约 3 像素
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
    private const double MapCenterTargetTolerancePixels = 4d;
    private const double NearbyMapIconPatternMinSearchRadius = 120d;
    private const double NearbyMapIconPatternMaxSearchRadius = 260d;
    private const double NearbyMapIconPatternNeighborDistanceRatio = 1.3d;
    private const double AbsoluteMapIconMaxCorrection = 60d;
    private const int ExperimentalAbsoluteMapIconLimit = 24;
    private const int ExperimentalObservedMapIconLimit = 48;
    private const int ExperimentalAbsoluteMapIconMaxTranslationHypotheses = 16;
    private const double AbsoluteMapIconInlierRadius = 14d;
    private const double AbsoluteMapIconOffsetBucketSize = 4d;
    private const int AbsoluteMapIconMaxTranslationHypotheses = 64;
    private const int AbsoluteMapIconCostScale = 1000;
    private const int AbsoluteMapIconDummyCost = 1_000_000;
    private const int AbsoluteMapIconInvalidCost = 10_000_000;
    private const double AbsoluteMapClickBaseUncertainty = 16d;
    private const double AbsoluteMapClickNeighborErrorRatio = 0.25d;
    private const double NearbyMapIconTemplateThreshold = 0.65d;
    private const int MapChooseCandidateClickRetryCount = 2;
    private const int MapChooseCandidateClickVerificationDelayMs = 600;
    private const int MapChooseCandidateClickVerificationIntervalMs = 100;
    private const double TeleportFinalZoomMinNeighborScreenDistance = 96d;
    private const int TeleportClickableAreaRetryCount = 5;
    private const int TeleportClickableAreaRetryDelayMs = 80;
    private const int BigMapRectRetryIntervalMs = 150;
    private const int MapGroundLayerSwitchTimeoutMs = 3000;
    private const int TeleportPanelMinimumTimeoutMs = 900;
    private const int TeleportPanelInitialDelayMs = 200;
    private const int ExperimentalCandidateRecognitionIntervalMs = 160;
    private const int TeleportConfirmTimeoutMs = 5000;
    private const int SwitchAreaCandidateTimeoutMs = 1500;
    private const int SwitchAreaSelectionTimeoutMs = 600;
    private const int SwitchAreaSelectionMinimumWaitMs = 120;
    private const int SwitchAreaSelectionStableChecks = 2;
    private const int TeleportTimeoutMs = 60_000;
    private const int TeleportLoadingPollIntervalMs = 100;
    private const int TeleportMinimumCompletionMs = 1000;
    private const int TeleportLoadingStableNonUiChecks = 1;
    private const int TeleportCompletionStableMainUiChecks = 1;
    private const int BlessingCheckIntervalMs = 1000;
    private const double MapPositionRecognitionRecoveryZoomStep = 1.0;
    private const double ExperimentalMapLowBrightnessThreshold = 50d;
    private const double SeaOfBygoneErasLowBrightnessThreshold = 32d;
    private static string? s_lastSuccessfulTeleportMapName;
    private static string? s_currentSelectedBigMapName;
    private static readonly IReadOnlySet<string> ExperimentalDragForbiddenIconTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "TeleportWaypoint",
        "Goddess",
        "Domain",
    };
    private double _mapZoomLevelPerWheelNotch = DefaultMapZoomLevelPerWheelNotch;
    private Point2f? _lastAreaSwitchCenterPoint;
    private string? _lastAreaSwitchCenterMapName;
    private Func<int, int, Task<ExperimentalTeleportDrag.DragResult>>? _experimentalDrag;
    private ExperimentalTeleportDrag? _experimentalDragController;
    private ExperimentalTeleportDrag.DragResult _lastExperimentalDragResult;
    private Action? _experimentalDragFailureHandler;
    private Action? _experimentalDragStateResetter;
    private Func<double, double, Task>? _experimentalZoomAdjuster;
    private ExperimentalTeleportUiStateMachine? _experimentalUiStateMachine;
    private Rect? _experimentalBigMapRectCache;
    private string? _experimentalBigMapRectCacheMapName;
    private double? _experimentalZoomLevelCache;
    private GiTpPosition? _experimentalTargetTp;
    private string? _experimentalTargetMapName;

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

    private readonly record struct MapProjectionTransform(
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
        public string? Country { get; init; }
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

        public bool IsReady => View != null;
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

    public TpTask(CancellationToken ct)
    {
        this.ct = ct;
        _assets = QuickTeleportAssets.Get(_captureRect.Width, _captureRect.Height);
        TpTaskParam param = new TpTaskParam();
        this.gameLanguage = param.GameCultureInfo.Name;
    }

    private static RecognitionObject GetQuickTeleportRecognitionObject(string objectName)
    {
        return RecognitionAssets.Get("QuickTeleport", objectName);
    }

    private static RecognitionObject GetQuickTeleportRecognitionObject(string objectName, Region region)
    {
        return RecognitionAssets.Get("QuickTeleport", objectName, region);
    }

    internal bool IsExperimentalTeleportDetails(ImageRegion imageRegion)
    {
        using var teleportButton = imageRegion.Find(GetQuickTeleportRecognitionObject("TeleportButton", imageRegion));
        return teleportButton.IsExist();
    }

    internal bool IsExperimentalTeleportUnavailable(ImageRegion imageRegion)
    {
        using var unavailablePrompt = imageRegion.Find(
            GetQuickTeleportRecognitionObject("TeleportUnavailablePrompt", imageRegion));
        return unavailablePrompt.IsExist();
    }

    internal async Task DismissExperimentalTeleportUnavailablePrompt()
    {
        InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
        await Delay(GetExperimentalOperationDelay(200), ct);
    }

    internal bool HasExperimentalMapMainControls(ImageRegion imageRegion)
    {
        using var mapCloseButton = imageRegion.Find(GetQuickTeleportRecognitionObject("MapCloseButton", imageRegion));
        if (mapCloseButton.IsExist())
        {
            return true;
        }

        using var mapChooseButton = imageRegion.Find(GetQuickTeleportRecognitionObject("MapChoose", imageRegion));
        return mapChooseButton.IsExist();
    }

    internal bool HasExperimentalMapChooseCandidate(ImageRegion imageRegion, GiTpPosition? targetTp)
    {
        return GetPreferredMapChooseCandidate(imageRegion, targetTp) != null;
    }

    internal async Task<bool> TryClickExperimentalMapChooseCandidate(GiTpPosition? targetTp)
    {
        using var imageRegion = CaptureToRectArea();
        var candidate = GetPreferredMapChooseCandidate(imageRegion, targetTp);
        if (candidate == null)
        {
            return false;
        }

        await ClickMapChooseCandidate(imageRegion, candidate);
        return true;
    }

    internal IReadOnlyList<Rect2d> GetExperimentalDragStartForbiddenRects(ImageRegion imageRegion)
    {
        var searchRect = new Rect(0, 0, imageRegion.Width, imageRegion.Height);
        return FindExperimentalDragStartForbiddenRects(imageRegion, searchRect, null);
    }

    internal IReadOnlyList<Rect2d> GetExperimentalDragStartForbiddenRects(
        ImageRegion imageRegion,
        Point2d selectedStart)
    {
        var scaleX = _captureRect.Width / 1920d;
        var scaleY = _captureRect.Height / 1080d;
        return GetExperimentalDragStartForbiddenRects(
            imageRegion,
            new Rect2d(selectedStart.X - 200d * scaleX, selectedStart.Y - 200d * scaleY, 400d * scaleX, 400d * scaleY),
            null);
    }

    private IReadOnlyList<Rect2d> GetExperimentalDragStartForbiddenRects(
        ImageRegion imageRegion,
        Rect2d selectedRegion,
        IDictionary<(int X, int Y, int Width, int Height), IReadOnlyList<NearbyMapIcon>>? iconCache)
    {
        var imageScaleX = imageRegion.Width / Math.Max(1d, _captureRect.Width);
        var imageScaleY = imageRegion.Height / Math.Max(1d, _captureRect.Height);
        var searchRect = new Rect(
                (int)Math.Round(selectedRegion.X * imageScaleX),
                (int)Math.Round(selectedRegion.Y * imageScaleY),
                (int)Math.Round(selectedRegion.Width * imageScaleX),
                (int)Math.Round(selectedRegion.Height * imageScaleY))
            .ClampTo(imageRegion.SrcMat);
        return FindExperimentalDragStartForbiddenRects(imageRegion, searchRect, iconCache);
    }

    private IReadOnlyList<Rect2d> FindExperimentalDragStartForbiddenRects(
        ImageRegion imageRegion,
        Rect searchRect,
        IDictionary<(int X, int Y, int Width, int Height), IReadOnlyList<NearbyMapIcon>>? iconCache)
    {
        if (searchRect.Width <= 0 || searchRect.Height <= 0)
        {
            return [];
        }

        var cacheKey = (searchRect.X, searchRect.Y, searchRect.Width, searchRect.Height);
        IReadOnlyList<NearbyMapIcon> icons;
        if (iconCache is not null && iconCache.TryGetValue(cacheKey, out var cachedIcons))
        {
            icons = cachedIcons;
        }
        else
        {
            icons = GetMapIconsInRect(
                imageRegion,
                searchRect,
                searchRect.X + searchRect.Width / 2d,
                searchRect.Y + searchRect.Height / 2d,
                double.PositiveInfinity,
                ExperimentalDragForbiddenIconTypes);
            if (iconCache is not null)
            {
                iconCache[cacheKey] = icons;
            }
        }
        var scaleX = imageRegion.Width / 1920d;
        var scaleY = imageRegion.Height / 1080d;
        var forbiddenRects = icons
            .Select(icon => new Rect2d(
                icon.CenterX / Math.Max(scaleX, 1e-6d) - 40d,
                icon.CenterY / Math.Max(scaleY, 1e-6d) - 40d,
                80d,
                80d))
            .ToList();

        var formattedRects = string.Join(
            ";",
            forbiddenRects.Select(rect => $"({rect.X:0.0},{rect.Y:0.0},80,80)"));
        LogExperimentalDetailed(
            "实验传送拖动起点图标避让：scope=local search=({SearchX},{SearchY},{SearchWidth},{SearchHeight}) count={Count} rects={Rects}",
            searchRect.X,
            searchRect.Y,
            searchRect.Width,
            searchRect.Height,
            forbiddenRects.Count,
            formattedRects);

        return forbiddenRects;
    }

    internal void OpenExperimentalAreaList()
    {
        GameCaptureRegion.GameRegionClick((rect, scale) => (rect.Width - 160 * scale, rect.Height - 60 * scale));
    }

    internal async Task PressExperimentalTeleportConfirmKey()
    {
        await PressTeleportConfirmKey();
    }

    internal async Task<(double, double)> RunExperimentalTeleport(
        double tpX,
        double tpY,
        string mapName,
        bool force,
        ExperimentalTeleportDrag drag,
        ExperimentalTeleportUiStateMachine uiStateMachine)
    {
        _experimentalDrag = CreateExperimentalDragDelegate(drag);
        _experimentalDragController = drag;
        _lastExperimentalDragResult = default;
        _experimentalZoomAdjuster = drag.AdjustMapZoomLevelAsync;
        _experimentalUiStateMachine = uiStateMachine;
        InvalidateExperimentalMapRecognitionCache();
        try
        {
            return await TpWithRetries(tpX, tpY, mapName, force);
        }
        finally
        {
            _experimentalUiStateMachine = null;
            _experimentalZoomAdjuster = null;
            _experimentalDrag = null;
            _experimentalDragController = null;
            _lastExperimentalDragResult = default;
            _experimentalDragFailureHandler = null;
            _experimentalDragStateResetter = null;
        }
    }

    /// <summary>
    /// 执行只操作大地图的实验性流程，不执行传送点选择和传送确认。
    /// </summary>
    internal async Task RunExperimentalMapOperation(string mapName, Func<Task> operation)
    {
        var drag = new ExperimentalTeleportDrag(_tpConfig, ct);
        var uiStateMachine = new ExperimentalTeleportUiStateMachine(this, _tpConfig, ct);
        _experimentalDrag = CreateExperimentalDragDelegate(drag);
        _experimentalDragController = drag;
        _lastExperimentalDragResult = default;
        _experimentalZoomAdjuster = drag.AdjustMapZoomLevelAsync;
        _experimentalUiStateMachine = uiStateMachine;
        InvalidateExperimentalMapRecognitionCache();
        try
        {
            await uiStateMachine.EnsureMapMainAsync(mapName);
            await operation();
        }
        finally
        {
            _experimentalUiStateMachine = null;
            _experimentalZoomAdjuster = null;
            _experimentalDrag = null;
            _experimentalDragController = null;
            _lastExperimentalDragResult = default;
            _experimentalDragFailureHandler = null;
            _experimentalDragStateResetter = null;
        }
    }

    private Func<int, int, Task<ExperimentalTeleportDrag.DragResult>> CreateExperimentalDragDelegate(
        ExperimentalTeleportDrag drag)
    {
        const int maxAttempts = 3;
        const double failedStartRadius = 40d;
        var failedStartRects = new List<Rect2d>();
        var attemptedStartCandidates = new HashSet<(int X, int Y)>();
        ExperimentalTeleportDrag.DragResult lastResult = default;
        _experimentalDragStateResetter = failedStartRects.Clear;
        _experimentalDragFailureHandler = () =>
        {
            if (!double.IsFinite(lastResult.StartX) ||
                !double.IsFinite(lastResult.StartY) ||
                Math.Abs(lastResult.StartX) + Math.Abs(lastResult.StartY) < 1d)
            {
                return;
            }

            AddExperimentalForbiddenRect(
                failedStartRects,
                new Rect2d(
                    lastResult.StartX - failedStartRadius,
                    lastResult.StartY - failedStartRadius,
                    failedStartRadius * 2d,
                    failedStartRadius * 2d));
            LogExperimentalDetailed(
                "实验传送拖动识别失败，禁用当前起点：start=({StartX:0.0},{StartY:0.0})",
                lastResult.StartX,
                lastResult.StartY);
        };

        return async (x, y) =>
        {
            attemptedStartCandidates.Clear();
            using var imageRegion = CaptureToRectArea();
            var detectedForbiddenStartRects = new List<Rect2d>();
            var localProbeCache = new Dictionary<(int X, int Y, int Width, int Height), IReadOnlyList<NearbyMapIcon>>();
            var fullScanUsed = false;

            IReadOnlyList<Rect2d> ProbeForbiddenStart(Rect2d selectedRegion)
            {
                var discovered = GetExperimentalDragStartForbiddenRects(imageRegion, selectedRegion, localProbeCache);
                foreach (var rect in discovered)
                {
                    AddExperimentalForbiddenRect(detectedForbiddenStartRects, rect);
                }
                return discovered;
            }

            ExperimentalTeleportDrag.DragResult result = default;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var forbiddenStartRects = detectedForbiddenStartRects
                    .Concat(failedStartRects)
                    .ToList();
                result = await drag.DragAsync(
                    x,
                    y,
                    _experimentalTargetTp?.Country,
                    forbiddenStartRects,
                    ProbeForbiddenStart,
                    attemptedStartCandidates);
                lastResult = result;
                if (result.Moved)
                {
                    failedStartRects.Clear();
                    attemptedStartCandidates.Clear();
                    return result;
                }

                if (!double.IsFinite(result.StartX) ||
                    !double.IsFinite(result.StartY) ||
                    Math.Abs(result.StartX) + Math.Abs(result.StartY) < 1d)
                {
                    if (detectedForbiddenStartRects.Count == 0 || fullScanUsed)
                    {
                        break;
                    }

                    fullScanUsed = true;
                    foreach (var rect in GetExperimentalDragStartForbiddenRects(imageRegion))
                    {
                        AddExperimentalForbiddenRect(detectedForbiddenStartRects, rect);
                    }
                    forbiddenStartRects = detectedForbiddenStartRects
                        .Concat(failedStartRects)
                        .ToList();
                    result = await drag.DragAsync(
                        x,
                        y,
                        _experimentalTargetTp?.Country,
                        forbiddenStartRects,
                        attemptedStartCandidates: attemptedStartCandidates);
                    lastResult = result;
                    if (result.Moved)
                    {
                        failedStartRects.Clear();
                        attemptedStartCandidates.Clear();
                        return result;
                    }

                    if (!double.IsFinite(result.StartX) ||
                        !double.IsFinite(result.StartY) ||
                        Math.Abs(result.StartX) + Math.Abs(result.StartY) < 1d)
                    {
                        break;
                    }
                }

                if (attempt >= maxAttempts)
                {
                    break;
                }

                AddExperimentalForbiddenRect(
                    failedStartRects,
                    new Rect2d(
                        result.StartX - failedStartRadius,
                        result.StartY - failedStartRadius,
                        failedStartRadius * 2d,
                        failedStartRadius * 2d));
                LogExperimentalDetailed(
                    "实验传送拖动无效，切换起点重试：attempt={Attempt}/{MaxAttempts} start=({StartX:0.0},{StartY:0.0})",
                    attempt + 1,
                    maxAttempts,
                    result.StartX,
                    result.StartY);
            }

            return result;
        };
    }

    internal async Task OpenExperimentalBigMapUi(string? mapName)
    {
        if (IsInBigMapUi())
        {
            LogExperimentalDetailed("实验传送打开大地图：检测到已处于大地图");
            return;
        }

        InputHub.ReleaseAll();
        await Delay(GetTeleportOperationDelay(20), ct);
        var timeout = GetExperimentalMapOpenTimeoutMilliseconds(mapName);
        var repressInterval = _tpConfig.GetEffectiveExperimentalTeleportMapOpenRepressIntervalMilliseconds();
        var detectionInterval = GetExperimentalStateRecognitionInterval();
        var pressCount = 0;
        var nextPressAt = 0L;
        InputHub.Foreground.SimulateAction(GIActions.OpenMap);
        pressCount++;
        nextPressAt = repressInterval;
        LogExperimentalDetailed("实验传送按 M：press=1");
        var initialDelay = GetExperimentalStateRecognitionInitialDelay();
        // 首次识别前等待地图界面完成渲染；该等待不计入打开地图超时。
        if (initialDelay > 0)
        {
            await Delay(initialDelay, ct);
        }

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeout)
        {
            ct.ThrowIfCancellationRequested();
            using (var capture = CaptureToRectArea())
            {
                if (Bv.IsInBigMapUi(capture))
                {
                    LogExperimentalDetailed("实验传送打开大地图成功：press={PressCount} elapsed={ElapsedMilliseconds}ms", pressCount, stopwatch.ElapsedMilliseconds);
                    return;
                }
            }

            var elapsed = stopwatch.ElapsedMilliseconds;
            if (elapsed >= nextPressAt)
            {
                InputHub.Foreground.SimulateAction(GIActions.OpenMap);
                pressCount++;
                nextPressAt = elapsed + repressInterval;
                LogExperimentalDetailed(
                    "按 M 后 {IntervalMilliseconds}ms 大地图仍未出现，执行第 {PressCount} 次补按",
                    repressInterval,
                    pressCount);

                continue;
            }

            var remaining = (int)Math.Min(
                int.MaxValue,
                Math.Min(nextPressAt, timeout) - elapsed);
            if (remaining > 0)
            {
                await Delay(Math.Min(detectionInterval, remaining), ct);
            }
        }

        throw new TimeoutException($"按 M {pressCount} 次后大地图仍未出现");
    }

    private void LogExperimentalDetailed(string message, params object?[] args)
    {
        if (_tpConfig.IsExperimentalTeleportDetailedLoggingEnabled)
        {
            Logger.LogDebug(message, args);
        }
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
            await new PathExecutor(ct).MoveTo(waypointForTrack);
            InputHub.Foreground.SimulateAction(GIActions.Drop);
        }

        await Delay((int)(_tpConfig.HpRestoreDuration * 1000), ct);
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
        if (_experimentalUiStateMachine is { } experimentalUiStateMachine)
        {
            await experimentalUiStateMachine.EnsureMapMainAsync(mapName ?? MapTypes.Teyvat.ToString());
            return;
        }

        if (_tpConfig.UseExperimentalTeleport)
        {
            await OpenExperimentalBigMapUi(mapName);
            return;
        }

        for (var i = 0; i < retryCount; i++)
        {
            try
            {
                // 打开地图前释放所有按键
                InputHub.ReleaseAll();
                await Delay(GetTeleportOperationDelay(20), ct);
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
    private async Task<(double, double)> TpOnce(
        double tpX,
        double tpY,
        string mapName = "Teyvat",
        bool force = false)
    {
        ClearRememberedAreaSwitchCenterPoint();
        InvalidateExperimentalMapRecognitionCache();

        // 1. 确认在地图界面，并在传送入口统一切回地表图层。
        // 实验模式必须由状态机负责打开地图，才能使用补按 M 与状态轮询逻辑。
        if (_experimentalUiStateMachine is { } experimentalUiStateMachine)
        {
            await experimentalUiStateMachine.EnsureMapMainAsync(mapName);
        }
        else
        {
            await OpenBigMapUi(1, mapName);
        }
        await SwitchToGroundMapLayerIfNeeded();

        var target = ResolveTeleportTarget(tpX, tpY, mapName, force);
        LogTeleportTarget(target);
        _experimentalTargetTp = target.Force ? null : target.TargetTp;
        _experimentalTargetMapName = target.MapName;
        if (_experimentalUiStateMachine is not null)
        {
            await PrepareExperimentalTeleportMap(target);
        }
        else
        {
            await SwitchToTeleportTargetMap(target);
        }
        InvalidateExperimentalMapRecognitionCache();

        var clickView = await PrepareTeleportClickView(target);
        var fallbackCandidate = ClickTeleportTargetMapPoint(target, clickView);
        if (_experimentalUiStateMachine is { } experimentalStateMachine)
        {
            await experimentalStateMachine.ConfirmTeleportAsync(
                target.MapName,
                target.TargetTp,
                fallbackCandidate is { } candidate
                    ? () => ClickAbsoluteMapCandidate(candidate)
                    : null);
            Logger.LogInformation("传送完成");
        }
        else
        {
            await ClickTpPointAfterMapPointSelected(target, fallbackCandidate);
            await WaitForTeleportCompletion();
        }

        s_lastSuccessfulTeleportMapName = target.MapName;
        s_currentSelectedBigMapName = target.MapName;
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

    private async Task PrepareExperimentalTeleportMap(TeleportTargetContext target)
    {
        var switchedMap = await EnsureExperimentalTeleportTargetMap(target);
        if (!string.Equals(target.MapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal))
        {
            return;
        }

        Point2f currentCenter;
        double currentZoom;
        if (switchedMap && TryGetRememberedAreaSwitchCenterPoint(target.MapName, out currentCenter))
        {
            currentZoom = GetCurrentBigMapZoomLevel();
            Logger.LogDebug(
                "实验传送切换大地图后使用国家中心作为当前位置：center=({CenterX:0.0},{CenterY:0.0}) zoom={ZoomLevel:0.00}",
                currentCenter.X,
                currentCenter.Y,
                currentZoom);
        }
        else if (!TryGetExperimentalCurrentMapState(target.MapName, out currentCenter, out currentZoom))
        {
            await Delay(GetTeleportOperationDelay(100), ct);
            if (!TryGetExperimentalCurrentMapState(target.MapName, out currentCenter, out currentZoom))
            {
                // 严格只重试一次当前位置识别。旧的 SwitchRecentlyCountryMap 会再次
                // 读取当前位置，既增加开销，也违背本流程的重试次数约定；此处在无法
                // 获取当前位置时直接依据目标国家（强制坐标则取最近国家）切换。
                var fallbackCountry = target.Country;
                if (string.IsNullOrWhiteSpace(fallbackCountry) &&
                    TryGetNearestCountryCenter(target.X, target.Y, out var nearestCountry, out _))
                {
                    fallbackCountry = nearestCountry;
                }

                Logger.LogDebug(
                    "实验传送当前位置识别失败，跳过第三次识别并回退国家切换：country={Country}",
                    fallbackCountry ?? "未确定");
                if (!string.IsNullOrWhiteSpace(fallbackCountry))
                {
                    await SwitchArea(fallbackCountry);
                }

                return;
            }
        }

        if (CanReachTargetInSingleExperimentalDrag(target, currentCenter, currentZoom))
        {
            Logger.LogDebug("实验传送当前视野一次拖动可达目标，跳过缩放和国家切换");
            return;
        }

        if (TryGetNearestCountryCenter(target.X, target.Y, out var country, out var countryCenter))
        {
            var currentDistance = GetDistance(currentCenter.X, currentCenter.Y, target.X, target.Y);
            var countryDistance = GetDistance(countryCenter.X, countryCenter.Y, target.X, target.Y);
            if (currentDistance - 1000d > countryDistance)
            {
                Logger.LogDebug(
                    "实验传送距离不足，切换到国家中心：country={Country} currentDistance={CurrentDistance:0.0} countryDistance={CountryDistance:0.0}",
                    country,
                    currentDistance,
                    countryDistance);
                await SwitchArea(country);
                currentCenter = countryCenter;
            }
        }

        // 国家切换可能改变地图界面状态，不能复用切换前的缩放缓存。
        InvalidateExperimentalMapRecognitionCache();
        currentZoom = GetCurrentBigMapZoomLevel();
        if (!CanReachTargetInSingleExperimentalDrag(target, currentCenter, currentZoom))
        {
            var widestMapZoom = GetTeleportTravelZoomLevel();
            if (!IsZoomCloseEnough(currentZoom, widestMapZoom))
            {
                Logger.LogDebug("实验传送一次拖动仍不可达，缩放到最小地图：from={CurrentZoom:0.00} to={TargetZoom:0.00}", currentZoom, widestMapZoom);
                await AdjustMapZoomLevel(currentZoom, widestMapZoom);
            }
        }
    }

    private async Task<bool> EnsureExperimentalTeleportTargetMap(TeleportTargetContext target)
    {
        if (string.Equals(s_currentSelectedBigMapName, target.MapName, StringComparison.Ordinal))
        {
            return false;
        }

        Logger.LogDebug(
            "实验传送当前大地图与目标不一致，先切换地图：current={CurrentMap} target={TargetMap}",
            s_currentSelectedBigMapName ?? "未知",
            target.MapName);

        string areaName;
        if (string.Equals(target.MapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal))
        {
            areaName = target.Country ?? string.Empty;
            if (string.IsNullOrWhiteSpace(areaName) &&
                TryGetNearestCountryCenter(target.X, target.Y, out var nearestCountry, out _))
            {
                areaName = nearestCountry;
            }

            if (string.IsNullOrWhiteSpace(areaName))
            {
                throw new InvalidOperationException("无法确定切换到提瓦特大陆时使用的目标国家");
            }
        }
        else
        {
            areaName = MapTypesExtensions.ParseFromName(target.MapName).GetDescription();
        }

        await SwitchArea(areaName);
        InvalidateExperimentalMapRecognitionCache();
        return true;
    }

    private bool TryGetExperimentalCurrentMapState(
        string mapName,
        out Point2f center,
        out double zoomLevel)
    {
        center = default;
        zoomLevel = 0;
        try
        {
            center = GetPositionFromBigMap(mapName);
            zoomLevel = GetCurrentBigMapZoomLevel();
            return center.IsEmpty() == false && IsFinite(zoomLevel) && zoomLevel > 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogDebug("实验传送获取当前地图坐标失败：{Message}", ex.Message);
            return false;
        }
    }

    private bool CanReachTargetInSingleExperimentalDrag(
        TeleportTargetContext target,
        Point2f currentCenter,
        double zoomLevel)
    {
        if (_experimentalDragController is null || !IsFinite(zoomLevel) || zoomLevel <= 0)
        {
            return false;
        }

        var requestedDeltaX = _tpConfig.MapScaleFactor * (target.X - currentCenter.X) / zoomLevel;
        var requestedDeltaY = _tpConfig.MapScaleFactor * (target.Y - currentCenter.Y) / zoomLevel;
        return _experimentalDragController.CanCompleteSingleDrag(requestedDeltaX, requestedDeltaY, target.Country);
    }

    private static bool TryGetNearestCountryCenter(
        double targetX,
        double targetY,
        out string country,
        out Point2f center)
    {
        country = string.Empty;
        center = default;
        var nearestDistance = double.MaxValue;
        foreach (var (name, position) in MapLazyAssets.Get().CountryPositions)
        {
            if (position.Length < 2)
            {
                continue;
            }

            var candidateDistance = GetDistance(position[0], position[1], targetX, targetY);
            if (candidateDistance < nearestDistance)
            {
                nearestDistance = candidateDistance;
                country = name;
                center = new Point2f((float)position[0], (float)position[1]);
            }
        }

        return !string.IsNullOrEmpty(country);
    }

    private static bool ShouldForceSwitchFromIndependentMapToTeyvat()
    {
        return !string.IsNullOrEmpty(s_lastSuccessfulTeleportMapName) &&
               !string.Equals(s_lastSuccessfulTeleportMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal);
    }

    private async Task<TeleportClickView> PrepareTeleportClickView(TeleportTargetContext target)
    {
        return await PrepareTeleportClickView(
            target.MapName,
            target.TargetTp,
            target.X,
            target.Y,
            target.FinalClickZoomLevel);
    }

    private async Task<TeleportClickView> PrepareTeleportClickView(
        string mapName,
        GiTpPosition? targetTp,
        double targetX,
        double targetY,
        double finalZoomLevel)
    {
        var useExperimentalSlider = _experimentalUiStateMachine is not null;
        var targetFinalZoomLevel = ClampTeleportFinalZoomLevel(finalZoomLevel, mapName);
        var dragZoomLevel = useExperimentalSlider
            ? GetExperimentalFinalDragZoomLevel(targetFinalZoomLevel, mapName)
            : targetFinalZoomLevel;
        var moveZoomAdjusted = false;
        var stopAtDisplayZoomLevel = false;
        TeleportClickViewEvaluation? lastEvaluation = null;
        for (var retryCount = 0; retryCount <= TeleportClickableAreaRetryCount; retryCount++)
        {
            using var evaluationCapture = useExperimentalSlider
                ? CaptureToRectArea()
                : null;
            var evaluation = EvaluateTeleportClickView(mapName, targetTp, targetX, targetY, evaluationCapture);
            lastEvaluation = evaluation;
            if (evaluation.View != null)
            {
                if (stopAtDisplayZoomLevel || !ShouldAdjustTeleportFinalZoom(evaluation.View, targetFinalZoomLevel))
                {
                    return evaluation.View;
                }

                if (useExperimentalSlider && retryCount == TeleportClickableAreaRetryCount)
                {
                    throw new InvalidOperationException(
                        $"实验传送最终缩放未达要求：当前={evaluation.View.ZoomLevel:F2}，目标={targetFinalZoomLevel:F2}，滑块目标={dragZoomLevel:F2}，最近邻间距={evaluation.View.NearestNeighborScreenDistance:F1}px");
                }

                if (!IsTeleportClickViewSafeAfterZoom(evaluation.View, dragZoomLevel))
                {
                    await MoveTeleportTargetTowardZoomCenter(evaluation.View);
                    await Delay(GetExperimentalOperationDelay(TeleportClickableAreaRetryDelayMs), ct);
                    continue;
                }

                if (useExperimentalSlider)
                {
                    // 滑块留出落点偏差，下一帧仍按原目标和新的邻点间距判断能否点击。
                    await AdjustMapZoomLevel(evaluation.View.ZoomLevel, dragZoomLevel);
                    continue;
                }

                var adjustedZoomLevel = await AdjustTeleportZoomLevelTo(targetFinalZoomLevel);
                if (!IsZoomCloseEnough(adjustedZoomLevel, targetFinalZoomLevel))
                {
                    if (!IsTeleportPointDisplayZoomLevelReached(adjustedZoomLevel, mapName))
                    {
                        var displayTpPointZoomLevel = GetDisplayTpPointZoomLevel(mapName);
                        Logger.LogWarning(
                            "地图缩放未到传送点显示级别，已跳过点击：zoom={ZoomLevel:0.00} required<={RequiredZoomLevel:0.00}",
                            adjustedZoomLevel,
                            displayTpPointZoomLevel);
                        throw new TpPointNotActivate("地图缩放未到传送点显示级别");
                    }

                    stopAtDisplayZoomLevel = true;
                }

                continue;
            }


            if (retryCount >= TeleportClickableAreaRetryCount)
            {
                Logger.LogWarning(
                    "目标传送点未移动到可点击区域，传送失败：click=({ClickX:0.0},{ClickY:0.0}) radius={Radius:0.0} zoom={ZoomLevel:0.00} reason={Reason}",
                    lastEvaluation?.ClickX ?? 0,
                    lastEvaluation?.ClickY ?? 0,
                    lastEvaluation?.RequiredVisibleRadius ?? 0,
                    lastEvaluation?.ZoomLevel ?? GetCurrentBigMapZoomLevel(),
                    lastEvaluation?.FailureReason ?? "未知");
                throw new Exception("目标传送点位于不可点击区域，传送失败");
            }

            if (!moveZoomAdjusted)
            {
                moveZoomAdjusted = true;
                if (await AdjustInitialTeleportMoveZoomLevel(mapName, targetX, targetY))
                {
                    continue;
                }
            }

            await MoveMapToTeleportClickArea(
                targetX,
                targetY,
                mapName,
                evaluation.RequiredVisibleRadius,
                targetTp?.Country);
            await Delay(GetExperimentalOperationDelay(TeleportClickableAreaRetryDelayMs), ct);
        }

        throw new Exception("目标传送点位于不可点击区域，传送失败");
    }

    private TeleportClickViewEvaluation EvaluateTeleportClickView(
        string mapName,
        GiTpPosition? targetTp,
        double targetX,
        double targetY,
        ImageRegion? imageRegion = null)
    {
        var zoomLevel = imageRegion is null
            ? GetCurrentBigMapZoomLevel()
            : GetBigMapZoomLevel(imageRegion);
        Rect bigMapInAllMapRect;
        try
        {
            if (imageRegion is not null)
            {
                if (!TryGetBigMapRectFromCapture(imageRegion, mapName, out bigMapInAllMapRect))
                {
                    throw new MapPositionNotRecognizedException("大地图范围识别失败");
                }
            }
            else
            {
                bigMapInAllMapRect = GetBigMapRect(mapName);
            }

            if (_experimentalUiStateMachine is not null)
            {
                _experimentalZoomLevelCache = zoomLevel;
                _experimentalBigMapRectCache = bigMapInAllMapRect;
                _experimentalBigMapRectCacheMapName = mapName;
            }
        }
        catch
        {
            return new TeleportClickViewEvaluation
            {
                ZoomLevel = zoomLevel,
                FailureReason = "大地图范围识别失败"
            };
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

        if (!IsGameRegionPointInClickableArea(clickX, clickY, requiredVisibleRadius, targetTp?.Country))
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
                Country = targetTp?.Country,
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
        return IsGameRegionPointInClickableArea(
            predictedClickX,
            predictedClickY,
            predictedRequiredVisibleRadius,
            clickView.Country);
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

        using var clickCapture = CaptureToRectArea();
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

        Logger.LogWarning("目标传送点绝对坐标定位失败：{Reason}", failureReason);
        throw new TpPointNotActivate(failureReason);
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

    private static double GetExperimentalFinalDragZoomLevel(double targetZoomLevel, string mapName)
    {
        var dragZoomLevel = Math.Max(MinTeleportZoomLevel, targetZoomLevel - ExperimentalFinalDragZoomMargin);
        return mapName == nameof(MapTypes.Teyvat)
            ? Math.Min(dragZoomLevel, ExperimentalTeyvatFinalDragZoomCap)
            : dragZoomLevel;
    }

    private double GetCurrentBigMapZoomLevel()
    {
        if (_experimentalUiStateMachine is not null && _experimentalZoomLevelCache is double cachedZoom)
        {
            return cachedZoom;
        }

        using var capture = CaptureToRectArea();
        var zoomLevel = GetBigMapZoomLevel(capture);
        if (_experimentalUiStateMachine is not null)
        {
            _experimentalZoomLevelCache = zoomLevel;
        }

        return zoomLevel;
    }

    private void InvalidateExperimentalMapRecognitionCache()
    {
        if (_experimentalUiStateMachine is null)
        {
            return;
        }

        _experimentalBigMapRectCache = null;
        _experimentalBigMapRectCacheMapName = null;
        _experimentalZoomLevelCache = null;
        _experimentalDragStateResetter?.Invoke();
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
        var timeoutMilliseconds = GetTeleportPanelTimeoutMilliseconds();
        var initialDelayMs = GetTeleportPanelInitialDelayMilliseconds();
        if (initialDelayMs > 0)
        {
            await Delay(initialDelayMs, ct);
        }

        var stopwatch = Stopwatch.StartNew();
        long nextCandidateRecognitionAt = 0;
        for (var i = 0; i == 0 || stopwatch.ElapsedMilliseconds < timeoutMilliseconds; i++)
        {
            if (i > 0)
            {
                await Delay(UiRecognitionPollIntervalMs, ct);
            }

            using var teleportCapture = CaptureToRectArea();
            var allowCandidateRecognition = _experimentalUiStateMachine is null ||
                                            stopwatch.ElapsedMilliseconds >= nextCandidateRecognitionAt;
            var result = await HandleTeleportPanel(teleportCapture, targetTp, allowCandidateRecognition);
            if (_experimentalUiStateMachine is not null && allowCandidateRecognition)
            {
                nextCandidateRecognitionAt = stopwatch.ElapsedMilliseconds + ExperimentalCandidateRecognitionIntervalMs;
            }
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
        }

        return false;
    }

    private void ClickAbsoluteMapCandidate(AbsoluteMapClickCandidate candidate)
    {
        using var clickCapture = CaptureToRectArea();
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

        GiTpPosition? nearestNeighbor = null;
        var nearestDistanceSquared = double.MaxValue;
        foreach (var point in scene.Points)
        {
            if (string.Equals(point.Id, targetTp.Id, StringComparison.Ordinal))
            {
                continue;
            }

            var distanceSquared = Math.Pow(point.X - targetX, 2) + Math.Pow(point.Y - targetY, 2);
            if (distanceSquared < nearestDistanceSquared)
            {
                nearestDistanceSquared = distanceSquared;
                nearestNeighbor = point;
            }
        }

        if (nearestNeighbor == null)
        {
            return double.NaN;
        }

        var (nearClickX, nearClickY) = ConvertToGameRegionPosition(mapName, bigMapInAllMapRect, nearestNeighbor.X, nearestNeighbor.Y);
        return GetDistance(targetClickX, targetClickY, nearClickX, nearClickY);
    }

    private static int GetTeleportPanelTimeoutMilliseconds()
    {
        var delay = TaskContext.Instance().Config.QuickTeleportConfig.WaitTeleportPanelDelay;
        var configuredWait = Math.Clamp(delay <= 0 ? 50 : delay, 50, 300);
        return Math.Max(TeleportPanelMinimumTimeoutMs, configuredWait * 18);
    }

    /// <summary>
    /// 地图点选后，先给右侧传送面板一点弹出时间，再开始检查传送按钮 / 候选列表。
    /// </summary>
    private static int GetTeleportPanelInitialDelayMilliseconds()
    {
        var configuredDelay = TaskContext.Instance().Config.QuickTeleportConfig.WaitTeleportPanelDelay;
        return Math.Max(TeleportPanelInitialDelayMs, Math.Clamp(configuredDelay, 0, 500));
    }

    /// <summary>
    ///     检查传送是否完成，未完成则等待
    /// </summary>
    private async Task WaitForTeleportCompletion()
    {
        var stopwatch = Stopwatch.StartNew();
        var observedLoadingState = false;
        var consecutiveNonUiChecks = 0;
        var consecutiveMainUiChecks = 0;
        long nextBlessingCheckAt = BlessingCheckIntervalMs;
        await Delay(Math.Min(TeleportLoadingPollIntervalMs, TeleportTimeoutMs), ct);
        while (stopwatch.ElapsedMilliseconds < TeleportTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();

            var capture = CaptureToRectArea();
            using var ownedCapture = capture;
            var isInMainUi = Bv.IsInMainUi(capture);

            if (isInMainUi)
            {
                consecutiveNonUiChecks = 0;
                if (observedLoadingState &&
                    stopwatch.ElapsedMilliseconds >= TeleportMinimumCompletionMs &&
                    ++consecutiveMainUiChecks >= TeleportCompletionStableMainUiChecks)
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
                    observedLoadingState = consecutiveNonUiChecks >= TeleportLoadingStableNonUiChecks;
                }
            }
            await Delay(TeleportLoadingPollIntervalMs, ct);

            // 打开大地图期间推送的月卡会在传送之后直接显示，导致检测不到传送完成。
            if (observedLoadingState && !isInMainUi && stopwatch.ElapsedMilliseconds >= nextBlessingCheckAt)
            {
                await _blessingOfTheWelkinMoonTask.Start(ct);
                ct.ThrowIfCancellationRequested();
                nextBlessingCheckAt = stopwatch.ElapsedMilliseconds + BlessingCheckIntervalMs;
            }
        }

        Logger.LogWarning("传送等待超时，换台电脑吧");
    }

    private bool IsGameRegionPointInClickableArea(
        double clickX,
        double clickY,
        double requiredVisibleRadius = 0,
        string? country = null)
    {
        if (_tpConfig.UseExperimentalTeleport)
        {
            return ExperimentalTeleportDrag.IsSafePoint(
                clickX,
                clickY,
                _captureRect.Width,
                _captureRect.Height,
                MapClickSafeMargin + Math.Max(0, requiredVisibleRadius),
                country);
        }

        var safeMargin = MapClickSafeMargin * _zoomOutMax1080PRatio;
        var requiredRadius = Math.Max(0, requiredVisibleRadius);
        var edgeMargin = safeMargin + requiredRadius;

        // 屏蔽左上角 UI 遮挡区域；如果需要识别周围图标，则把目标点周围的可见半径也让出来。
        if (clickX < MapUiForbiddenAreaWidth * _zoomOutMax1080PRatio + requiredRadius
            && clickY < MapUiForbiddenAreaHeight * _zoomOutMax1080PRatio + requiredRadius)
        {
            return false;
        }

        if (clickX < edgeMargin
            || clickY < edgeMargin
            || clickX > _captureRect.Width - edgeMargin
            || clickY > _captureRect.Height - edgeMargin)
        {
            return false;
        }

        return true;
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
        string? country = null)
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
            if (!IsGameRegionPointInClickableArea(clickX, clickY, requiredVisibleRadius, country))
            {
                return false;
            }

            return true;
        }
        catch (Exception)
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
        if (_experimentalUiStateMachine is { } experimentalUiStateMachine)
        {
            await experimentalUiStateMachine.EnsureMapMainAsync(mapName ?? MapTypes.Teyvat.ToString());
            return;
        }

        if (_tpConfig.UseExperimentalTeleport)
        {
            await OpenExperimentalBigMapUi(mapName);
            return;
        }

        // 尝试打开地图失败后，先回到主界面后再次尝试打开地图
        if (!await TryToOpenBigMapUi(mapName))
        {
            await new ReturnMainUiTask().Start(ct);
            await Delay(500, ct);
            if (!await TryToOpenBigMapUi(mapName))
            {
                // 连续两次打不开：常见原因是 4:00 的月卡挡着，或者角色还停在死亡界面
                await _blessingOfTheWelkinMoonTask.Start(ct, ignoreTimeWindow: true);
                using (var ra = CaptureToRectArea())
                {
                    if (Bv.ClickIfInReviveModal(ra))
                    {
                        // 点下去就会被送往最近的锚点，所在地图可能已变。
                        s_lastSuccessfulTeleportMapName = null;

                        if (await Bv.WaitForMainUi(ct))
                        {
                            Logger.LogInformation("复苏完成");
                        }
                        else
                        {
                            Logger.LogWarning("复苏未生效，界面未回到主界面");
                        }
                    }
                }

                if (!await TryToOpenBigMapUi(mapName))
                {
                    throw new RetryException("打开大地图失败，请检查按键绑定中「打开地图」按键设置是否和原神游戏中一致！");
                }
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
        await Delay(100, ct);
        var opened = await WaitForBigMapUiAppear(GetBigMapOpenTimeoutMilliseconds(mapName));
        return opened;
    }

    private bool IsInBigMapUi()
    {
        using var capture = CaptureToRectArea();
        return Bv.IsInBigMapUi(capture);
    }

    private async Task<bool> WaitForBigMapUiAppear(int timeoutMilliseconds)
    {
        var stopwatch = Stopwatch.StartNew();
        await Delay(Math.Min(BigMapOpenCheckIntervalMs, timeoutMilliseconds), ct);
        for (var i = 0; i == 0 || stopwatch.ElapsedMilliseconds < timeoutMilliseconds; i++)
        {
            if (IsInBigMapUi())
            {
                return true;
            }

            await Delay(BigMapOpenCheckIntervalMs, ct);
        }

        return false;
    }


    public async Task<(double, double)> Tp(double tpX, double tpY, string mapName = "Teyvat", bool force = false)
    {
        if (_tpConfig.UseExperimentalTeleport)
        {
            return await ExperimentalTeleportTask.Run(ct, tpX, tpY, mapName, force);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TeleportTimeoutMs);
        try
        {
            return await new TpTask(timeoutCts.Token).TpWithRetries(tpX, tpY, mapName, force);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException($"单次传送超过 {TeleportTimeoutMs / 1000} 秒", e);
        }
    }

    private async Task<(double, double)> TpWithRetries(double tpX, double tpY, string mapName, bool force)
    {
        var unavailablePromptCount = 0;
        for (var i = 0; i < 3; i++)
        {
            try
            {
                return await TpOnce(tpX, tpY, mapName, force);
            }
            catch (ExperimentalTeleportUnavailableException e)
            {
                unavailablePromptCount++;
                await DismissExperimentalTeleportUnavailablePrompt();
                if (unavailablePromptCount >= 3)
                {
                    throw new TpPointNotActivate("传送点可能未开启");
                }

                Logger.LogWarning(
                    "检测到不可传送交互提示，第 {Attempt}/3 次，准备重试：{Message}",
                    unavailablePromptCount,
                    e.Message);
            }
            catch (TeleportPanelNotOpenedException e)
            {
                // 同一视野内点击后未出现面板，重试只会重复点击同一位置。
                
                // 抛出异常按下 ESC 退出大地图，避免影响后续路径追踪任务
                InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                await Delay(300, ct);
                
                throw;
            }
            catch (TpPointNotActivate e)
            {
                // 未激活点位的详情面板会遮挡后续地图操作，重试前先关闭。
                // 最后一次失败也需要执行清理，避免影响脚本组中的下一个任务。
                InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                await Delay(GetExperimentalOperationDelay(300), ct);
                // throw; // 不抛出异常，继续重试
                Logger.LogWarning(e.Message + "  重试");
            }
            catch (Exception e) when (IsTaskStopException(e))
            {
                throw;
            }
            catch (Exception e)
            {
                Logger.LogDebug(e, e.Message);
                Logger.LogWarning("传送异常" + e.Message);
                await Delay(GetExperimentalOperationDelay(300), ct);
            }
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
        await MoveMapToCore(x, y, mapName, finalZoomLevel, true, 0, false);
    }

    internal async Task MoveMapToCentered(double x, double y, string mapName, double finalZoomLevel = 2)
    {
        await MoveMapToCore(x, y, mapName, finalZoomLevel, true, 0, true);
    }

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

        using var clickCapture = CaptureToRectArea();
        clickCapture.ClickTo(clickX, clickY);
    }

    internal async Task ClickMapPointCentered(double x, double y, string mapName)
    {
        await MoveMapToCentered(x, y, mapName);
        if (!TryGetClickableTargetPosition(mapName, x, y, 0, out _, out var clickX, out var clickY))
        {
            throw new Exception($"目标点未移动到地图中心可点击区域：map={mapName}, target=({x:0.##},{y:0.##})");
        }

        using var clickCapture = CaptureToRectArea();
        clickCapture.ClickTo(clickX, clickY);
    }

    private async Task MoveMapToTeleportClickArea(
        double x,
        double y,
        string mapName,
        double requiredVisibleRadius,
        string? country)
    {
        await MoveMapToCore(
            x,
            y,
            mapName,
            MinTeleportZoomLevel,
            false,
            requiredVisibleRadius,
            false,
            country);
    }

    private async Task MoveMapToCore(
        double x,
        double y,
        string mapName,
        double finalZoomLevel,
        bool allowZoom,
        double requiredVisibleRadius,
        bool targetAtCenter,
        string? country = null)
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
            Rect targetBigMapRect;
            if (targetAtCenter)
            {
                if (!TryGetTargetCenterMoveState(
                        mapName,
                        x,
                        y,
                        currentZoomLevel,
                        out targetBigMapRect,
                        out moveState,
                        out _,
                        out _))
                {
                    throw new MapPositionNotRecognizedException("无法计算目标居中位置");
                }
            }
            else
            {
                var targetClickable = TryGetClickableTargetPosition(
                    mapName,
                    x,
                    y,
                    requiredVisibleRadius,
                    out targetBigMapRect,
                    out _,
                    out _,
                    country);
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

                        if (!TryGetClickableTargetPosition(
                                mapName,
                                x,
                                y,
                                requiredVisibleRadius,
                                out _,
                                out _,
                                out _,
                                country))
                        {
                            continue;
                        }
                    }

                    break;
                }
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

            if (targetAtCenter)
            {
                if (!TryGetTargetCenterMoveState(
                        mapName,
                        x,
                        y,
                        currentZoomLevel,
                        out targetBigMapRect,
                        out moveState,
                        out var targetClickX,
                        out var targetClickY))
                {
                    throw new MapPositionNotRecognizedException("无法确认目标居中位置");
                }

                if (IsTargetAtMapCenter(targetClickX, targetClickY))
                {
                    break;
                }
            }
            else
            {
                // 非常接近目标点，不再进一步调整
                if (moveState.MouseDistance < _tpConfig.Tolerance)
                {
                    if (requiredVisibleRadius <= 0 ||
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
            }

            int moveMouseX = (int)Math.Round(moveState.MouseDeltaX) * Math.Sign(moveState.XOffset);
            int moveMouseY = (int)Math.Round(moveState.MouseDeltaY) * Math.Sign(moveState.YOffset);
            // DpiScale 是 Windows 显示缩放倍率，实际拖动和预测必须使用同一口径。
            int effectiveMoveMouseX = GetDisplayScaleAdjustedMouseDelta(moveMouseX);
            int effectiveMoveMouseY = GetDisplayScaleAdjustedMouseDelta(moveMouseY);

            var mouseMoveResult = await MouseMoveMap(effectiveMoveMouseX, effectiveMoveMouseY);
            await Delay(GetExperimentalOperationDelay(30), ct);

            double sentDeltaX = mouseMoveResult.SentDeltaX;
            double sentDeltaY = mouseMoveResult.SentDeltaY;
            double actualCursorDeltaX = mouseMoveResult.ActualDeltaX;
            double actualCursorDeltaY = mouseMoveResult.ActualDeltaY;
            if (_experimentalDragController is { } experimentalDragController &&
                IsExperimentalMapBrightnessLow(mapName))
            {
                var reverseResult = await experimentalDragController.ReverseDragAsync(_lastExperimentalDragResult);
                InvalidateExperimentalMapRecognitionCache();
                await Delay(GetExperimentalOperationDelay(30), ct);

                if (IsExperimentalMapBrightnessLow(mapName))
                {
                    Logger.LogWarning("实验传送反向拖动后地图亮度仍然过低，切换到目标区域中心");
                    var jumpedCenterPoint = await ForceJumpToTargetArea(x, y, mapName);
                    InvalidateExperimentalMapRecognitionCache();
                    currentZoomLevel = GetCurrentBigMapZoomLevel();
                    if (jumpedCenterPoint is { } centerPoint)
                    {
                        ClearRememberedAreaSwitchCenterPoint();
                        moveState = GetMoveMapState(centerPoint, x, y, currentZoomLevel);
                    }
                    else if (!TryGetRecognizedMoveMapState(mapName, x, y, currentZoomLevel, out moveState))
                    {
                        throw new MapPositionNotRecognizedException("地图黑图恢复并切换区域后，仍无法识别当前位置");
                    }

                    exceptionTimes = 0;
                    continue;
                }

                Logger.LogInformation("实验传送反向拖动后地图亮度恢复，继续识别当前位置");
                sentDeltaX += reverseResult.InputDeltaX;
                sentDeltaY += reverseResult.InputDeltaY;
                actualCursorDeltaX += reverseResult.CursorDeltaX;
                actualCursorDeltaY += reverseResult.CursorDeltaY;
            }

            // 推算理论上的移动后坐标 (惯性预测)
            // 实验拖动会回读真实光标位移。优先使用实际位移，避免 DPI 缩放、输入裁剪
            // 或系统鼠标加速导致计划位移与地图实际移动不一致；回读无效时再退回计划值。
            double predictionDeltaX = sentDeltaX;
            double predictionDeltaY = sentDeltaY;
            var actualDeltaDistance = Math.Sqrt(
                actualCursorDeltaX * actualCursorDeltaX +
                actualCursorDeltaY * actualCursorDeltaY);
            if (_experimentalDrag is not null &&
                double.IsFinite(actualDeltaDistance) &&
                actualDeltaDistance >= 2d)
            {
                predictionDeltaX = actualCursorDeltaX;
                predictionDeltaY = actualCursorDeltaY;
            }

            Point2f predictedPoint = moveState.CenterPoint + new Point2f(
                (float)(predictionDeltaX * currentZoomLevel / _tpConfig.MapScaleFactor),
                (float)(predictionDeltaY * currentZoomLevel / _tpConfig.MapScaleFactor));

            try
            {
                var newCenterPoint = GetPositionFromBigMap(mapName, predictedPoint); // 随循环更新的地图中心

                // 计算识别坐标与预测坐标的偏差
                double jumpDistance = Math.Sqrt(Math.Pow(newCenterPoint.X - predictedPoint.X, 2) + Math.Pow(newCenterPoint.Y - predictedPoint.Y, 2));
                double expectedMoveLen = Math.Sqrt(predictionDeltaX * predictionDeltaX + predictionDeltaY * predictionDeltaY) * currentZoomLevel / _tpConfig.MapScaleFactor;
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
                _experimentalDragFailureHandler?.Invoke();
                exceptionTimes++;
                if (exceptionTimes > 5)
                {
                    throw new Exception("多次中心点识别失败或异常，惯性推算失效，重新传送");
                }

                moveState = GetMoveMapState(predictedPoint, x, y, currentZoomLevel);
            }

            if (!targetAtCenter &&
                iteration > 0 &&
                _tpConfig.UseExperimentalTeleport &&
                IsExperimentalTargetSafelyClickable(
                    x,
                    y,
                    moveState.CenterPoint,
                    currentZoomLevel,
                    country))
            {
                Logger.LogDebug("实验传送目标已进入安全点击区，提前结束拖动：iteration={Iteration}", iteration + 1);
                break;
            }
        }
    }

    private bool IsExperimentalTargetSafelyClickable(
        double targetX,
        double targetY,
        Point2f center,
        double zoomLevel,
        string? country)
    {
        if (zoomLevel <= 0)
        {
            return false;
        }

        var clickX = _captureRect.Width / 2d - _tpConfig.MapScaleFactor * (targetX - center.X) / zoomLevel;
        var clickY = _captureRect.Height / 2d - _tpConfig.MapScaleFactor * (targetY - center.Y) / zoomLevel;
        return ExperimentalTeleportDrag.IsSafePoint(
            clickX,
            clickY,
            _captureRect.Width,
            _captureRect.Height,
            ExperimentalTeleportDrag.EarlyStopMargin,
            country);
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

    private bool TryGetTargetCenterMoveState(
        string mapName,
        double targetX,
        double targetY,
        double currentZoomLevel,
        out Rect bigMapInAllMapRect,
        out MapMoveState moveState,
        out double targetClickX,
        out double targetClickY)
    {
        bigMapInAllMapRect = default;
        moveState = default;
        targetClickX = 0;
        targetClickY = 0;
        try
        {
            bigMapInAllMapRect = GetBigMapRect(mapName);
            (targetClickX, targetClickY) = ConvertToGameRegionPosition(
                mapName,
                bigMapInAllMapRect,
                targetX,
                targetY);
            return TryGetMoveStateForTargetScreenPosition(
                mapName,
                bigMapInAllMapRect,
                targetX,
                targetY,
                _captureRect.Width / 2d,
                _captureRect.Height / 2d,
                currentZoomLevel,
                out moveState);
        }
        catch
        {
            return false;
        }
    }

    private bool IsTargetAtMapCenter(double targetClickX, double targetClickY)
    {
        var centerX = _captureRect.Width / 2d;
        var centerY = _captureRect.Height / 2d;
        var tolerance = MapCenterTargetTolerancePixels * _zoomOutMax1080PRatio;
        return Math.Abs(targetClickX - centerX) <= tolerance &&
               Math.Abs(targetClickY - centerY) <= tolerance;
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
        MapMoveState moveState;
        if (TryConsumeLastAreaSwitchCenterPoint(mapName, out var switchedCenterPoint))
        {
            return (GetMoveMapState(switchedCenterPoint, x, y, currentZoomLevel), currentZoomLevel);
        }

        if (_tpConfig.UseExperimentalTeleport &&
            TryGetTeleportPriorMoveMapState(mapName, x, y, currentZoomLevel, out moveState))
        {
            return (moveState, currentZoomLevel);
        }

        if (TryGetRecognizedMoveMapState(mapName, x, y, currentZoomLevel, out moveState))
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

        throw new Exception("初始识别失败且切换区域后依然无效");
    }

    private bool TryGetTeleportPriorMoveMapState(
        string mapName,
        double x,
        double y,
        double currentZoomLevel,
        out MapMoveState moveState)
    {
        moveState = default;
        var (priorX, priorY) = Navigation.GetTpPriorPosition();
        if (!float.IsFinite(priorX) || !float.IsFinite(priorY) || priorX <= 0 || priorY <= 0)
        {
            return false;
        }

        try
        {
            var map = MapManager.GetMap(mapName, _mapMatchingMethod);
            var prior = map.ConvertImageCoordinatesToGenshinMapCoordinates(new Point2f(priorX, priorY));
            if (prior is not Point2f priorGenshin || priorGenshin.IsEmpty())
            {
                return false;
            }

            var centerPoint = GetPositionFromBigMap(mapName, priorGenshin);
            moveState = GetMoveMapState(centerPoint, x, y, currentZoomLevel);
            Logger.LogDebug(
                "实验传送使用独立先验定位大地图中心：prior=({PriorX:0.0},{PriorY:0.0}) center=({CenterX:0.0},{CenterY:0.0})",
                priorGenshin.X,
                priorGenshin.Y,
                centerPoint.X,
                centerPoint.Y);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogDebug("实验传送独立先验定位失败，回退常规识别：{Message}", ex.Message);
            return false;
        }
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

    private static double GetDisplayTpPointZoomLevel(string mapName)
    {
        return string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal)
            ? MoonCanonDisplayTpPointZoomLevel
            : DefaultDisplayTpPointZoomLevel;
    }

    private static int GetBigMapOpenTimeoutMilliseconds(string? mapName)
    {
        return string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal)
            ? MoonCanonBigMapOpenTimeoutMs
            : DefaultBigMapOpenTimeoutMs;
    }

    private int GetExperimentalMapOpenTimeoutMilliseconds(string? mapName)
    {
        var configuredTimeout = _tpConfig.GetEffectiveExperimentalTeleportMapOpenTimeoutMilliseconds();
        var mapRatio = string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal)
            ? MoonCanonBigMapOpenTimeoutMs / (double)DefaultBigMapOpenTimeoutMs
            : 1d;
        var scaledTimeout = configuredTimeout * mapRatio;
        if (!double.IsFinite(scaledTimeout))
        {
            return scaledTimeout > 0 ? int.MaxValue : int.MinValue;
        }

        if (scaledTimeout >= int.MaxValue)
        {
            return int.MaxValue;
        }

        if (scaledTimeout <= int.MinValue)
        {
            return int.MinValue;
        }

        return (int)Math.Round(scaledTimeout);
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
        GameCaptureRegion.GameRegionMove((rect, scale) => (x1 * scale, y1 * scale));
        await Delay(GetTeleportOperationDelay(50), ct);
        GlobalMethod.LeftButtonDown();
        await Delay(GetTeleportOperationDelay(50), ct);
        // GlobalMethod.MoveMouseTo(x2, y2);
        GameCaptureRegion.GameRegionMove((rect, scale) => (x2 * scale, y2 * scale));
        await Delay(GetTeleportOperationDelay(50), ct);
        GlobalMethod.LeftButtonUp();
        await Delay(GetTeleportOperationDelay(50), ct);
        GameCaptureRegion.GameRegionMove((rect, scale) => (rect.Width / 2d, rect.Height / 2d));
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
    public async Task AdjustMapZoomLevel(double zoomLevel, double targetZoomLevel)
    {
        if (_experimentalZoomAdjuster is { } experimentalZoomAdjuster)
        {
            await experimentalZoomAdjuster(zoomLevel, targetZoomLevel);
            InvalidateExperimentalMapRecognitionCache();
            return;
        }

        targetZoomLevel = ClampBigMapZoomLevel(targetZoomLevel);
        zoomLevel = IsFinite(zoomLevel) ? ClampBigMapZoomLevel(zoomLevel) : GetCurrentBigMapZoomLevel();
        var currentZoomLevel = zoomLevel;
        if (IsZoomCloseEnough(currentZoomLevel, targetZoomLevel))
        {
            return;
        }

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
    }

    private async Task<double> ScrollMapZoomAndMeasure(int wheelNotches)
    {
        GameCaptureRegion.GameRegionMove((rect, scale) => (rect.Width / 2d, rect.Height / 2d));
        await Delay(GetTeleportOperationDelay(20), ct);
        var singleWheelNotch = Math.Sign(wheelNotches);
        for (var i = 0; i < Math.Abs(wheelNotches); i++)
        {
            InputHub.Foreground.Mouse.VerticalScroll(singleWheelNotch);
            if (i + 1 < Math.Abs(wheelNotches))
            {
                await Delay(GetTeleportOperationDelay(MapZoomWheelBurstIntervalMs), ct);
            }
        }

        await Delay(GetMapZoomWheelDelay(wheelNotches), ct);
        InvalidateExperimentalMapRecognitionCache();
        var afterZoomLevel = GetCurrentBigMapZoomLevel();
        return afterZoomLevel;
    }

    private int GetMapZoomWheelDelay(int wheelNotches)
    {
        if (_experimentalUiStateMachine is not null)
        {
            return GetExperimentalOperationDelay(100);
        }

        var delay = 90 + Math.Min(120, Math.Abs(wheelNotches) * 8);
        return Math.Max(MapZoomWheelMeasureMinDelayMs, delay);
    }

    private int GetTeleportOperationDelay(int defaultDelayMilliseconds)
    {
        if (_experimentalUiStateMachine != null)
        {
            return GetExperimentalOperationDelay(defaultDelayMilliseconds);
        }

        var scaledDelay = defaultDelayMilliseconds * _tpConfig.TeleportOperationDelayMultiplier;
        return !double.IsFinite(scaledDelay) || scaledDelay >= int.MaxValue
            ? int.MaxValue
            : Math.Max(1, (int)Math.Round(scaledDelay));
    }

    private int GetExperimentalOperationDelay(int defaultDelayMilliseconds)
    {
        if (_experimentalUiStateMachine == null)
        {
            return defaultDelayMilliseconds;
        }

        var scaledDelay = defaultDelayMilliseconds * _tpConfig.TeleportOperationDelayMultiplier;
        return !double.IsFinite(scaledDelay) || scaledDelay >= int.MaxValue
            ? int.MaxValue
            : Math.Max(1, (int)Math.Round(scaledDelay));
    }

    private int GetExperimentalStateRecognitionInterval()
    {
        if (_experimentalUiStateMachine == null)
        {
            return UiRecognitionPollIntervalMs;
        }

        return _tpConfig.GetEffectiveExperimentalTeleportStateRecognitionIntervalMilliseconds();
    }

    private bool IsExperimentalMapBrightnessLow(string mapName)
    {
        using var capture = CaptureToRectArea();
        var brightness = Cv2.Mean(capture.SrcMat).Val0;
        var threshold = string.Equals(mapName, MapTypes.SeaOfBygoneEras.ToString(), StringComparison.Ordinal)
            ? SeaOfBygoneErasLowBrightnessThreshold
            : ExperimentalMapLowBrightnessThreshold;
        LogExperimentalDetailed(
            "实验传送大地图亮度检测：brightness={Brightness:0.0} threshold={Threshold:0.0}",
            brightness,
            threshold);
        return brightness < threshold;
    }

    private int GetExperimentalStateRecognitionInitialDelay()
    {
        if (_experimentalUiStateMachine == null)
        {
            return 0;
        }

        return _tpConfig.GetEffectiveExperimentalTeleportStateRecognitionInitialDelayMilliseconds();
    }

    private int GetExperimentalStateTransitionTimeout(int minimumMilliseconds)
    {
        if (_experimentalUiStateMachine == null)
        {
            return minimumMilliseconds;
        }

        return _tpConfig.GetEffectiveExperimentalTeleportStateTransitionTimeoutMilliseconds();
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

    private static int GetDisplayScaleAdjustedMouseDelta(int pixelDelta)
    {
        double displayScale = TaskContext.Instance().DpiScale;
        return (int)(pixelDelta / displayScale);
    }

    private static (double X, double Y) GetCursorPositionInCapture()
    {
        User32.GetCursorPos(out var cursor);
        var captureRect = TaskContext.Instance().SystemInfo.CaptureAreaRect;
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
        if (_experimentalDrag is { } experimentalDrag)
        {
            _lastExperimentalDragResult = default;
            var result = await experimentalDrag(pixelDeltaX, pixelDeltaY);
            if (!result.Moved)
            {
                throw new MapPositionNotRecognizedException("实验传送拖动未检测到有效鼠标位移");
            }

            _lastExperimentalDragResult = result;
            InvalidateExperimentalMapRecognitionCache();

            return (
                (int)Math.Round(result.InputDeltaX),
                (int)Math.Round(result.InputDeltaY),
                0,
                result.StartX,
                result.StartY,
                result.EndX,
                result.EndY,
                result.CursorDeltaX,
                result.CursorDeltaY);
        }

        // 起点向预期拖动方向的反方向偏移，并保留随机性；位移按可拖动地图区域裁剪。
        double startX = 0;
        double startY = 0;
        double endX = 0;
        double endY = 0;
        int sentDeltaX = 0;
        int sentDeltaY = 0;
        GameCaptureRegion.GameRegionMove((rect, scale) =>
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
            var layerPanel = MapDragGeometry.GetLayerPanel(rect.Width, scale);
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

        double moveMouseLength = Math.Sqrt(sentDeltaX * sentDeltaX + sentDeltaY * sentDeltaY);
        int steps = GetMapDragStepCount(moveMouseLength);
        int[] stepX = GenerateSteps(sentDeltaX, steps);
        int[] stepY = GenerateSteps(sentDeltaY, steps);
        var startCursor = GetCursorPositionInCapture();
        InputHub.Foreground.Mouse.LeftButtonDown();
        int movedX = 0;
        int movedY = 0;
        for (var i = 0; i < steps; i++)
        {
            var i1 = i;
            await Delay(GetTeleportOperationDelay(TpConfig.DefaultTeleportOperationDelayMilliseconds), ct);
            movedX += stepX[i1];
            movedY += stepY[i1];
            if (_tpConfig.MapDragUseRelativeMove)
            {
                GameCaptureRegion.GameRegionMoveBy((_, scale) => (stepX[i1] * scale, stepY[i1] * scale));
            }
            else
            {
                GameCaptureRegion.GameRegionMove((_, scale) => (startX + movedX * scale, startY + movedY * scale));
            }
        }

        await Delay(60, ct);
        InputHub.Foreground.Mouse.LeftButtonUp();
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
        catch
        {
            return null;
        }
    }

    public Rect GetBigMapRect(string mapName)
    {
        if (_experimentalUiStateMachine is not null &&
            _experimentalBigMapRectCache is Rect cachedRect &&
            string.Equals(_experimentalBigMapRectCacheMapName, mapName, StringComparison.Ordinal))
        {
            return cachedRect;
        }

        var rect = new Rect();
        NewRetry.Do(() =>
        {
            // 判断是否在地图界面
            using var ra = CaptureToRectArea();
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
                catch (Exception)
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

        if (_experimentalUiStateMachine is not null)
        {
            _experimentalBigMapRectCache = rect;
            _experimentalBigMapRectCacheMapName = mapName;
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
        using var ra = CaptureToRectArea();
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
        catch (Exception ex)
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
        catch
        {
            return false;
        }
    }

    private bool TryGetBigMapRectFromCapture(
        ImageRegion imageRegion,
        string mapName,
        out Rect bigMapInAllMapRect)
    {
        bigMapInAllMapRect = default;
        using var mapScaleButton = imageRegion.Find(GetQuickTeleportRecognitionObject("MapScaleButton", imageRegion));
        return mapScaleButton.IsExist() && TryGetBigMapRect(imageRegion, mapName, out bigMapInAllMapRect);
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

    private static void RememberSelectedBigMap(string areaName)
    {
        if (MapLazyAssets.Get().CountryPositions.ContainsKey(areaName))
        {
            s_currentSelectedBigMapName = MapTypes.Teyvat.ToString();
            return;
        }

        try
        {
            s_currentSelectedBigMapName = MapTypesExtensions.ParseFromDescription(areaName).ToString();
        }
        catch (ArgumentException)
        {
            // 尘歌壶、千星奇域等不属于路径追踪支持的独立地图，身份按未知处理。
            s_currentSelectedBigMapName = null;
        }
    }

    private void RememberSuccessfulAreaSwitch(string areaName)
    {
        RememberAreaSwitchCenterPoint(areaName);
        RememberSelectedBigMap(areaName);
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

    public async Task<bool> SwitchRecentlyCountryMap(double x, double y, string? forceCountry = null)
    {
        // 识别当前位置
        var minDistance = double.MaxValue;
        var bigMapCenterPointNullable = GetPositionFromBigMapNullable(MapTypes.Teyvat.ToString());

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

    internal async Task SwitchArea(string areaName)
    {
        if (_experimentalUiStateMachine is { } experimentalUiStateMachine)
        {
            await experimentalUiStateMachine.SwitchAreaAsync(areaName, MapTypes.Teyvat.ToString());
            return;
        }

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
            ? GameTextService.Instance.Get(key, gameLanguage)
            : areaName;
    }

    private async Task<bool> TrySwitchArea(string areaName)
    {
        GameCaptureRegion.GameRegionClick((rect, scale) => (rect.Width - 160 * scale, rect.Height - 60 * scale));
        await Delay(50, ct);
        return await TrySelectExperimentalArea(areaName);
    }

    internal async Task<bool> TrySelectExperimentalArea(string areaName)
    {
        var minCountryLocalized = GetAreaGameText(areaName);
        // PR 模板是简体中文文字。其它语言直接走本地化 OCR，避免每轮先做无效模板匹配。
        var canUseSwitchAreaTemplate = string.Equals(minCountryLocalized, areaName, StringComparison.Ordinal);
        var candidatesText = "";
        var isExperimental = _experimentalUiStateMachine != null;
        var candidateTimeout = GetExperimentalStateTransitionTimeout(SwitchAreaCandidateTimeoutMs);
        var initialDelay = isExperimental
            ? GetExperimentalStateRecognitionInitialDelay()
            : Math.Min(GetExperimentalStateRecognitionInterval(), candidateTimeout);
        Stopwatch? stopwatch = isExperimental ? null : Stopwatch.StartNew();
        if (initialDelay > 0)
        {
            await Delay(initialDelay, ct);
        }

        stopwatch ??= Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < candidateTimeout)
        {
            ct.ThrowIfCancellationRequested();
            using var ra = CaptureToRectArea();

            // 模板匹配只针对当前目标地区执行；模板不可用或未命中时保留 OCR 兜底。
            var templateHit = canUseSwitchAreaTemplate
                ? TryMatchSwitchAreaTemplate(ra, areaName)
                : null;
            if (templateHit is { } templateRect)
            {
                ra.ClickTo(templateRect.X, templateRect.Y, templateRect.Width, templateRect.Height);
                await Delay(GetExperimentalOperationDelay(50), ct);
                await WaitForTemplateAreaSelectionApplied(areaName);
                RememberSuccessfulAreaSwitch(areaName);
                Logger.LogInformation("切换到区域（模板匹配）：{Country}", areaName);
                return true;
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
                foreach (var candidate in list)
                {
                    candidate.Dispose();
                }

                await Delay(GetExperimentalOperationDelay(50), ct);
                await WaitForAreaSelectionApplied(areaName, minCountryLocalized, clickedCandidateRect);
                RememberSuccessfulAreaSwitch(areaName);
                Logger.LogInformation("切换到区域：{Country}", areaName);
                return true;
            }

            foreach (var candidate in list)
            {
                candidate.Dispose();
            }

            await Delay(GetExperimentalStateRecognitionInterval(), ct);
        }

        Logger.LogWarning(
            "切换区域失败：{Country}，OCR候选：{Candidates}",
            areaName,
            string.IsNullOrWhiteSpace(candidatesText) ? "无" : candidatesText);
        return false;
    }

    /// <summary>
    /// 地区列表模板匹配。模板或资源缺失时返回 null，由调用方继续走 OCR。
    /// 捕获区域尺寸、素材缺失等可恢复问题不能中断传送流程。
    /// </summary>
    private Rect? TryMatchSwitchAreaTemplate(ImageRegion imageRegion, string areaName)
    {
        try
        {
            _switchAreaRegionAssets ??= SwitchAreaRegionAssets.Get(_captureRect.Width, _captureRect.Height);
            return _switchAreaRegionAssets.MatchInAllCells(imageRegion, areaName);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "地区列表模板匹配不可用，回退 OCR：{Country}", areaName);
            return null;
        }
    }

    /// <summary>
    /// 模板点击后的轻量确认。只重复检测目标模板是否消失，不再执行国家名称 OCR。
    /// 若模板在动画期间始终不可见，则把点击结果交给状态机继续确认/重试。
    /// </summary>
    private async Task WaitForTemplateAreaSelectionApplied(string areaName)
    {
        var selectionTimeout = GetExperimentalStateTransitionTimeout(SwitchAreaSelectionTimeoutMs);
        var selectionMinimumWait = GetExperimentalOperationDelay(SwitchAreaSelectionMinimumWaitMs);
        var initialDelay = GetExperimentalStateRecognitionInitialDelay();
        if (initialDelay > 0)
        {
            await Delay(initialDelay, ct);
        }

        var stopwatch = Stopwatch.StartNew();
        var seenAfterClick = false;
        var consecutiveMissingChecks = 0;
        while (stopwatch.ElapsedMilliseconds < selectionTimeout)
        {
            ct.ThrowIfCancellationRequested();
            using var capture = CaptureToRectArea();
            var stillVisible = TryMatchSwitchAreaTemplate(capture, areaName).HasValue;
            if (stillVisible)
            {
                seenAfterClick = true;
                consecutiveMissingChecks = 0;
            }
            else if (seenAfterClick && stopwatch.ElapsedMilliseconds >= selectionMinimumWait)
            {
                consecutiveMissingChecks++;
                if (consecutiveMissingChecks >= SwitchAreaSelectionStableChecks)
                {
                    return;
                }
            }
            else
            {
                consecutiveMissingChecks = 0;
            }

            await Delay(GetExperimentalStateRecognitionInterval(), ct);
        }

        Logger.LogDebug("模板地区选择确认达到上限：{Country}", areaName);
    }

    private async Task WaitForAreaSelectionApplied(
        string areaName,
        string localizedAreaName,
        Rect clickedCandidateRect)
    {
        var consecutiveMissingChecks = 0;
        var selectionTimeout = GetExperimentalStateTransitionTimeout(SwitchAreaSelectionTimeoutMs);
        var selectionMinimumWait = GetExperimentalOperationDelay(SwitchAreaSelectionMinimumWaitMs);
        var isExperimental = _experimentalUiStateMachine != null;
        var initialDelay = isExperimental
            ? GetExperimentalStateRecognitionInitialDelay()
            : Math.Min(GetExperimentalStateRecognitionInterval(), selectionTimeout);
        Stopwatch? stopwatch = isExperimental ? null : Stopwatch.StartNew();
        if (initialDelay > 0)
        {
            await Delay(initialDelay, ct);
        }

        stopwatch ??= Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < selectionTimeout)
        {
            ct.ThrowIfCancellationRequested();
            using var capture = CaptureToRectArea();
            var candidates = FindSwitchAreaCandidates(capture);
            var clickedCandidateStillVisible = candidates.Any(candidate =>
                IsSwitchAreaCandidateMatch(candidate.Text, localizedAreaName, areaName) &&
                IsSameSwitchAreaCandidatePosition(clickedCandidateRect, candidate));
            foreach (var candidate in candidates)
            {
                candidate.Dispose();
            }

            if (!clickedCandidateStillVisible &&
                stopwatch.ElapsedMilliseconds >= selectionMinimumWait)
            {
                consecutiveMissingChecks++;
                if (consecutiveMissingChecks >= SwitchAreaSelectionStableChecks)
                {
                    return;
                }
            }
            else
            {
                consecutiveMissingChecks = 0;
            }

            await Delay(GetExperimentalStateRecognitionInterval(), ct);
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
        // 实验模式使用独立状态识别轮询，原版保持原有间隔。
        var retryInterval = GetExperimentalStateRecognitionInterval();
        var switchTimeout = GetExperimentalStateTransitionTimeout(MapGroundLayerSwitchTimeoutMs);
        var isExperimental = _experimentalUiStateMachine != null;
        var initialDelay = isExperimental
            ? GetExperimentalStateRecognitionInitialDelay()
            : Math.Min(retryInterval, switchTimeout);
        Stopwatch? stopwatch = isExperimental ? null : Stopwatch.StartNew();
        if (initialDelay > 0)
        {
            await Delay(initialDelay, ct);
        }

        stopwatch ??= Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < switchTimeout)
        {
            using var capture = CaptureToRectArea();
            using var groundButton = capture.Find(
                GetQuickTeleportRecognitionObject("MapUndergroundToGroundButton", capture));
            if (!groundLayerClicked && groundButton.IsExist())
            {
                groundButton.Click();
                capture.MoveTo(capture.Width / 2, capture.Height / 2);
                groundLayerClicked = true;
                await Delay(retryInterval, ct);
                continue;
            }

            using var undergroundButton = capture.Find(
                GetQuickTeleportRecognitionObject("MapUndergroundSwitchButton", capture));
            var isUnderground = undergroundButton.IsExist();

            if (groundLayerClicked)
            {
                if (!isUnderground)
                {
                    return;
                }

                await Delay(retryInterval, ct);
                continue;
            }

            if (!isUnderground)
            {
                if (!layerSwitchClicked && stopwatch.ElapsedMilliseconds >= retryInterval * 2)
                {
                    return;
                }

                await Delay(retryInterval, ct);
                continue;
            }

            if (!layerSwitchClicked)
            {
                undergroundButton.Click();
                capture.MoveTo(capture.Width / 2, capture.Height / 2);
                layerSwitchClicked = true;
                await Delay(retryInterval, ct);
                continue;
            }

            await Delay(retryInterval, ct);
        }

        Logger.LogWarning("切换到地表地图后校验超时");
        throw new TimeoutException("切换到地表地图后校验超时");
    }

    private async Task<TeleportPanelResult> HandleTeleportPanel(
        ImageRegion imageRegion,
        GiTpPosition? targetTp,
        bool allowCandidateRecognition = true)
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
        if (!allowCandidateRecognition)
        {
            return TeleportPanelResult.Waiting;
        }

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

            using var retryCapture = CaptureToRectArea();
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
        var stopwatch = Stopwatch.StartNew();
        long nextCandidateVerificationAt = MapChooseCandidateClickVerificationDelayMs;
        for (var i = 0; i == 0 || stopwatch.ElapsedMilliseconds < TeleportConfirmTimeoutMs; i++)
        {
            await Delay(GetExperimentalStateRecognitionInterval(), ct);

            var screen = CaptureToRectArea();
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

            if (stopwatch.ElapsedMilliseconds >= nextCandidateVerificationAt)
            {
                // 同一截图识别一次即可；列表仍在则点击未生效（点了未激活项或点空）。
                if (GetPreferredMapChooseCandidate(screen, targetTp) != null)
                {
                    return TeleportPanelResult.RetryPoint;
                }

                nextCandidateVerificationAt = stopwatch.ElapsedMilliseconds +
                                              MapChooseCandidateClickVerificationIntervalMs;
            }
        }

        return TeleportPanelResult.RetryPoint;
    }

    private async Task PressTeleportConfirmKey()
    {
        InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_F);
        await Delay(GetExperimentalOperationDelay(30), ct);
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
            var iconRects = MatchTemplateHelper.MatchOnePicForOnePic(searchGrey, template, null, threshold);
            foreach (var relativeIconRect in iconRects)
            {
                var rect = new Rect(
                    searchRect.X + relativeIconRect.X,
                    searchRect.Y + relativeIconRect.Y,
                    relativeIconRect.Width,
                    relativeIconRect.Height);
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
        var safeMargin = MapClickSafeMargin * _zoomOutMax1080PRatio;
        if (x < safeMargin ||
            y < safeMargin ||
            x > width - safeMargin ||
            y > height - safeMargin)
        {
            return false;
        }

        return !(x < MapUiForbiddenAreaWidth * _zoomOutMax1080PRatio && y < MapUiForbiddenAreaHeight * _zoomOutMax1080PRatio);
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
        var allExpectedIcons = GetVisibleExpectedMapIcons(target.MapName, clickView.BigMapInAllMapRect);
        var expectedIcons = allExpectedIcons;
        if (_experimentalUiStateMachine is not null && expectedIcons.Count > ExperimentalAbsoluteMapIconLimit)
        {
            expectedIcons = expectedIcons
                .OrderBy(icon => GetDistance(icon.ScreenX, icon.ScreenY, clickView.ClickX, clickView.ClickY))
                .Take(ExperimentalAbsoluteMapIconLimit)
                .ToList();
        }

        var observedIcons = GetVisibleMapIcons(
            imageRegion,
            clickView.ClickX,
            clickView.ClickY,
            expectedIcons);
        if (_experimentalUiStateMachine is not null && observedIcons.Count > ExperimentalObservedMapIconLimit)
        {
            observedIcons = observedIcons
                .OrderBy(icon => icon.DistanceToTarget)
                .Take(ExperimentalObservedMapIconLimit)
                .ToList();
        }

        var alignment = EstimateAbsoluteMapIconAlignment(expectedIcons, observedIcons);
        if (_experimentalUiStateMachine is not null &&
            expectedIcons.Count > 0 &&
            alignment.Pairs.Count == 0)
        {
            var allowedIconTypes = expectedIcons
                .Concat(allExpectedIcons)
                .SelectMany(icon => icon.IconTypes)
                .ToHashSet(StringComparer.Ordinal);
            observedIcons = GetMapIconsInRect(
                imageRegion,
                new Rect(0, 0, imageRegion.Width, imageRegion.Height),
                clickView.ClickX,
                clickView.ClickY,
                double.PositiveInfinity,
                allowedIconTypes);
            if (observedIcons.Count > ExperimentalObservedMapIconLimit)
            {
                observedIcons = observedIcons
                    .OrderBy(icon => icon.DistanceToTarget)
                    .Take(ExperimentalObservedMapIconLimit)
                    .ToList();
            }

            alignment = EstimateAbsoluteMapIconAlignment(expectedIcons, observedIcons);
        }

        (clickX, clickY) = alignment.Transform.Apply(clickView.ClickX, clickView.ClickY);

        var uncertainty = GetAbsoluteMapClickUncertainty(alignment);
        var targetCorrection = GetDistance(clickView.ClickX, clickView.ClickY, clickX, clickY);
        var maxAllowedUncertainty = IsFinite(clickView.NearestNeighborScreenDistance) &&
                                    clickView.NearestNeighborScreenDistance > 0
            ? Math.Max(8d * _zoomOutMax1080PRatio,
                clickView.NearestNeighborScreenDistance * AbsoluteMapClickNeighborErrorRatio)
            : double.PositiveInfinity;

        if (!IsGameRegionPointInClickableArea(
                clickX,
                clickY,
                clickView.RequiredVisibleRadius,
                clickView.Country))
        {
            failureReason = "校正后的目标坐标不在可点击区域";
            failure = AbsoluteMapClickFailure.OutsideClickableArea;
        }
        else if (uncertainty > maxAllowedUncertainty)
        {
            failureReason = $"地图定位精度不足：uncertainty={uncertainty:0.0}, allowed={maxAllowedUncertainty:0.0}";
            failure = AbsoluteMapClickFailure.InsufficientPrecision;
        }
        else if (targetCorrection > maxAllowedUncertainty)
        {
            failureReason = $"地图校正量超过相邻点安全距离：correction={targetCorrection:0.0}, allowed={maxAllowedUncertainty:0.0}";
            failure = AbsoluteMapClickFailure.NeighborSafetyDistance;
        }
        else
        {
            failureReason = string.Empty;
            failure = AbsoluteMapClickFailure.None;
        }

        return failureReason.Length == 0;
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

        if (_experimentalUiStateMachine is null || expectedIcons.Count == 0)
        {
            return GetMapIconsInRect(
                imageRegion,
                new Rect(0, 0, imageRegion.Width, imageRegion.Height),
                targetX,
                targetY,
                double.PositiveInfinity,
                allowedIconTypes);
        }

        var searchRadius = AbsoluteMapIconMaxCorrection * _zoomOutMax1080PRatio;
        var localResult = new List<NearbyMapIcon>();
        foreach (var expected in expectedIcons)
        {
            var searchRect = new Rect(
                (int)Math.Round(expected.ScreenX - searchRadius),
                (int)Math.Round(expected.ScreenY - searchRadius),
                (int)Math.Round(searchRadius * 2),
                (int)Math.Round(searchRadius * 2))
                .ClampTo(imageRegion.SrcMat);
            if (searchRect.Width <= 0 || searchRect.Height <= 0)
            {
                continue;
            }

            foreach (var icon in GetMapIconsInRect(
                         imageRegion,
                         searchRect,
                         targetX,
                         targetY,
                         double.PositiveInfinity,
                         allowedIconTypes))
            {
                AddNearbyMapIcon(localResult, icon);
            }
        }

        return localResult
            .OrderBy(icon => icon.CenterY)
            .ThenBy(icon => icon.CenterX)
            .ToList();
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
        if (_experimentalUiStateMachine is not null &&
            hypotheses.Count > ExperimentalAbsoluteMapIconMaxTranslationHypotheses)
        {
            hypotheses = hypotheses
                .Take(ExperimentalAbsoluteMapIconMaxTranslationHypotheses)
                .ToList();
        }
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

    private static void AddExperimentalForbiddenRect(List<Rect2d> rects, Rect2d candidate)
    {
        if (candidate.Width <= 0d || candidate.Height <= 0d)
        {
            return;
        }

        const double mergeMargin = 4d;
        for (var i = rects.Count - 1; i >= 0; i--)
        {
            var existing = rects[i];
            var overlaps = candidate.X <= existing.X + existing.Width + mergeMargin &&
                           candidate.X + candidate.Width + mergeMargin >= existing.X &&
                           candidate.Y <= existing.Y + existing.Height + mergeMargin &&
                           candidate.Y + candidate.Height + mergeMargin >= existing.Y;
            if (!overlaps)
            {
                continue;
            }

            var left = Math.Min(existing.X, candidate.X);
            var top = Math.Min(existing.Y, candidate.Y);
            var right = Math.Max(existing.X + existing.Width, candidate.X + candidate.Width);
            var bottom = Math.Max(existing.Y + existing.Height, candidate.Y + candidate.Height);
            rects[i] = new Rect2d(left, top, right - left, bottom - top);
            return;
        }

        rects.Add(candidate);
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
        var isHdrCapture = TaskContext.Instance().Config.CaptureMode == nameof(CaptureModes.WindowsGraphicsCaptureHdr);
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
        var clickPreparationDelay = _experimentalUiStateMachine is not null
            ? GetExperimentalOperationDelay(200)
            : Math.Max(200, TaskContext.Instance().Config.QuickTeleportConfig.TeleportListClickDelay);
        await Delay(clickPreparationDelay, ct);
        Logger.LogInformation("点击候选列表：{Text}", candidate.Text);
        imageRegion.ClickTo(candidate.ClickRect.X, candidate.ClickRect.Y, candidate.ClickRect.Width, candidate.ClickRect.Height);
        await Delay(GetExperimentalOperationDelay(150), ct);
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
