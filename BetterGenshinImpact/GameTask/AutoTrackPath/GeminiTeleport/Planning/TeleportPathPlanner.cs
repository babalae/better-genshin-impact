using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.Helpers.Extensions;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using Vanara.PInvoke;

namespace BetterGI.Plugin.GeminiTeleport;

internal enum RouteStrategyKind
{
    DirectClick,
    ZoomOnly,
    DirectDrag,
    ZoomAndDrag,
    SwitchAreaThenPlan,
}

internal sealed record CostModelParams(
    double CostSwitchAreaMs,
    double CostZoomSliderBaseMs,
    double CostZoomWheelBaseMs,
    double CostDragFixedMs,
    double CostDragMsPer100Px,
    double CostLocalLocateMs,
    bool EnableWheelZoom,
    double WheelZoomMaxDelta,
    double WheelZoomPerNotch,
    GeminiDelayProfile DelayProfile,
    double DragEfficiencyRatio,
    double CostSecondarySelectMs = GeminiTeleportSettings.DefaultCostSecondarySelectMs)
{
    // 规划与实测使用同一套延时修正。持久化权重始终对应默认档，避免更改倍率后重复计入。
    private static GeminiDelayProfile Default => GeminiDelayProfile.Default;

    internal static double SwitchDelta(GeminiDelayProfile d) =>
        (d.TeyvatDragReadyAfterClickMs - Default.TeyvatDragReadyAfterClickMs)
        + (d.AreaDrawerOpenInitialDelayMs - Default.AreaDrawerOpenInitialDelayMs)
        + (d.AreaDrawerCloseInitialDelayMs - Default.AreaDrawerCloseInitialDelayMs)
        + 2.0 * ((d.ClickPreDownMs + d.ClickHoldMs) - (Default.ClickPreDownMs + Default.ClickHoldMs));

    internal static double SecondaryDelta(GeminiDelayProfile d) =>
        (d.OptionListPopupDelayMs - Default.OptionListPopupDelayMs)
        + ((d.OptionListClickPreDownMs + d.ClickHoldMs) - (Default.OptionListClickPreDownMs + Default.ClickHoldMs));

    internal static double SliderDelta(GeminiDelayProfile d) =>
        4.0 * (d.OperationStepDelayMs - Default.OperationStepDelayMs)
        + (d.SliderPostMoveSettleMs - Default.SliderPostMoveSettleMs)
        + 0.5 * (d.SliderZoomStableTimeoutLongMs - Default.SliderZoomStableTimeoutLongMs);

    internal static double WheelDelta(GeminiDelayProfile d) =>
        (d.WheelPreScrollDelayMs - Default.WheelPreScrollDelayMs) + (d.WheelSettleMs - Default.WheelSettleMs);

    internal static double WheelStepsMs(GeminiDelayProfile d, int notches) =>
        notches * (d.WheelNotchIntervalMs + 1.0);

    internal static double DragFixedDelta(GeminiDelayProfile d) =>
        2.0 * (d.DragPreHoldMs - Default.DragPreHoldMs)
        + (d.DragStep0HoldMs - Default.DragStep0HoldMs)
        + (d.DragMinBrakeHoldMs - Default.DragMinBrakeHoldMs);

    internal static double DragDistanceFactor(GeminiDelayProfile d, double steps) =>
        steps * MapDragExecutor.MoveStepDivisorPx / 100.0
        * (2.5 * d.DragStepIntervalMs + 5.0) / GeminiTeleportSettings.DefaultCostDragMsPer100Px;
}

internal sealed record PlanInput(
    string CurrentMapName,
    string TargetMapName,
    Point2f CurrentCenter,
    double CurrentZoom,
    double TargetX,
    double TargetY,
    string? TargetCountry,
    double ClickMaxZoom,
    double MaxAllowedZoom,
    double MapScaleFactor,
    double PrecisionThreshold,
    bool MapZoomEnabled,
    IReadOnlyDictionary<string, double[]> CountryPositions,
    CostModelParams CostParams,
    RECT? RealCaptureRect = null,
    RECT? DragBoundsRect = null,
    bool AllowDragOutsideWindow = true,
    double SecondarySelectMaxZoom = 0,
    bool CanUseSecondarySelect = false,
    DynamicBigMapOcclusions? InitialOcclusions = null,
    Point2f? KnownPlayerWorldPos = null,
    Func<Point2f, double, int?>? EstimateViewportKeyPoints = null);

internal sealed record PlanCandidate(
    RouteStrategyKind Strategy,
    double EstimatedMs,
    int DragSegments,
    int ZoomCount,
    string? SwitchAreaName,
    double? FirstTravelZoom,
    double FinalZoom,
    string Description,
    bool UseSecondarySelect = false);

internal sealed record PlannedRoute(
    PlanCandidate Chosen,
    IReadOnlyList<PlanCandidate> Candidates);

/// <summary>
/// 基于耗时代价模型的最短操作路径规划器，分别计入操作与识别档位相对于默认值的毫秒增量。
/// 枚举原地直点 / 仅缩放 / 保持缩放直拖 / 先缩小再拖(含单次不回放) / 切区跳板 5 类方案，
/// 选中期望耗时严格最小的操作路径（末段无二次缩放的拖动兼得 Rect，不再重复计入额外定位代价）。
/// </summary>
internal static class TeleportPathPlanner
{
    internal const double MoveArrivalPx = 200.0;

    public static PlannedRoute PlanMapMove(PlanInput input, double targetZoom)
    {
        var candidates = new List<PlanCandidate>(3);
        double startZoom = input.CurrentZoom;
        double finalZoom = input.MapZoomEnabled && Math.Abs(startZoom - targetZoom) > input.PrecisionThreshold
            ? targetZoom : startZoom;

        void Add(double travelZoom)
        {
            bool before = travelZoom != startZoom;
            bool after = Math.Abs(travelZoom - targetZoom) > input.PrecisionThreshold && input.MapZoomEnabled;
            double finish = after ? targetZoom : travelZoom;
            var (dragMs, segments) = EstimateMoveDragPhase(input, travelZoom, finish);
            var cp = input.CostParams;
            double cost = dragMs + (before ? EstimateZoomCostMs(startZoom, travelZoom, cp) : 0)
                + (after ? EstimateZoomCostMs(travelZoom, targetZoom, cp) : 0)
                + (after || segments == 0 ? cp.CostLocalLocateMs : 0);
            candidates.Add(new PlanCandidate(
                before ? RouteStrategyKind.ZoomAndDrag : RouteStrategyKind.DirectDrag,
                cost, segments, (before ? 1 : 0) + (after ? 1 : 0), null,
                before ? travelZoom : null, finish, $"移图{segments}段(z={travelZoom:0.00}→{finish:0.00})"));
        }

        Add(startZoom);
        if (input.MapZoomEnabled && startZoom < finalZoom)
        {
            Add(finalZoom);
        }

        if (input.MapZoomEnabled && input.MaxAllowedZoom > startZoom + input.PrecisionThreshold
            && Math.Abs(input.MaxAllowedZoom - finalZoom) > input.PrecisionThreshold)
        {
            Add(input.MaxAllowedZoom);
        }

        candidates.Sort(static (a, b) => a.EstimatedMs.CompareTo(b.EstimatedMs));
        return new PlannedRoute(candidates[0], candidates);
    }

    internal static int EstimateRemainingDragSegments(PlanInput input, double finalZoom, bool moveToCenter)
    {
        if (moveToCenter)
        {
            return EstimateMoveDragPhase(input, input.CurrentZoom, finalZoom).Segments;
        }

        double postZoomScale = input.MapZoomEnabled && input.CurrentZoom > finalZoom + input.PrecisionThreshold
            ? Math.Max(1.0, TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, input.CurrentZoom)
                / TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, finalZoom))
            : 1.0;
        return EstimateDragPhaseCostMs(input, input.CurrentCenter, input.CurrentZoom,
            postZoomScale, input.CostParams, input.InitialOcclusions).Segments;
    }

    internal static double MoveTravelArrivalPx(string mapName, double travelZoom, double finalZoom)
        => MoveArrivalPx * Math.Min(1.0, TeleportClickSafeZone.GetEffectiveZoom(mapName, finalZoom)
            / TeleportClickSafeZone.GetEffectiveZoom(mapName, travelZoom));

    private static (double TotalMs, int Segments) EstimateMoveDragPhase(PlanInput input, double travelZoom, double finalZoom)
        => EstimateDragPhaseCostMs(input, input.CurrentCenter, travelZoom, 1.0, input.CostParams,
            input.InitialOcclusions, MoveTravelArrivalPx(input.TargetMapName, travelZoom, finalZoom));

    public static PlannedRoute PlanBestRoute(PlanInput input)
    {
        var candidates = new List<PlanCandidate>(16);
        var cp = input.CostParams;
        var d = cp.DelayProfile;
        double switchCost = Math.Max(50.0, cp.CostSwitchAreaMs + CostModelParams.SwitchDelta(d));

        // 跨独立地图：必须切目标独立地图
        if (!string.Equals(input.TargetMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal)
            && !string.Equals(input.CurrentMapName, input.TargetMapName, StringComparison.Ordinal))
        {
            string areaDesc = MapTypesExtensions.ParseFromName(input.TargetMapName).GetDescription();
            var crossMap = new PlanCandidate(
                RouteStrategyKind.SwitchAreaThenPlan,
                switchCost + 500,
                DragSegments: 1,
                ZoomCount: 0,
                SwitchAreaName: areaDesc,
                FirstTravelZoom: null,
                FinalZoom: input.ClickMaxZoom,
                Description: $"跨图切换至 {areaDesc}");
            candidates.Add(crossMap);
            return new PlannedRoute(crossMap, candidates);
        }

        // 枚举同图策略 1~4（一次直点模式）
        CollectSingleMapCandidates(
            input,
            input.CurrentCenter,
            input.CurrentZoom,
            clickMaxZoom: input.ClickMaxZoom,
            clickExtraMs: 0,
            useSecondarySelect: false,
            switchPrefixArea: null,
            switchPrefixMs: 0,
            candidates);

        bool canCompeteSecondary = input.CanUseSecondarySelect
                                   && input.SecondarySelectMaxZoom > input.ClickMaxZoom + input.PrecisionThreshold;
        double secondaryExtraMs = canCompeteSecondary
            ? Math.Max(50.0, cp.CostSecondarySelectMs + CostModelParams.SecondaryDelta(d))
            : 0;

        if (canCompeteSecondary)
        {
            CollectSingleMapCandidates(
                input,
                input.CurrentCenter,
                input.CurrentZoom,
                clickMaxZoom: input.SecondarySelectMaxZoom,
                clickExtraMs: secondaryExtraMs,
                useSecondarySelect: true,
                switchPrefixArea: null,
                switchPrefixMs: 0,
                candidates);
        }

        // 策略 5（仅提瓦特）：枚举全部 8 个大区跳板，按切区后从该区中心继续的最优子方案竞价（含二次选点档位）
        if (string.Equals(input.TargetMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal)
            && input.CountryPositions.Count > 0)
        {
            PlanCandidate? bestSingleSwitch = null;
            PlanCandidate? bestSecondarySwitch = null;
            double postSwitchZoom = string.Equals(input.CurrentMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal)
                ? input.CurrentZoom
                : AreaSwitchExecutor.IndependentToTeyvatResetZoom;

            foreach (var (countryName, pos) in input.CountryPositions)
            {
                if (pos == null || pos.Length < 2)
                {
                    continue;
                }

                var countryCenter = new Point2f((float)pos[0], (float)pos[1]);

                var singleSub = new List<PlanCandidate>(6);
                CollectSingleMapCandidates(
                    input,
                    countryCenter,
                    postSwitchZoom,
                    clickMaxZoom: input.ClickMaxZoom,
                    clickExtraMs: 0,
                    useSecondarySelect: false,
                    switchPrefixArea: countryName,
                    switchPrefixMs: switchCost,
                    singleSub);

                foreach (var sub in singleSub)
                {
                    if (bestSingleSwitch is null || sub.EstimatedMs < bestSingleSwitch.EstimatedMs)
                    {
                        bestSingleSwitch = sub;
                    }
                }

                if (canCompeteSecondary)
                {
                    var secSub = new List<PlanCandidate>(6);
                    CollectSingleMapCandidates(
                        input,
                        countryCenter,
                        postSwitchZoom,
                        clickMaxZoom: input.SecondarySelectMaxZoom,
                        clickExtraMs: secondaryExtraMs,
                        useSecondarySelect: true,
                        switchPrefixArea: countryName,
                        switchPrefixMs: switchCost,
                        secSub);

                    foreach (var sub in secSub)
                    {
                        if (bestSecondarySwitch is null || sub.EstimatedMs < bestSecondarySwitch.EstimatedMs)
                        {
                            bestSecondarySwitch = sub;
                        }
                    }
                }
            }

            if (bestSingleSwitch is not null)
            {
                candidates.Add(bestSingleSwitch);
            }

            if (bestSecondarySwitch is not null)
            {
                candidates.Add(bestSecondarySwitch);
            }
        }

        if (candidates.Count == 0)
        {
            var fallback = new PlanCandidate(
                RouteStrategyKind.DirectDrag,
                1000,
                DragSegments: 1,
                ZoomCount: 0,
                SwitchAreaName: null,
                FirstTravelZoom: null,
                FinalZoom: input.ClickMaxZoom,
                Description: "兜底拖动");
            candidates.Add(fallback);
            return new PlannedRoute(fallback, candidates);
        }

        candidates.Sort(static (a, b) => a.EstimatedMs.CompareTo(b.EstimatedMs));
        return new PlannedRoute(candidates[0], candidates);
    }

    private static void CollectSingleMapCandidates(
        PlanInput input,
        Point2f startCenter,
        double startZoom,
        double clickMaxZoom,
        double clickExtraMs,
        bool useSecondarySelect,
        string? switchPrefixArea,
        double switchPrefixMs,
        List<PlanCandidate> sink)
    {
        var cp = input.CostParams;
        var d = cp.DelayProfile;
        double locateCost = cp.CostLocalLocateMs;
        string prefixDesc = switchPrefixArea is null ? string.Empty : $"切区[{switchPrefixArea}]→";
        string secSuffix = useSecondarySelect ? "[二次选点]" : string.Empty;
        RouteStrategyKind WrapKind(RouteStrategyKind inner)
            => switchPrefixArea is null ? inner : RouteStrategyKind.SwitchAreaThenPlan;

        bool isTeyvatSameMapSwitch = switchPrefixArea is not null
            && string.Equals(input.CurrentMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal)
            && string.Equals(input.TargetMapName, MapTypes.Teyvat.ToString(), StringComparison.Ordinal);
        double teyvatSwitchDragLockWindowMs = isTeyvatSameMapSwitch
            ? Math.Min(
                Math.Max(0, d.TeyvatDragReadyAfterClickMs - d.TeyvatDirectClickOrZoomReadyAfterClickMs),
                switchPrefixMs * 0.55)
            : 0;
        double switchBeforeDirectClickMs = switchPrefixMs - teyvatSwitchDragLockWindowMs;

        bool zoomAlreadyClickable = startZoom <= clickMaxZoom + input.PrecisionThreshold;
        var (curClickX, curClickY) = TeleportClickSafeZone.PredictScreenPoint1080(
            input.TargetX,
            input.TargetY,
            startCenter.X,
            startCenter.Y,
            input.MapScaleFactor,
            startZoom,
            input.TargetMapName);
        var currentClickOcclusions = GetClickOcclusions(curClickX, curClickY, startZoom);
        var clickZoomOcclusions = currentClickOcclusions;

        // 1. 原地直点（0 缩放、0 拖动）
        if (zoomAlreadyClickable
            && TeleportClickSafeZone.IsSafelyClickable(
                curClickX,
                curClickY,
                1.0,
                TeleportClickSafeZone.DirectClickScreenEdgeMargin,
                TeleportClickSafeZone.DirectClickUiDangerMargin,
                input.TargetCountry,
                currentClickOcclusions))
        {
            sink.Add(new PlanCandidate(
                WrapKind(RouteStrategyKind.DirectClick),
                switchBeforeDirectClickMs + locateCost + clickExtraMs,
                DragSegments: 0,
                ZoomCount: 0,
                SwitchAreaName: switchPrefixArea,
                FirstTravelZoom: null,
                FinalZoom: startZoom,
                Description: $"{prefixDesc}原地直点(z={startZoom:0.00}){secSuffix}",
                UseSecondarySelect: useSecondarySelect));
        }

        // 2. 仅缩放后直点（1 缩放、0 拖动）：涵盖放大显示以及缩小把近屏外点拉进安全区
        if (input.MapZoomEnabled && Math.Abs(startZoom - clickMaxZoom) > input.PrecisionThreshold)
        {
            double targetZoom = clickMaxZoom;
            var (zClickX, zClickY) = TeleportClickSafeZone.PredictScreenPoint1080(
                input.TargetX,
                input.TargetY,
                startCenter.X,
                startCenter.Y,
                input.MapScaleFactor,
                targetZoom,
                input.TargetMapName);
            clickZoomOcclusions = GetClickOcclusions(zClickX, zClickY, targetZoom);

            if (TeleportClickSafeZone.IsSafelyClickable(
                    zClickX,
                    zClickY,
                    1.0,
                    TeleportClickSafeZone.DirectClickScreenEdgeMargin,
                    TeleportClickSafeZone.DirectClickUiDangerMargin,
                    input.TargetCountry,
                    clickZoomOcclusions))
            {
                double zoomCost = EstimateZoomCostMs(startZoom, targetZoom, cp);
                sink.Add(new PlanCandidate(
                    WrapKind(RouteStrategyKind.ZoomOnly),
                    switchBeforeDirectClickMs + zoomCost + locateCost + clickExtraMs,
                    DragSegments: 0,
                    ZoomCount: 1,
                    SwitchAreaName: switchPrefixArea,
                    FirstTravelZoom: targetZoom,
                    FinalZoom: targetZoom,
                    Description: $"{prefixDesc}单缩放直点({startZoom:0.00}→{targetZoom:0.00}){secSuffix}",
                    UseSecondarySelect: useSecondarySelect));
            }
        }

        DynamicBigMapOcclusions? GetClickOcclusions(double clickX, double clickY, double zoom)
        {
            if (!BigMapDynamicOcclusionDetector.NeedsDynamicCheck1080(clickX, clickY))
            {
                return null;
            }

            if (switchPrefixArea is null)
            {
                return input.InitialOcclusions;
            }

            if (input.KnownPlayerWorldPos is Point2f player
                && BigMapDynamicOcclusionDetector.PredictOwnPlayerIndicator1080(
                    player, startCenter, input.MapScaleFactor, zoom, input.TargetMapName) is { } indicator)
            {
                return new DynamicBigMapOcclusions([indicator], HasJoinWorldBanner: false);
            }

            return null;
        }

        // 3. 保持当前缩放直接拖动 K 段（若 z0 > clickMaxZoom 则末尾补缩放到 clickMaxZoom）
        {
            double needPostZoom = !zoomAlreadyClickable && input.MapZoomEnabled ? 1 : 0;
            double effStart = TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, startZoom);
            double effClick = TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, clickMaxZoom);
            double postZoomScale = needPostZoom > 0 && effClick > 0 ? Math.Max(1.0, effStart / effClick) : 1.0;
            var (dragCost, segments) = EstimateDragPhaseCostMs(
                input,
                startCenter,
                startZoom,
                postZoomScale,
                cp,
                needPostZoom > 0 ? clickZoomOcclusions : currentClickOcclusions);

            double postZoomCost = needPostZoom > 0
                ? EstimateZoomCostMs(startZoom, clickMaxZoom, cp)
                : 0;
            double finalZoom = needPostZoom > 0 ? clickMaxZoom : startZoom;
            // 无后置缩放且存在拖动时，末段刹车内直接取 Rect，免除额外 FinalRectVerify
            double tailLocateCost = segments > 0 && needPostZoom == 0 ? 0 : locateCost;

            sink.Add(new PlanCandidate(
                WrapKind(RouteStrategyKind.DirectDrag),
                switchPrefixMs + dragCost + postZoomCost + tailLocateCost + clickExtraMs,
                DragSegments: segments,
                ZoomCount: (int)needPostZoom,
                SwitchAreaName: switchPrefixArea,
                FirstTravelZoom: null,
                FinalZoom: finalZoom,
                Description: $"{prefixDesc}直拖{segments}段(z={startZoom:0.00}){secSuffix}",
                UseSecondarySelect: useSecondarySelect));
        }

        // 4. 先缩小 → 拖动 → 必要时再放大
        if (input.MapZoomEnabled)
        {
            // 4a：缩放到 clickMaxZoom（单次缩放不回放，末段刹车内直接兼得 Rect）
            if (startZoom < clickMaxZoom - 0.15)
            {
                double travelZoom = clickMaxZoom;
                double preZoomCost = EstimateZoomCostMs(startZoom, travelZoom, cp);
                double overlappedZoomMs = Math.Min(preZoomCost, teyvatSwitchDragLockWindowMs);
                var (dragCost, segments) = EstimateDragPhaseCostMs(
                    input,
                    startCenter,
                    travelZoom,
                    postZoomScale: 1.0,
                    cp,
                    clickZoomOcclusions);
                double tailLocateCost = segments > 0 ? 0 : locateCost;

                sink.Add(new PlanCandidate(
                    WrapKind(RouteStrategyKind.ZoomAndDrag),
                    switchPrefixMs + preZoomCost - overlappedZoomMs + dragCost + tailLocateCost + clickExtraMs,
                    DragSegments: segments,
                    ZoomCount: 1,
                    SwitchAreaName: switchPrefixArea,
                    FirstTravelZoom: travelZoom,
                    FinalZoom: travelZoom,
                    Description: $"{prefixDesc}缩至{travelZoom:0.00}拖{segments}段(不回放){secSuffix}",
                    UseSecondarySelect: useSecondarySelect));
            }

            // 4b：极限缩放到 MaxAllowedZoom 拖动再放回 clickMaxZoom（2 次缩放）
            if (input.MaxAllowedZoom > clickMaxZoom + 0.25
                && Math.Abs(startZoom - input.MaxAllowedZoom) > input.PrecisionThreshold)
            {
                double travelZoom = input.MaxAllowedZoom;
                double preZoomCost = EstimateZoomCostMs(startZoom, travelZoom, cp);
                double overlappedZoomMs = Math.Min(preZoomCost, teyvatSwitchDragLockWindowMs);
                double effTravel = TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, travelZoom);
                double effClick = TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, clickMaxZoom);
                double postZoomScale = effClick > 0 ? Math.Max(1.0, effTravel / effClick) : 1.0;
                var (dragCost, segments) = EstimateDragPhaseCostMs(
                    input,
                    startCenter,
                    travelZoom,
                    postZoomScale,
                    cp,
                    clickZoomOcclusions);
                double backZoomCost = EstimateZoomCostMs(travelZoom, clickMaxZoom, cp);

                sink.Add(new PlanCandidate(
                    WrapKind(RouteStrategyKind.ZoomAndDrag),
                    switchPrefixMs + preZoomCost - overlappedZoomMs + dragCost + backZoomCost + locateCost + clickExtraMs,
                    DragSegments: segments,
                    ZoomCount: 2,
                    SwitchAreaName: switchPrefixArea,
                    FirstTravelZoom: travelZoom,
                    FinalZoom: clickMaxZoom,
                    Description: $"{prefixDesc}缩至{travelZoom:0.00}拖{segments}段→回{clickMaxZoom:0.00}{secSuffix}",
                    UseSecondarySelect: useSecondarySelect));
            }
        }
    }

    private static (double TotalMs, int Segments) EstimateDragPhaseCostMs(
        PlanInput input,
        Point2f startCenter,
        double travelZoom,
        double postZoomScale,
        CostModelParams cp,
        DynamicBigMapOcclusions? dynamicOcclusions,
        double? centerArrivalPx = null)
    {
        double effectiveZoom = TeleportClickSafeZone.GetEffectiveZoom(input.TargetMapName, travelZoom);
        double rawDx = input.MapScaleFactor * (input.TargetX - startCenter.X) / effectiveZoom;
        double rawDy = input.MapScaleFactor * (input.TargetY - startCenter.Y) / effectiveZoom;
        double rawDist = Math.Sqrt(rawDx * rawDx + rawDy * rawDy);
        if (centerArrivalPx is double arrival ? rawDist < arrival : rawDist <= 5.0)
        {
            return (0, 0);
        }

        double safeOffset = centerArrivalPx is double centerRadius
            ? Math.Min(centerRadius, Math.Max(0, rawDist - 5.01))
            : TeleportClickSafeZone.ComputeDragTargetOffset(
                rawDx, rawDy, safeMarginPx: 90.0, country: input.TargetCountry,
                postZoomScale: postZoomScale, dynamicOcclusions: dynamicOcclusions);

        int? landingKeyPoints = null;
        if (input.EstimateViewportKeyPoints is { } estimate)
        {
            (safeOffset, landingKeyPoints) = SelectDragLandingOffset(
                startCenter, input.TargetX, input.TargetY, travelZoom, rawDist, safeOffset, estimate);
        }

        double needDist = Math.Max(0, rawDist - safeOffset);
        if (needDist <= 5.0)
        {
            return (0, 0);
        }

        double scale = needDist / rawDist;
        var (slope, deadzone) = MapDragExecutor.GetDragPhysics(input.TargetMapName, travelZoom);
        var (segments, avgSegPx) = DragRunwayPlanner.EstimateDragSegments(
            rawDx * scale,
            rawDy * scale,
            input.TargetCountry,
            slope,
            deadzone,
            input.RealCaptureRect,
            input.DragBoundsRect,
            input.AllowDragOutsideWindow);

        if (segments <= 0)
        {
            return (0, 0);
        }

        var d = cp.DelayProfile;
        double dragFixedMs = Math.Max(40.0, cp.CostDragFixedMs + CostModelParams.DragFixedDelta(d));
        double effectiveSteps = Math.Clamp(
            avgSegPx / MapDragExecutor.MoveStepDivisorPx,
            3.0,
            MapDragExecutor.MaxMoveSteps);
        double perSegMs = dragFixedMs + CostModelParams.DragDistanceFactor(d, effectiveSteps) * cp.CostDragMsPer100Px;
        // 拆成多段短拖会产生额外的停稳/定位与回位换手开销；计入段间惩罚使规划器在一步可行时明确倾向单步长拖。
        double multiSegmentPenaltyMs = segments > 1 ? (segments - 1) * (cp.CostLocalLocateMs + 35.0) : 0;
        double lowFeaturePenaltyMs = landingKeyPoints switch
        {
            < BigMapRegionMatcher.CriticalLowTeyvatViewportKeyPoints => 1200.0,
            < BigMapRegionMatcher.MinReliableTeyvatViewportKeyPoints => 600.0,
            _ => 0.0,
        };
        return (segments * perSegMs + multiSegmentPenaltyMs + lowFeaturePenaltyMs, segments);
    }

    internal static (double Offset, int? LandingKeyPoints) SelectDragLandingOffset(
        Point2f startCenter, double targetX, double targetY, double zoom, double rawDist, double safeOffset,
        Func<Point2f, double, int?> estimate)
    {
        int? CountAtOffset(double offset)
        {
            double stopRatio = offset / rawDist;
            var landing = new Point2f(
                (float)(targetX - (targetX - startCenter.X) * stopRatio),
                (float)(targetY - (targetY - startCenter.Y) * stopRatio));
            return estimate(landing, zoom);
        }

        int? landingKeyPoints = CountAtOffset(safeOffset);
        if (safeOffset > 0 && landingKeyPoints is < BigMapRegionMatcher.MinReliableTeyvatViewportKeyPoints)
        {
            for (int divisor = 2; divisor <= 4; divisor *= 2)
            {
                double offset = safeOffset / divisor;
                int? count = CountAtOffset(offset);
                if (count is >= BigMapRegionMatcher.MinReliableTeyvatViewportKeyPoints)
                {
                    return (offset, count);
                }
            }

            return (0, CountAtOffset(0));
        }

        return (safeOffset, landingKeyPoints);
    }

    public static double EstimateZoomCostMs(double fromZoom, double toZoom, CostModelParams cp)
    {
        double delta = Math.Abs(toZoom - fromZoom);
        if (delta <= 0.05)
        {
            return 0;
        }

        var d = cp.DelayProfile;
        if (cp.EnableWheelZoom && delta <= cp.WheelZoomMaxDelta)
        {
            int notches = Math.Max(1, (int)Math.Round(delta / Math.Max(0.02, cp.WheelZoomPerNotch)));
            if (notches <= MapZoomExecutor.MaxWheelNotchesSingleShot)
            {
                double wheelBaseMs = Math.Max(20.0, cp.CostZoomWheelBaseMs + CostModelParams.WheelDelta(d));
                return wheelBaseMs + CostModelParams.WheelStepsMs(d, notches);
            }
        }

        return Math.Max(30.0, cp.CostZoomSliderBaseMs + CostModelParams.SliderDelta(d));
    }
}
