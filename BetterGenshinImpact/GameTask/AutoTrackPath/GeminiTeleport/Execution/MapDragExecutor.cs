using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;

namespace BetterGI.Plugin.GeminiTeleport;

internal readonly record struct DragLocateResult(
    bool Found,
    Point2f Center,
    bool UsedDeadReckon,
    Rect VerifiedRect = default,
    DynamicBigMapOcclusions? Occlusions = null,
    bool UsedWarm = false,
    bool UsedLocal = false,
    bool Retried = false);

internal sealed record DragStepOutcome(
    bool Succeeded,
    bool ZeroMoveDetected,
    bool BlockedByPopup,
    Point2f NewCenter,
    double ExpectedWorldDist,
    double ActualWorldDist,
    double Ratio,
    double Cosine,
    Point2d Start1080P,
    bool UsedDeadReckon = false,
    Rect VerifiedRect = default,
    DynamicBigMapOcclusions? Occlusions = null,
    bool SkippedLocateBeforePostZoom = false);

/// <summary>
/// 大地图单段拖动执行器：
/// 1. 数学投影避让当前视图内所有传送点图标，杜绝压中图标导致的拖动失效；
/// 2. 仿射死区阻尼模型（actualPx = slope * (intentPx - deadzone)）分图/分缩放档精确补偿并 EMA 自校准斜率；
/// 3. 按操作档位执行分步拖动与刹车，按识别档位在刹车期间并行停稳与 SIFT/Rect 定位；
/// 4. 常规画布使用 12 点采样，海面和黑雾使用 48 点采样确认运动和停稳。
/// </summary>
internal sealed class MapDragExecutor
{
    internal enum DragSettleStatus { Settled, TimedOut, NoMotion }
    internal enum DragLocationStatus { Located, NoMotion, DeadReckon, Missing, Anomaly }

    internal const int MapSamplePointCount = 12;
    internal const int LowContrastSamplePointCount = 48;
    private const int LowContrastRange = 30;
    internal const double HighZoomThreshold = 5.2;
    internal const int MoveStepDivisorPx = 40;
    internal const int MaxMoveSteps = 40;
    private const int LongDragThresholdPx = 950;

    private const double DefaultLowZoomSlope = 0.94;
    private const double DefaultLowZoomDeadzonePx = 63.0;
    private const double DefaultHighZoomSlope = 1.00;
    private const double DefaultHighZoomDeadzonePx = 63.0;
    private const double DefaultNonTeyvatSlope = 0.96;
    private const double DefaultNonTeyvatDeadzonePx = 63.0;

    private static readonly object EfficiencyLock = new();
    private static readonly Dictionary<string, double> MapSlopeRatios = new(StringComparer.Ordinal);

    private readonly GeminiRuntime _runtime;
    private readonly double _effectiveMapScaleFactor;
    private readonly GeminiTeleportSettings _settings;
    private readonly GeminiTeleportAssets _assets;
    private readonly string _mapMatchingMethod;
    private readonly ILogger _logger;
    private readonly CancellationToken _ct;
    private readonly GeminiDelayProfile _delays;

    public MapDragExecutor(
        GeminiRuntime runtime,
        double effectiveMapScaleFactor,
        GeminiTeleportSettings settings,
        GeminiDelayProfile delays,
        GeminiTeleportAssets assets,
        string mapMatchingMethod,
        ILogger logger,
        CancellationToken ct)
    {
        _runtime = runtime;
        _effectiveMapScaleFactor = effectiveMapScaleFactor;
        _settings = settings;
        _assets = assets;
        _mapMatchingMethod = mapMatchingMethod;
        _logger = logger;
        _ct = ct;
        _delays = delays;
    }

    public static double CurrentEfficiencyRatio => GetEfficiencyRatio(MapTypes.Teyvat.ToString());

    internal static bool IsHighZoomDrag(double zoomLevel) => zoomLevel >= HighZoomThreshold;

    public static double GetEfficiencyRatio(string mapName, double zoomLevel = 4.4)
        => GetDragPhysics(mapName, zoomLevel).Slope;

    public static (double Slope, double DeadzonePx) GetDragPhysics(string mapName, double zoomLevel = 4.4)
    {
        var (key, defaultSlope, deadzonePx, _, _) = GetPhysicsProfile(mapName, zoomLevel);
        lock (EfficiencyLock)
        {
            double slope = !string.IsNullOrEmpty(key) && MapSlopeRatios.TryGetValue(key, out double ratio)
                ? ratio
                : defaultSlope;
            return (slope, deadzonePx);
        }
    }

    private static (string Key, double DefaultSlope, double DeadzonePx, double MinClamp, double MaxClamp) GetPhysicsProfile(
        string mapName,
        double zoomLevel)
    {
        if (string.Equals(mapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal))
        {
            return IsHighZoomDrag(zoomLevel)
                ? ("Teyvat:high", DefaultHighZoomSlope, DefaultHighZoomDeadzonePx, 0.86, 1.12)
                : ("Teyvat", DefaultLowZoomSlope, DefaultLowZoomDeadzonePx, 0.78, 1.08);
        }

        if (string.Equals(mapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal))
        {
            if (zoomLevel < 1.5)
            {
                return ("MoonCanon:low", 1.00, 60.6, 0.80, 1.12);
            }

            if (zoomLevel < 4.9)
            {
                return ("MoonCanon:mid", 0.68, 60.6, 0.55, 0.85);
            }

            return ("MoonCanon:high", 0.73, 62.0, 0.58, 0.90);
        }

        return (mapName, DefaultNonTeyvatSlope, DefaultNonTeyvatDeadzonePx, 0.65, 1.10);
    }

    public async Task<DragStepOutcome> ExecuteDragStepAsync(
        int iteration,
        string mapName,
        string? country,
        Point2f currentCenter,
        double currentZoom,
        double needWorldDx,
        double needWorldDy,
        IReadOnlyList<Point2d> failedStarts1080P,
        Func<string, Point2f, double, double, double, bool, bool, ImageRegion?, DragLocateResult> locateCenterWithPrior,
        TeleportProbeSession? probe = null,
        Point2f? finalTargetWorld = null,
        bool canDeadReckon = false,
        bool preferRectOnEnd = false,
        DynamicBigMapOcclusions? currentOcclusions = null,
        Func<Point2f, DynamicBigMapOcclusions, bool>? canSkipLocateBeforePostZoom = null,
        bool isUndergroundDarkened = false)
    {
        bool isTeyvatMap = string.Equals(mapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal);
        double effectiveZoom = TeleportClickSafeZone.GetEffectiveZoom(mapName, currentZoom);

        // 1. 折算 1080p 屏幕位移，按仿射死区模型 compensatedLen = needLen / slope + deadzone 补偿起手静摩擦死区与滑动斜率
        double needDx1080 = _effectiveMapScaleFactor * needWorldDx / effectiveZoom;
        double needDy1080 = _effectiveMapScaleFactor * needWorldDy / effectiveZoom;
        double needLen1080 = Math.Sqrt(needDx1080 * needDx1080 + needDy1080 * needDy1080);
        var (slope, deadzonePx) = GetDragPhysics(mapName, currentZoom);
        double compensatedLen1080 = needLen1080 > 1e-3 ? needLen1080 / slope + deadzonePx : 0;
        double compFactor = needLen1080 > 1e-3 ? compensatedLen1080 / needLen1080 : 1.0;
        double compensatedDx1080 = needDx1080 * compFactor;
        double compensatedDy1080 = needDy1080 * compFactor;

        // 2. 纯数学投影当前视野内传送点图标为避让禁区
        IReadOnlyList<Point2d> iconCenters = [];
        if (MapLazyAssets.Get().ScenesDic.TryGetValue(mapName, out var sceneInfo))
        {
            iconCenters = DragRunwayPlanner.ProjectVisibleIconsTo1080P(
                sceneInfo.Points,
                currentCenter,
                currentZoom,
                _effectiveMapScaleFactor,
                mapName);
        }

        var (realRect, dragBounds) = GetCurrentWindowAndDragBounds();

        var runway = DragRunwayPlanner.SelectBestDragRunway(
            compensatedDx1080,
            compensatedDy1080,
            country,
            iconCenters,
            failedStarts1080P,
            realRect,
            dragBounds,
            _runtime.SystemInfo.ZoomOutMax1080PRatio,
            dpiAmplify: 1.0,
            allowRandomizeTopCandidates: true,
            allowDragOutsideWindow: _settings.AllowDragOutsideWindow,
            dynamicOcclusions: TeleportClickSafeZone.IsStandard16By9(realRect.Width, realRect.Height) ? currentOcclusions : null,
            useConservativeFallbackWhenNoOcclusions: true);

        if (!runway.Found)
        {
            return new DragStepOutcome(false, true, false, currentCenter, 0, 0, 0, 1, new Point2d(960, 540),
                Occlusions: currentOcclusions);
        }

        double dragDx1080 = runway.ClampedDx1080;
        double dragDy1080 = runway.ClampedDy1080;
        double dragLenPx = Math.Sqrt(dragDx1080 * dragDx1080 + dragDy1080 * dragDy1080);
        int steps = Math.Clamp((int)(dragLenPx / MoveStepDivisorPx), 3, MaxMoveSteps);

        var startPt = new Point2d(runway.StartX1080, runway.StartY1080);

        // 3. 按仿射物理模型预计算预期新中心与局部搜索先验半径
        double rawExpectedWorldDx = dragDx1080 * effectiveZoom / _effectiveMapScaleFactor;
        double rawExpectedWorldDy = dragDy1080 * effectiveZoom / _effectiveMapScaleFactor;
        double rawExpectedWorldDist = Math.Sqrt(rawExpectedWorldDx * rawExpectedWorldDx + rawExpectedWorldDy * rawExpectedWorldDy);
        double predActualPx = Math.Max(dragLenPx * 0.25, (dragLenPx - deadzonePx) * slope);
        double predScale = dragLenPx > 1e-3 ? Math.Min(1.05, predActualPx / dragLenPx) : 0.0;
        var predictedCenter = currentCenter + new Point2f(
            (float)(rawExpectedWorldDx * predScale),
            (float)(rawExpectedWorldDy * predScale));
        double priorRadius = Math.Clamp(rawExpectedWorldDist * 1.5 + 450, 450, 2200);

        // 4. 极速稳妥按住拖动并在左键按住刹车期间同步完成画面停稳 + 定位/Rect 获取
        bool blockedByPopup = false;
        bool midCheckZeroMove = false;
        bool noMotionAfterDrag = false;
        bool isMouseDown = false;
        DragLocateResult locateResult = default;
        bool allowDeadReckonNow = false;
        bool lowContrastLanding = false;

        int stepInterval = _delays.DragStepIntervalMs;
        int preHold = _delays.DragPreHoldMs;
        int step0Hold = _delays.DragStep0HoldMs;

        async Task DismissBlockingPopupAsync()
        {
            blockedByPopup = true;
            _runtime.ReleaseLeft();
            isMouseDown = false;
            await PreciseDelayHelper.DelayAsync(_runtime, _delays.WhitePanelDismissDelayMs, _ct);

            using var frame = _runtime.CaptureToRectArea();
            using var scale = frame.Find(_assets.MapScaleButtonRo);
            using var close = frame.Find(_assets.MapCloseButtonWhiteRo);
            if (scale.IsExist() && close.IsExist())
            {
                _logger.LogWarning("[GeminiDrag] 检测到弹层遮挡拖动，按 ESC 关闭后重试");
                _runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
                await PreciseDelayHelper.DelayAsync(_runtime, _delays.PopupDismissAfterEscDelayMs, _ct);
            }
        }

        long dragStart = Stopwatch.GetTimestamp();
        double beforeBrakeMs = 0, movingMs = 0, settleMs = 0, locateMs = 0;
        bool settledOnce = false;
        MoveTo1080P(startPt.X, startPt.Y, realRect);
        await PreciseDelayHelper.DelayAsync(_runtime, preHold, _ct);

        Vec3b[] sampleBefore = new Vec3b[MapSamplePointCount];
        Vec3b[] sampleMid = new Vec3b[MapSamplePointCount];
        bool hasSample = false;
        bool lowContrast = false;
        bool motionUnknown = false;
        bool motionDetected = false;
        int motionThreshold = MapSampleThreshold(3, isUndergroundDarkened);
        int settleThreshold = MapSampleThreshold(2, isUndergroundDarkened);

        try
        {
            _runtime.PressLeft();
            isMouseDown = true;
            await PreciseDelayHelper.DelayAsync(_runtime, preHold, _ct);

            using (var snapBefore = _runtime.CaptureToRectArea())
            {
                hasSample = TryCaptureCentralMapSamples(snapBefore.SrcMat, sampleBefore);
                lowContrast = hasSample && IsMapSampleFlat(sampleBefore, LowContrastRange);
                if (lowContrast)
                {
                    sampleBefore = new Vec3b[LowContrastSamplePointCount];
                    sampleMid = new Vec3b[LowContrastSamplePointCount];
                    hasSample = TryCaptureLowContrastMapSamples(snapBefore.SrcMat, sampleBefore);
                    motionUnknown = hasSample && IsSampleRangeWithin(sampleBefore, LowContrastSamplePointCount, 2);
                }
            }

            double[] stepWeights = GenerateCosineStepWeights(steps);
            double accRatio = 0;
            bool midChecked = false;

            for (int i = 0; i < steps; i++)
            {
                _ct.ThrowIfCancellationRequested();
                accRatio = i == steps - 1 ? 1.0 : accRatio + stepWeights[i];
                double curX = startPt.X + dragDx1080 * accRatio;
                double curY = startPt.Y + dragDy1080 * accRatio;
                long moveStart = Stopwatch.GetTimestamp();
                MoveTo1080P(curX, curY, realRect);

                if (i == 0)
                {
                    // 首步保持和中途画面检查是固定开销，不能随拖动距离一起放大。
                    movingMs += Stopwatch.GetElapsedTime(moveStart).TotalMilliseconds;
                    await PreciseDelayHelper.DelayAsync(_runtime, step0Hold, _ct);
                    moveStart = Stopwatch.GetTimestamp();
                }

                await PreciseDelayHelper.DelayAsync(_runtime, stepInterval, _ct);
                movingMs += Stopwatch.GetElapsedTime(moveStart).TotalMilliseconds;

                if (!midChecked && hasSample && steps > 3 && i >= steps / 2)
                {
                    midChecked = true;
                    using var snapMid = _runtime.CaptureToRectArea();
                    if (TryCaptureDragSamples(snapMid.SrcMat, sampleMid, lowContrast)
                        && (lowContrast
                            ? !DidLowContrastMapMove(sampleBefore, sampleMid, isUndergroundDarkened)
                            : AreMapSamplesClose(sampleMid, sampleBefore, settleThreshold)))
                    {
                        using var scaleBtn = snapMid.Find(_assets.MapScaleButtonRo);
                        using var escBtn = snapMid.Find(_assets.MapCloseButtonWhiteRo);
                        if (scaleBtn.IsExist() && escBtn.IsExist())
                        {
                            await DismissBlockingPopupAsync();
                            break;
                        }
                        else if (!lowContrast && dragLenPx >= 120 && stepInterval > 6)
                        {
                            midCheckZeroMove = true;
                            break;
                        }
                    }
                }
            }

            if (!blockedByPopup && !midCheckZeroMove)
            {
                long dragEndTick = Stopwatch.GetTimestamp();
                beforeBrakeMs = Stopwatch.GetElapsedTime(dragStart, dragEndTick).TotalMilliseconds;
                bool isLongDrag = dragLenPx > LongDragThresholdPx;
                bool isHighZoom = IsHighZoomDrag(currentZoom);
                int dragMinSettleMs = _delays.GetDragMinSettleMs(isLongDrag, isHighZoom);
                int dragStableTimeoutMs = _delays.GetDragStableTimeoutMs(isLongDrag, isHighZoom);
                var settledSamples = new Vec3b[sampleBefore.Length];
                var (settleStatus, settledFrame, hasSettledSamples, moved) = await WaitDragSettleAsync(
                    hasSample ? sampleBefore : null,
                    expectMotion: !motionUnknown && (lowContrast || rawExpectedWorldDist > 180 || canDeadReckon),
                    minSettleMs: dragMinSettleMs,
                    stableTimeoutMs: dragStableTimeoutMs,
                    settledSamplesOut: settledSamples,
                    lowContrast: lowContrast,
                    isUndergroundDarkened: isUndergroundDarkened);

                using var stableFrame = settledFrame;
                settleMs = Stopwatch.GetElapsedTime(dragEndTick).TotalMilliseconds;
                settledOnce = settleStatus == DragSettleStatus.Settled;
                motionDetected = moved && (lowContrast || (hasSettledSamples
                    && DidMapMoveBetweenSamples(sampleBefore, settledSamples, motionThreshold)));
                if (settleStatus == DragSettleStatus.NoMotion)
                {
                    noMotionAfterDrag = true;
                    midCheckZeroMove = true;
                }
                else
                {
                    if (canSkipLocateBeforePostZoom is not null && stableFrame is not null
                        && ShouldSkipPostZoomLocate(settleStatus, motionDetected && hasSettledSamples,
                            lowContrast || IsMapSampleFlat(settledSamples, LowContrastRange), predictedTargetIsSafe: true)
                        && IsClearDragLanding(stableFrame))
                    {
                        var occlusions = BigMapDynamicOcclusionDetector.DetectFrame(stableFrame.SrcMat);
                        if (occlusions is not null && canSkipLocateBeforePostZoom(predictedCenter, occlusions))
                        {
                            await HoldBrakeAsync(dragEndTick);
                            probe?.RecordDrag();
                            return new DragStepOutcome(true, false, false, predictedCenter, rawExpectedWorldDist,
                                0, 0, 1.0, startPt, Occlusions: occlusions, SkippedLocateBeforePostZoom: true);
                        }
                    }

                    double strictOneNnMaxDist = Math.Max(220.0, rawExpectedWorldDist * 0.25);
                    double remainingWorld = finalTargetWorld is Point2f target
                        ? predictedCenter.DistanceTo(target) : double.PositiveInfinity;
                    double remAfterPredPx = remainingWorld * _effectiveMapScaleFactor / effectiveZoom;
                    allowDeadReckonNow = CanUseBlindDrag(canDeadReckon, isUndergroundDarkened,
                        motionDetected || motionUnknown, finalTargetWorld.HasValue, remAfterPredPx, remainingWorld);
                    if (allowDeadReckonNow)
                    {
                        using var freshFrame = stableFrame is null ? _runtime.CaptureToRectArea() : null;
                        using var popupClose = (stableFrame ?? freshFrame!).Find(_assets.MapCloseButtonWhiteRo);
                        if (popupClose.IsExist())
                        {
                            await DismissBlockingPopupAsync();
                            probe?.RecordDrag();
                            return new DragStepOutcome(false, true, true, currentCenter, rawExpectedWorldDist,
                                0, 0, 1.0, startPt);
                        }
                    }

                    bool requestRect = !allowDeadReckonNow && (preferRectOnEnd || remAfterPredPx < 1150.0);

                    long locateStart = Stopwatch.GetTimestamp();
                    locateResult = locateCenterWithPrior(
                        mapName,
                        predictedCenter,
                        priorRadius,
                        currentZoom,
                        strictOneNnMaxDist,
                        allowDeadReckonNow,
                        requestRect,
                        stableFrame);
                    locateMs = Stopwatch.GetElapsedTime(locateStart).TotalMilliseconds;

                    if ((!isUndergroundDarkened || locateResult.Found)
                        && !locateResult.UsedDeadReckon && hasSettledSamples)
                    {
                        Vec3b[] postLocateSamples = sampleMid;
                        bool mapMoved = false;
                        try
                        {
                            using var snapAfterLocate = _runtime.CaptureToRectArea();
                            mapMoved = TryCaptureDragSamples(snapAfterLocate.SrcMat, postLocateSamples, lowContrast)
                                       && (lowContrast
                                           ? DidLowContrastMapMove(settledSamples, postLocateSamples, isUndergroundDarkened)
                                           : DidMapMoveBetweenSamples(settledSamples, postLocateSamples, motionThreshold));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
                        {
                            _logger.LogDebug("[GeminiDrag] 定位后画布复检异常: {Msg}", ex.Message);
                        }

                        if (mapMoved)
                        {
                            settledOnce = false;
                            _logger.LogDebug(
                                "[GeminiDrag] 定位期间画布仍在移动，等待彻底停稳后重定位");
                            var (_, retryFrame, _, _) = await WaitDragSettleAsync(
                                sampleBefore: null,
                                expectMotion: false,
                                minSettleMs: _delays.DragMinSettleShortMs,
                                stableTimeoutMs: dragStableTimeoutMs,
                                settledSamplesOut: settledSamples,
                                initialPrevSamples: postLocateSamples,
                                lowContrast: lowContrast,
                                isUndergroundDarkened: isUndergroundDarkened);
                            using var stableRetryFrame = retryFrame;
                            locateResult = locateCenterWithPrior(
                                mapName,
                                predictedCenter,
                                priorRadius,
                                currentZoom,
                                strictOneNnMaxDist,
                                allowDeadReckonNow,
                                requestRect,
                                stableRetryFrame);
                        }
                    }

                    lowContrastLanding = hasSettledSamples
                        ? IsSampleRangeWithin(settledSamples, settledSamples.Length, LowContrastRange)
                        : lowContrast;

                    await HoldBrakeAsync(dragEndTick);
                }
            }
        }
        finally
        {
            if (isMouseDown)
            {
                _runtime.ReleaseLeft();
                isMouseDown = false;
            }
        }

        if (blockedByPopup || midCheckZeroMove)
        {
            if (noMotionAfterDrag)
            {
                _logger.LogWarning(
                    "[GeminiDrag] 拖后画面无变化（{Samples}点采样未动），跳过识别并拉黑起点({SX:0},{SY:0})重选跑道",
                    sampleBefore.Length, startPt.X, startPt.Y);
            }

            probe?.RecordDrag();

            return new DragStepOutcome(
                false,
                true,
                blockedByPopup,
                currentCenter,
                dragLenPx * effectiveZoom / _effectiveMapScaleFactor,
                0,
                0,
                1.0,
                startPt);
        }

        // 计算实测位移；定位器返回的预测值也由此处统一判定能否采信。
        var recognizedCenter = locateResult.Center;
        double actualDx = recognizedCenter.X - currentCenter.X;
        double actualDy = recognizedCenter.Y - currentCenter.Y;
        double actualWorldDist = Math.Sqrt(actualDx * actualDx + actualDy * actualDy);
        double ratio = rawExpectedWorldDist > 1e-3 ? actualWorldDist / rawExpectedWorldDist : 0;
        double cosine = (rawExpectedWorldDist <= 1 || actualWorldDist <= 1)
            ? 1.0
            : (rawExpectedWorldDx * actualDx + rawExpectedWorldDy * actualDy) / (rawExpectedWorldDist * actualWorldDist);
        double jumpFromPred = recognizedCenter.DistanceTo(predictedCenter);
        var locationStatus = ClassifyDragLocation(locateResult, allowDeadReckonNow, isTeyvatMap, lowContrastLanding,
            rawExpectedWorldDist, actualWorldDist, ratio, cosine, jumpFromPred);
        if (locationStatus == DragLocationStatus.DeadReckon)
        {
            double deadDist = predictedCenter.DistanceTo(currentCenter);
            double deadRatio = rawExpectedWorldDist > 1e-3 ? deadDist / rawExpectedWorldDist : 0;
            probe?.RecordDrag();
            _logger.LogDebug(
                "[GeminiDrag] 单段定位未通过，采信预测中心(found={Found},dist={Dist:0},ratio={Ratio:0.00},cos={Cos:0.00})",
                locateResult.Found && !locateResult.UsedDeadReckon, jumpFromPred, ratio, cosine);

            return new DragStepOutcome(
                true,
                false,
                false,
                predictedCenter,
                rawExpectedWorldDist,
                deadDist,
                deadRatio,
                1.0,
                startPt,
                UsedDeadReckon: true,
                Occlusions: locateResult.Occlusions);
        }

        if (locationStatus == DragLocationStatus.NoMotion)
        {
            _logger.LogWarning(
                "[GeminiDrag] 拖动未生效（实测位移 {Actual:0}, ratio={Ratio:0.000}, 期望 {Exp:0}），拉黑起点({SX:0},{SY:0})重选跑道",
                actualWorldDist, ratio, rawExpectedWorldDist, startPt.X, startPt.Y);

            probe?.RecordDrag();

            return new DragStepOutcome(
                false,
                true,
                false,
                actualWorldDist >= 35 ? recognizedCenter : currentCenter,
                rawExpectedWorldDist,
                actualWorldDist,
                ratio,
                cosine,
                startPt,
                Occlusions: locateResult.Occlusions);
        }

        if (locationStatus != DragLocationStatus.Located)
        {
            probe?.RecordDrag();
            throw new MapPositionNotRecognizedException(locationStatus == DragLocationStatus.Missing
                ? "大地图特征点匹配识别位置失败"
                : $"拖动后定位坐标异常跳跃(dist={jumpFromPred:0}, ratio={ratio:0.00}, cos={cosine:0.00})");
        }

        if (settledOnce && !locateResult.Retried)
        {
            _runtime.Calibration.RecordDrag(beforeBrakeMs, movingMs, settleMs, steps);
            if (locateResult.UsedWarm || locateResult.UsedLocal)
            {
                _runtime.Calibration.RecordLocalLocate(locateMs);
            }
        }

        // 8. 正常有效移动：分地图与缩放档 EMA 自校准仿射斜率
        var (effKey, defaultSlope, dzPx, minClamp, maxClamp) = GetPhysicsProfile(mapName, currentZoom);
        if (!string.IsNullOrEmpty(effKey) && dragLenPx >= dzPx + 120.0 && cosine >= 0.88)
        {
            double actualPx = actualWorldDist * _effectiveMapScaleFactor / effectiveZoom;
            double measuredSlope = actualPx / Math.Max(80.0, dragLenPx - dzPx);
            if (measuredSlope >= minClamp && measuredSlope <= maxClamp)
            {
                lock (EfficiencyLock)
                {
                    bool hasPrior = MapSlopeRatios.TryGetValue(effKey, out double cur);
                    double alpha = !hasPrior && dragLenPx > 350.0 ? 0.50 : 0.25;
                    double baseSlope = hasPrior ? cur : defaultSlope;
                    MapSlopeRatios[effKey] = Math.Clamp(baseSlope * (1.0 - alpha) + measuredSlope * alpha, minClamp, maxClamp);
                }
            }
        }

        probe?.RecordDrag();
        _logger.LogDebug(
            "[GeminiDrag] step={Iter} zoom={Zoom:0.00} start=({Sx:0},{Sy:0}) needPx={Need:0} dragPx={Drag:0}/{MaxR:0} actualW={ActW:0} ratio={Ratio:0.00} cos={Cos:0.00}",
            iteration + 1,
            currentZoom,
            startPt.X,
            startPt.Y,
            needLen1080,
            dragLenPx,
            runway.MaxAvailableRunwayPx1080,
            actualWorldDist,
            ratio,
            cosine);

        return new DragStepOutcome(
            true,
            false,
            false,
            recognizedCenter,
            rawExpectedWorldDist,
            actualWorldDist,
            ratio,
            cosine,
            startPt,
            UsedDeadReckon: false,
            VerifiedRect: locateResult.VerifiedRect,
            Occlusions: locateResult.Occlusions);
    }

    internal static bool CanUseBlindDrag(bool canDeadReckon, bool isUndergroundDarkened, bool movedOrUnknown,
        bool hasTarget, double remainingPx, double remainingWorld)
        => canDeadReckon && !isUndergroundDarkened && movedOrUnknown && hasTarget
            && remainingPx >= 350 && remainingWorld > 450;

    internal static DragLocationStatus ClassifyDragLocation(DragLocateResult result, bool allowDeadReckon,
        bool isTeyvatMap, bool lowContrast, double expectedDist, double actualDist, double ratio, double cosine, double jumpFromPred)
    {
        if (!result.Found || result.UsedDeadReckon)
        {
            return allowDeadReckon ? DragLocationStatus.DeadReckon : DragLocationStatus.Missing;
        }

        if ((actualDist < 35 && expectedDist > 180) || (expectedDist > 600 && ratio < 0.05 && actualDist < 120))
        {
            return DragLocationStatus.NoMotion;
        }

        if (result.UsedLocal && !lowContrast && ratio < 0.48 && cosine > 0.30)
        {
            return DragLocationStatus.Located;
        }

        double maxJumpDist = Math.Max(350, expectedDist * (isTeyvatMap ? 0.45 : 0.85));
        double maxRatio = isTeyvatMap ? 1.25 : 1.65;
        bool isAnomaly = jumpFromPred > maxJumpDist
            || (expectedDist > 600 && (ratio > maxRatio || (actualDist > 120 && cosine < 0.65)));
        return !isAnomaly ? DragLocationStatus.Located
            : allowDeadReckon ? DragLocationStatus.DeadReckon : DragLocationStatus.Anomaly;
    }

    internal static bool ShouldSkipPostZoomLocate(
        DragSettleStatus status, bool confirmedMotion, bool sampleIsFlat, bool predictedTargetIsSafe)
        => status == DragSettleStatus.Settled && confirmedMotion && !sampleIsFlat && predictedTargetIsSafe;

    private bool IsClearDragLanding(ImageRegion frame)
    {
        using var mapClose = frame.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", frame));
        using var whiteClose = frame.Find(_assets.MapCloseButtonWhiteRo);
        using var teleportButton = frame.Find(_assets.TeleportButtonRo);
        var mean = Cv2.Mean(frame.SrcMat);
        double brightness = 0.114 * mean.Val0 + 0.587 * mean.Val1 + 0.299 * mean.Val2;
        return mapClose.IsExist() && !whiteClose.IsExist() && !teleportButton.IsExist() && brightness >= 36;
    }

    private Task HoldBrakeAsync(long dragEndTick)
    {
        int remaining = (int)Math.Ceiling(_delays.DragMinBrakeHoldMs - Stopwatch.GetElapsedTime(dragEndTick).TotalMilliseconds);
        return remaining > 0 ? PreciseDelayHelper.DelayAsync(_runtime, remaining, _ct) : Task.CompletedTask;
    }

    private static double[] GenerateCosineStepWeights(int steps)
    {
        var weights = new double[steps];
        double sum = 0;
        for (int i = 0; i < steps; i++)
        {
            weights[i] = Math.Cos(i * Math.PI / (2.0 * steps));
            sum += weights[i];
        }

        for (int i = 0; i < steps; i++)
        {
            weights[i] /= sum;
        }

        return weights;
    }

    public DynamicBigMapOcclusions? CaptureCurrentOcclusions(int captureWidth, int captureHeight)
    {
        if (!TeleportClickSafeZone.IsStandard16By9(captureWidth, captureHeight))
        {
            return null;
        }

        try
        {
            using var frame = _runtime.CaptureToRectArea();
            using var scaleButton = frame.Find(_assets.MapScaleButtonRo);
            return scaleButton.IsExist() ? BigMapDynamicOcclusionDetector.DetectFrame(frame.SrcMat) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            _logger.LogDebug("[GeminiDrag] 读取动态遮挡帧失败: {Msg}", ex.Message);
            return null;
        }
    }

    public (RECT CaptureRect, RECT? DragBoundsRect) GetCurrentWindowAndDragBounds()
    {
        var realRect = GetRealCaptureRect();
        var dragBounds = GetEffectiveDragBounds(realRect);
        return (realRect, dragBounds);
    }

    private RECT GetRealCaptureRect()
    {
        var rect = SystemControl.GetCaptureRect(_runtime.Window.Handle);
        return rect.Width > 0 && rect.Height > 0 ? rect : _runtime.SystemInfo.CaptureAreaRect;
    }

    private RECT? GetEffectiveDragBounds(RECT realRect)
    {
        var hMon = User32.MonitorFromWindow(_runtime.Window.Handle, User32.MonitorFlags.MONITOR_DEFAULTTONEAREST);
        var mi = new User32.MONITORINFO { cbSize = (uint)Marshal.SizeOf<User32.MONITORINFO>() };
        if (!User32.GetMonitorInfo(hMon, ref mi))
        {
            return null;
        }

        return DragRunwayPlanner.ComputeEffectiveDragBounds(realRect, mi.rcMonitor, mi.rcWork);
    }

    private void MoveTo1080P(double x1080, double y1080, RECT realRect)
    {
        double realScaleX = Math.Max(1e-6, realRect.Width / 1920.0);
        double realScaleY = Math.Max(1e-6, realRect.Height / 1080.0);
        double desktopX = realRect.X + x1080 * realScaleX;
        double desktopY = realRect.Y + y1080 * realScaleY;

        var area = PrimaryScreen.WorkingArea;
        double absX = desktopX * 65535.0 / Math.Max(1, area.Width);
        double absY = desktopY * 65535.0 / Math.Max(1, area.Height);
        _runtime.Input.Foreground.Mouse.MoveMouseTo(absX, absY);
    }

    internal static bool TryCaptureCentralMapSamples(Mat srcMat, Span<Vec3b> dst)
    {
        if (srcMat is null || srcMat.Empty() || srcMat.Cols < 200 || srcMat.Rows < 200 || dst.Length < MapSamplePointCount)
        {
            return false;
        }

        int x0 = (int)(srcMat.Cols * 0.20);
        int x1 = (int)(srcMat.Cols * 0.40);
        int x2 = (int)(srcMat.Cols * 0.60);
        int x3 = (int)(srcMat.Cols * 0.80);
        int y0 = (int)(srcMat.Rows * 0.28);
        int y1 = (int)(srcMat.Rows * 0.50);
        int y2 = (int)(srcMat.Rows * 0.72);

        dst[0] = srcMat.At<Vec3b>(y0, x0);
        dst[1] = srcMat.At<Vec3b>(y0, x1);
        dst[2] = srcMat.At<Vec3b>(y0, x2);
        dst[3] = srcMat.At<Vec3b>(y0, x3);
        dst[4] = srcMat.At<Vec3b>(y1, x0);
        dst[5] = srcMat.At<Vec3b>(y1, x1);
        dst[6] = srcMat.At<Vec3b>(y1, x2);
        dst[7] = srcMat.At<Vec3b>(y1, x3);
        dst[8] = srcMat.At<Vec3b>(y2, x0);
        dst[9] = srcMat.At<Vec3b>(y2, x1);
        dst[10] = srcMat.At<Vec3b>(y2, x2);
        dst[11] = srcMat.At<Vec3b>(y2, x3);
        return true;
    }

    // 暗化后的色差约为地表的三分之一，至少容许一档量化误差。
    internal static int MapSampleThreshold(int groundThreshold, bool isUndergroundDarkened)
        => isUndergroundDarkened ? Math.Max(1, (int)(groundThreshold / UndergroundMapPositioning.BrightenGain)) : groundThreshold;

    internal static bool TryCaptureLowContrastMapSamples(Mat srcMat, Span<Vec3b> dst)
    {
        if (srcMat is null || srcMat.Empty() || srcMat.Cols < 200 || srcMat.Rows < 200 || dst.Length < LowContrastSamplePointCount)
        {
            return false;
        }

        const int columns = 8;
        const int rows = 6;
        for (int row = 0; row < rows; row++)
        {
            int y = (int)(srcMat.Rows * (0.22 + row * (0.56 / (rows - 1))));
            for (int col = 0; col < columns; col++)
            {
                int x = (int)(srcMat.Cols * (0.20 + col * (0.60 / (columns - 1))));
                dst[row * columns + col] = srcMat.At<Vec3b>(y, x);
            }
        }

        return true;
    }

    private static bool TryCaptureDragSamples(Mat frame, Span<Vec3b> dst, bool lowContrast)
        => lowContrast ? TryCaptureLowContrastMapSamples(frame, dst) : TryCaptureCentralMapSamples(frame, dst);

    internal static bool DidLowContrastMapMove(ReadOnlySpan<Vec3b> before, ReadOnlySpan<Vec3b> after, bool isUndergroundDarkened)
        => before.Length >= LowContrastSamplePointCount && after.Length >= LowContrastSamplePointCount
            && CountCloseSamples(before, after, MapSampleThreshold(2, isUndergroundDarkened), LowContrastSamplePointCount) <= 36;

    internal static bool IsLowContrastMapStable(ReadOnlySpan<Vec3b> before, ReadOnlySpan<Vec3b> after)
        => CountCloseSamples(before, after, 2, LowContrastSamplePointCount) >= 46;

    internal static bool IsMapSampleFlat(ReadOnlySpan<Vec3b> samples, int maxRange = 10)
        => IsSampleRangeWithin(samples, MapSamplePointCount, maxRange);

    internal static bool IsSampleRangeWithin(ReadOnlySpan<Vec3b> samples, int count, int maxRange)
    {
        if (samples.Length < count)
        {
            return false;
        }

        byte min0 = 255, min1 = 255, min2 = 255;
        byte max0 = 0, max1 = 0, max2 = 0;
        for (int i = 0; i < count; i++)
        {
            var s = samples[i];
            if (s.Item0 < min0) min0 = s.Item0;
            if (s.Item0 > max0) max0 = s.Item0;
            if (s.Item1 < min1) min1 = s.Item1;
            if (s.Item1 > max1) max1 = s.Item1;
            if (s.Item2 < min2) min2 = s.Item2;
            if (s.Item2 > max2) max2 = s.Item2;
        }

        return max0 - min0 <= maxRange
               && max1 - min1 <= maxRange
               && max2 - min2 <= maxRange;
    }

    internal static bool AreMapSamplesClose(ReadOnlySpan<Vec3b> a, ReadOnlySpan<Vec3b> b, int maxChannelDiff)
        => CountCloseMapSamples(a, b, maxChannelDiff) == MapSamplePointCount;

    internal static bool DidMapMoveBetweenSamples(
        ReadOnlySpan<Vec3b> before,
        ReadOnlySpan<Vec3b> after,
        int maxChannelDiff = 3,
        int maxCloseSamplesForMotion = 9)
        => before.Length >= MapSamplePointCount
           && after.Length >= MapSamplePointCount
           && CountCloseMapSamples(before, after, maxChannelDiff) <= maxCloseSamplesForMotion;

    internal static int CountCloseMapSamples(ReadOnlySpan<Vec3b> a, ReadOnlySpan<Vec3b> b, int maxChannelDiff)
        => CountCloseSamples(a, b, maxChannelDiff, MapSamplePointCount);

    private static int CountCloseSamples(ReadOnlySpan<Vec3b> a, ReadOnlySpan<Vec3b> b, int maxChannelDiff, int count)
    {
        if (a.Length < count || b.Length < count)
        {
            return 0;
        }

        int closeCount = 0;
        for (int i = 0; i < count; i++)
        {
            if (Math.Abs(a[i].Item0 - b[i].Item0) <= maxChannelDiff
                && Math.Abs(a[i].Item1 - b[i].Item1) <= maxChannelDiff
                && Math.Abs(a[i].Item2 - b[i].Item2) <= maxChannelDiff)
            {
                closeCount++;
            }
        }

        return closeCount;
    }

    private async Task<(DragSettleStatus Status, ImageRegion? Frame, bool HasSamples, bool Moved)> WaitDragSettleAsync(
        Vec3b[]? sampleBefore,
        bool expectMotion,
        int minSettleMs,
        int stableTimeoutMs,
        Vec3b[] settledSamplesOut,
        Vec3b[]? initialPrevSamples = null,
        bool lowContrast = false,
        bool isUndergroundDarkened = false)
    {
        int motionThreshold = MapSampleThreshold(3, isUndergroundDarkened);
        int settleThreshold = MapSampleThreshold(2, isUndergroundDarkened);
        long lastMotionTick = Stopwatch.GetTimestamp();
        int sampleCount = lowContrast ? LowContrastSamplePointCount : MapSamplePointCount;
        var curSamples = new Vec3b[sampleCount];
        var prevSamples = new Vec3b[sampleCount];
        bool hasPrev = false;
        if (initialPrevSamples is not null && initialPrevSamples.Length >= sampleCount)
        {
            Array.Copy(initialPrevSamples, prevSamples, sampleCount);
            hasPrev = true;
        }

        // 阶段 A：确认拖动已真实触发画面滚动，避免快拖结束首帧尚未刷新就被判稳定
        bool motionDetected = false;
        if (expectMotion && sampleBefore is not null)
        {
            long motionDeadline = Environment.TickCount64 + _delays.DragMotionWaitMs;
            while (Environment.TickCount64 < motionDeadline)
            {
                _ct.ThrowIfCancellationRequested();
                try
                {
                    using var ra = _runtime.CaptureToRectArea();
                    if (TryCaptureDragSamples(ra.SrcMat, curSamples, lowContrast)
                        && (lowContrast
                            ? DidLowContrastMapMove(sampleBefore, curSamples, isUndergroundDarkened)
                            : !AreMapSamplesClose(curSamples, sampleBefore, motionThreshold)))
                    {
                        lastMotionTick = Stopwatch.GetTimestamp();
                        Array.Copy(curSamples, prevSamples, sampleCount);
                        hasPrev = true;
                        motionDetected = true;
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
                {
                    _logger.LogDebug("[GeminiDrag] 阶段A运动检测异常: {Msg}", ex.Message);
                }

                await PreciseDelayHelper.DelayAsync(_runtime, 15, _ct);
            }

            if (!motionDetected)
            {
                return (DragSettleStatus.NoMotion, null, false, false);
            }
        }

        // 阶段 B：等待画面停稳，调用方在定位后补足最短刹车时长。
        const int requiredHits = 2;
        const int pollMs = 20;

        if (hasPrev)
        {
            await PreciseDelayHelper.DelayAsync(_runtime, pollMs, _ct);
        }

        long stableDeadline = Environment.TickCount64 + stableTimeoutMs;
        int hits = 0;
        while (Environment.TickCount64 < stableDeadline)
        {
            _ct.ThrowIfCancellationRequested();
            ImageRegion? ra = null;
            try
            {
                ra = _runtime.CaptureToRectArea();
                using var scaleBtn = ra.Find(_assets.MapScaleButtonRo);
                if (scaleBtn.IsExist() && TryCaptureDragSamples(ra.SrcMat, curSamples, lowContrast))
                {
                    if (hasPrev && (lowContrast
                        ? IsLowContrastMapStable(curSamples, prevSamples)
                        : AreMapSamplesClose(curSamples, prevSamples, settleThreshold)))
                    {
                        if (++hits >= requiredHits
                            && Stopwatch.GetElapsedTime(lastMotionTick).TotalMilliseconds >= minSettleMs)
                        {
                            Array.Copy(curSamples, settledSamplesOut, sampleCount);
                            var settled = ra;
                            ra = null;
                            return (DragSettleStatus.Settled, settled, true, motionDetected);
                        }
                    }
                    else
                    {
                        hits = 0;
                        lastMotionTick = Stopwatch.GetTimestamp();
                    }

                    Array.Copy(curSamples, prevSamples, sampleCount);
                    hasPrev = true;
                }
                else
                {
                    hits = 0;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogDebug("[GeminiDrag] 阶段B稳定检测异常: {Msg}", ex.Message);
                hits = 0;
            }
            finally
            {
                ra?.Dispose();
            }

            await PreciseDelayHelper.DelayAsync(_runtime, pollMs, _ct);
        }

        if (hasPrev)
        {
            Array.Copy(prevSamples, settledSamplesOut, sampleCount);
        }

        return (DragSettleStatus.TimedOut, null, hasPrev, motionDetected);
    }
}
