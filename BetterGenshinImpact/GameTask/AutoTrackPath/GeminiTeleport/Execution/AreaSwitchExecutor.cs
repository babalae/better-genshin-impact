using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Helpers.Extensions;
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

namespace BetterGI.Plugin.GeminiTeleport;

internal enum AreaSwitchKind
{
    StandaloneOrRecovery,
    TeyvatSameMap,
    CrossToIndependentMap,
    IndependentToTeyvat,
}

internal readonly record struct AreaSwitchResult(
    double ZoomAfter,
    long ClickDownTick,
    AreaSwitchKind Kind);

/// <summary>
/// 大地图区域切换执行器：
/// 操作档位控制前景点击节奏。开抽屉后按 15ms 间隔轮询地区模板，未命中时回退右侧 1/3 OCR。
/// 识别档位控制抽屉检测与切区后的解锁门槛。
/// </summary>
internal sealed class AreaSwitchExecutor
{
    public const double IndependentToTeyvatResetZoom = 2.46d;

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

    private readonly record struct DrawerAreaHit(Rect Rect, int Width, int Height, bool UsedOcr = false, Rect? Springboard = null);

    private readonly GeminiRuntime _runtime;
    private readonly GeminiTeleportAssets _assets;
    private readonly SwitchAreaRegionAssets _switchAssets;
    private readonly CultureInfo _cultureInfo;
    private readonly ILogger _logger;
    private readonly CancellationToken _ct;
    private readonly GeminiDelayProfile _delays;
    private readonly Rect _captureRect;

    public AreaSwitchExecutor(
        GeminiRuntime runtime,
        GeminiDelayProfile delays,
        GeminiTeleportAssets assets,
        SwitchAreaRegionAssets switchAssets,
        CultureInfo cultureInfo,
        ILogger logger,
        CancellationToken ct)
    {
        _runtime = runtime;
        _assets = assets;
        _switchAssets = switchAssets;
        _cultureInfo = cultureInfo;
        _logger = logger;
        _ct = ct;
        _delays = delays;
        _captureRect = runtime.SystemInfo.ScaleMax1080PCaptureRect;
    }

    public async Task<AreaSwitchResult> SwitchAreaAsync(
        string areaName,
        Func<double> measureZoom,
        Func<int, Task> waitMapStableAsync,
        TeleportProbeSession? probe = null,
        double? knownZoomBefore = null,
        AreaSwitchKind switchKind = AreaSwitchKind.StandaloneOrRecovery,
        bool resetIfAlreadySelected = false,
        string? fixedCenterMap = null)
    {
        bool isMoonCanon = IsMoonCanonArea(areaName);
        bool usedMondstadtSpringboard = false;
        long switchStart = Stopwatch.GetTimestamp();
        await OpenAreaDrawerAsync();
        var hit = await FindDrawerAreaAsync(areaName, resetIfAlreadySelected && isMoonCanon);
        if (hit.Springboard is Rect mondstadt)
        {
            usedMondstadtSpringboard = true;
            _logger.LogDebug("[GeminiSwitch] 霜月已选中，经蒙德重置地图中心");
            var (springboardTick, _) = await ClickDrawerAreaAsync(mondstadt, hit.Width, hit.Height);
            await EnsurePostSwitchReadyAsync(new AreaSwitchResult(0, springboardTick, AreaSwitchKind.IndependentToTeyvat),
                _delays.CrossMapDirectClickOrLocateReadyAfterClickMs);

            await OpenAreaDrawerAsync();
            hit = await FindDrawerAreaAsync(areaName, resetSelectedMoonCanon: false);
        }

        _logger.LogDebug(hit.UsedOcr ? "切换区域（OCR）：{Country}" : "切换区域（模板匹配）：{Country}", areaName);
        // 霜月已有独立的长动画和地区校验。其余固定中心跨图复用抽屉关闭帧。
        var (clickDownTick, area) = await ClickDrawerAreaAsync(hit.Rect, hit.Width, hit.Height,
            isMoonCanon ? null : fixedCenterMap);

        if (switchKind == AreaSwitchKind.TeyvatSameMap)
        {
            await PreciseDelayHelper.DelayAsync(_runtime, _delays.TeyvatPostDrawerCloseSettleMs, _ct);
        }
        else if (!isMoonCanon && switchKind == AreaSwitchKind.StandaloneOrRecovery)
        {
            await waitMapStableAsync(_delays.AreaStandaloneStableTimeoutMs);
        }

        var result = new AreaSwitchResult(0, clickDownTick, switchKind);
        int requiredPostClickMs = switchKind switch
        {
            AreaSwitchKind.StandaloneOrRecovery => _delays.TeyvatDragReadyAfterClickMs,
            AreaSwitchKind.TeyvatSameMap => _delays.TeyvatDirectClickOrZoomReadyAfterClickMs,
            _ => _delays.CrossMapDragOrZoomReadyAfterClickMs,
        };
        if (isMoonCanon)
        {
            // 首次进入霜月时，抽屉消失早于地图 HUD 隐藏。
            requiredPostClickMs = Math.Max(requiredPostClickMs, _delays.CrossMapDirectClickOrLocateReadyAfterClickMs);
        }

        await EnsurePostSwitchReadyAsync(result, requiredPostClickMs);
        if (ConflictsWithFixedCenter(fixedCenterMap, area))
        {
            // 抽屉刚消失时可能还显示旧地区。只在读到明确冲突时，等到原来的直点门槛再核对。
            await EnsureDirectClickOrLocateReadyAsync(result);
            using var frame = _runtime.CaptureToRectArea();
            var settled = BigMapBottomRightAreaReader.TryRead(frame, _cultureInfo, _logger);
            if (ConflictsWithFixedCenter(fixedCenterMap, settled))
            {
                throw new RetryException($"切区后仍位于 {settled.MapName}（{settled.AreaName}），不能使用 {fixedCenterMap} 的标定中心");
            }
        }

        bool waitedMoonCanonLongAnim = false;
        if (isMoonCanon && await WaitForMoonCanonReadyIfNeededAsync())
        {
            waitedMoonCanonLongAnim = true;
            await waitMapStableAsync(_delays.AreaStandaloneStableTimeoutMs);
            result = result with { ClickDownTick = Stopwatch.GetTimestamp() };
        }

        double fallbackZoom = knownZoomBefore ?? IndependentToTeyvatResetZoom;
        double zoomAfter = (switchKind, waitedMoonCanonLongAnim, usedMondstadtSpringboard) switch
        {
            (AreaSwitchKind.IndependentToTeyvat, _, _) => IndependentToTeyvatResetZoom,
            (_, true, _) => TryMeasureZoom(measureZoom, usedMondstadtSpringboard ? IndependentToTeyvatResetZoom : fallbackZoom),
            (_, _, true) => IndependentToTeyvatResetZoom,
            (AreaSwitchKind.StandaloneOrRecovery, _, _) => TryMeasureZoom(measureZoom, fallbackZoom),
            _ => knownZoomBefore is > 0 ? knownZoomBefore.Value : TryMeasureZoom(measureZoom, IndependentToTeyvatResetZoom),
        };
        if (switchKind == AreaSwitchKind.IndependentToTeyvat
            && knownZoomBefore is double prev
            && Math.Abs(prev - zoomAfter) > 0.15)
        {
            _logger.LogDebug(
                "[GeminiSwitch] 切回提瓦特时缩放从旧图读数 {Prev:0.00} 重置为 {Reset:0.00}",
                prev, zoomAfter);
        }

        if (!usedMondstadtSpringboard && !isMoonCanon)
        {
            _runtime.Calibration.RecordSwitch(switchKind, Stopwatch.GetElapsedTime(switchStart, clickDownTick).TotalMilliseconds,
                Stopwatch.GetElapsedTime(clickDownTick).TotalMilliseconds);
        }
        _logger.LogInformation("切换到区域：{Country}", areaName);
        probe?.RecordSwitchArea();

        return result with { ZoomAfter = zoomAfter };
    }

    private static bool IsMoonCanonArea(string areaName)
        => string.Equals(areaName, MapTypes.MoonCanon.GetDescription(), StringComparison.Ordinal);

    private async Task OpenAreaDrawerAsync()
    {
        double btnScale = _runtime.SystemInfo.ZoomOutMax1080PRatio;
        double openBtnX = _captureRect.Width - 80.0 * btnScale;
        double openBtnY = _captureRect.Height - 62.0 * btnScale;
        await FastInputHelper.FastClickCaptureAsync(
            _runtime,
            _captureRect.Width,
            _captureRect.Height,
            openBtnX,
            openBtnY,
            preDownMs: _delays.ClickPreDownMs,
            holdMs: _delays.ClickHoldMs,
            _ct);

        await PreciseDelayHelper.DelayAsync(_runtime, _delays.AreaDrawerOpenInitialDelayMs, _ct);
    }

    private async Task<DrawerAreaHit> FindDrawerAreaAsync(string areaName, bool resetSelectedMoonCanon)
    {
        long? whiteCloseSeenTick = null;
        long pollDeadline = Environment.TickCount64 + _delays.AreaDrawerPollTimeoutMs;
        bool seenSelectedMoonCanon = false;

        while (Environment.TickCount64 < pollDeadline)
        {
            _ct.ThrowIfCancellationRequested();
            using var ra = _runtime.CaptureToRectArea();
            if (resetSelectedMoonCanon)
            {
                if (_switchAssets.MatchInAllCellsWithSelection(ra, areaName) is { } match)
                {
                    if (!match.IsSelected)
                    {
                        return new DrawerAreaHit(match.Rect, ra.Width, ra.Height);
                    }

                    seenSelectedMoonCanon = true;
                    Rect? springboard = _switchAssets.MatchInAllCells(ra, "蒙德") ?? TryFindAreaByOcr(ra, "蒙德");
                    if (springboard is not null)
                    {
                        return new DrawerAreaHit(match.Rect, ra.Width, ra.Height, Springboard: springboard);
                    }
                }
            }
            else if (_switchAssets.MatchInAllCells(ra, areaName) is Rect templateHit)
            {
                return new DrawerAreaHit(templateHit, ra.Width, ra.Height);
            }

            using var closeBtn = ra.Find(_assets.MapCloseButtonWhiteRo);
            if (closeBtn.IsExist())
            {
                whiteCloseSeenTick ??= Stopwatch.GetTimestamp();
                if (!seenSelectedMoonCanon
                    && Stopwatch.GetElapsedTime(whiteCloseSeenTick.Value).TotalMilliseconds >= _delays.AreaDrawerOcrFallbackDelayMs)
                {
                    if (TryFindAreaByOcr(ra, areaName) is Rect ocrHit)
                    {
                        return new DrawerAreaHit(ocrHit, ra.Width, ra.Height, UsedOcr: true);
                    }
                }
            }

            await PreciseDelayHelper.DelayAsync(_runtime, 15, _ct);
        }

        if (seenSelectedMoonCanon)
        {
            using var raSpringboard = _runtime.CaptureToRectArea();
            if ((_switchAssets.MatchInAllCells(raSpringboard, "蒙德") ?? TryFindAreaByOcr(raSpringboard, "蒙德")) is Rect finalSpringboard)
            {
                return new DrawerAreaHit(finalSpringboard, raSpringboard.Width, raSpringboard.Height, Springboard: finalSpringboard);
            }

            throw new RetryException("霜月已选中，但未能在地区列表中找到蒙德以重置地图中心");
        }

        using var raOcr = _runtime.CaptureToRectArea();
        if (TryFindAreaByOcr(raOcr, areaName) is Rect finalOcrHit)
        {
            return new DrawerAreaHit(finalOcrHit, raOcr.Width, raOcr.Height, UsedOcr: true);
        }

        _logger.LogWarning("切换区域失败：{Country}", areaName);
        throw new Exception($"切换区域[{areaName}]失败");
    }

    private async Task<(long ClickDownTick, BottomRightAreaResult? Area)> ClickDrawerAreaAsync(
        Rect rect, int width, int height, string? fixedCenterMap = null)
    {
        long clickDownTick = await FastInputHelper.FastClickCaptureAsync(
            _runtime,
            width,
            height,
            rect.X + rect.Width / 2.0,
            rect.Y + rect.Height / 2.0,
            preDownMs: _delays.ClickPreDownMs,
            holdMs: _delays.ClickHoldMs,
            _ct);
        await PreciseDelayHelper.DelayAsync(_runtime, _delays.AreaDrawerCloseInitialDelayMs, _ct);
        var (closed, area) = await WaitMenuCloseButtonDisappearAsync(_delays.AreaDrawerCloseTimeoutMs, fixedCenterMap);
        return (ConfirmAreaClick(clickDownTick, closed), area);
    }

    internal static bool ConflictsWithFixedCenter(string? expectedMap, BottomRightAreaResult? area)
        => !string.IsNullOrEmpty(expectedMap)
           && area is { Kind: BottomRightAreaKind.MatchedKnownArea, MatchMode: "Exact" or "Normalized" }
           && !string.IsNullOrEmpty(area.MapName)
           && !string.Equals(area.MapName, expectedMap, StringComparison.Ordinal);

    // 区域列表仍打开时，不能按目标区域的标定中心继续拖图或点击。
    internal static long ConfirmAreaClick(long clickDownTick, bool drawerClosed)
    {
        if (!drawerClosed)
        {
            throw new RetryException("切换区域后地区列表未关闭，请重新切区");
        }

        return clickDownTick;
    }

    private bool IsBigMapHudReady(ImageRegion ra)
    {
        using var scale = ra.Find(_assets.MapScaleButtonRo);
        using var close = ra.Find(_assets.MapCloseButtonWhiteRo);
        return scale.IsExist() && !close.IsExist();
    }

    private bool IsMoonCanonAreaReady(ImageRegion ra)
    {
        if (!BigMapBottomRightAreaReader.IsSimplifiedChinese(_cultureInfo))
        {
            return true;
        }

        var area = BigMapBottomRightAreaReader.TryRead(ra, _cultureInfo, _logger);
        return area.Kind == BottomRightAreaKind.MatchedKnownArea
            && string.Equals(area.MapName, MapTypes.MoonCanon.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// 切到霜月后连续做 3 次就绪检查（HUD + 右下角归属霜月，间隔 70ms），防止短暂闪现霜月名后立即被加载动画覆盖；
    /// 任意一次未命中即进入长加载动画等待：一旦观测到 HUD 隐藏，后续退出等待仅用轻量缩放条 HUD 轮询（不再 OCR）。
    /// </summary>
    private async Task<bool> WaitForMoonCanonReadyIfNeededAsync()
    {
        const int entryConfirmPolls = 3;
        const int entryPollIntervalMs = 70;

        for (int i = 0; i < entryConfirmPolls; i++)
        {
            if (i > 0)
            {
                await PreciseDelayHelper.DelayAsync(_runtime, entryPollIntervalMs, _ct);
            }

            bool hudReady;
            bool areaReady;
            using (var ra = _runtime.CaptureToRectArea())
            {
                hudReady = IsBigMapHudReady(ra);
                areaReady = hudReady && IsMoonCanonAreaReady(ra);
            }

            if (!hudReady || !areaReady)
            {
                _logger.LogDebug(
                    "[GeminiSwitch] 检测到霜月未稳定就绪（第 {Poll}/{Total} 次, hud={Hud}），等待首次切换长加载动画结束",
                    i + 1, entryConfirmPolls, hudReady);
                await WaitForMoonCanonAnimationEndAsync(sawHudHidden: !hudReady);
                return true;
            }
        }

        return false;
    }

    private async Task WaitForMoonCanonAnimationEndAsync(bool sawHudHidden)
    {
        const int pollIntervalMs = 50;
        const int hudReappearConsecutive = 2;
        const int delayedAreaConsecutive = 3;

        long deadline = Environment.TickCount64 + _delays.MoonCanonLongAnimTimeoutMs;
        int consecutiveReady = 0;
        while (Environment.TickCount64 < deadline)
        {
            await PreciseDelayHelper.DelayAsync(_runtime, pollIntervalMs, _ct);
            using var ra = _runtime.CaptureToRectArea();
            if (!IsBigMapHudReady(ra))
            {
                sawHudHidden = true;
                consecutiveReady = 0;
                continue;
            }

            // 动画确实已隐藏过 HUD 后，仅靠轻量缩放条 HUD 连续复现即可判定动画结束，无需再跑 OCR。
            if (sawHudHidden)
            {
                if (++consecutiveReady >= hudReappearConsecutive)
                {
                    return;
                }

                continue;
            }

            // 尚未观测到 HUD 隐藏（如旧区“苍晶区”仍在淡出，或非首次切换右下角文字延迟刷新）：
            // 不能仅凭旧 HUD 提前退出，需等到 HUD 真正隐藏或连续 3 次确认已切至霜月。
            if (IsMoonCanonAreaReady(ra))
            {
                if (++consecutiveReady >= delayedAreaConsecutive)
                {
                    return;
                }
            }
            else
            {
                consecutiveReady = 0;
            }
        }

        throw new RetryException("等待霜月切换动画结束超时，大地图未就绪");
    }

    public Task EnsureDirectClickOrLocateReadyAsync(AreaSwitchResult? lastSwitch)
        => lastSwitch is { } sw
            ? EnsurePostSwitchReadyAsync(sw, _delays.GetDirectClickOrLocateReadyAfterClickMs(sw.Kind))
            : Task.CompletedTask;

    public Task EnsureDragReadyAsync(AreaSwitchResult? lastSwitch)
        => lastSwitch is { } sw
            ? EnsurePostSwitchReadyAsync(sw, _delays.GetDragReadyAfterClickMs(sw.Kind))
            : Task.CompletedTask;

    public async Task EnsurePostSwitchReadyAsync(AreaSwitchResult? lastSwitch, int targetPostClickMs)
    {
        if (lastSwitch is not { ClickDownTick: > 0 } sw)
        {
            return;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(sw.ClickDownTick).TotalMilliseconds;
        if (elapsedMs < targetPostClickMs)
        {
            await PreciseDelayHelper.DelayAsync(_runtime, (int)Math.Ceiling(targetPostClickMs - elapsedMs), _ct);
        }
    }

    private double TryMeasureZoom(Func<double> measureZoom, double fallback)
    {
        try
        {
            double zoom = measureZoom();
            return zoom is >= 1.0 and <= 6.0 ? zoom : fallback;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            _logger.LogDebug(ex, "[GeminiSwitch] 切区后读取缩放失败，使用 {Zoom:0.00}", fallback);
            return fallback;
        }
    }

    internal static string GetAreaGameText(string areaName, string gameLanguage)
    {
        return AreaNameGameTextKeys.TryGetValue(areaName, out var key)
            ? GameTextService.Instance.Get(key, gameLanguage)
            : areaName;
    }

    private string GetAreaGameText(string areaName) => GetAreaGameText(areaName, _cultureInfo.Name);

    private Rect? TryFindAreaByOcr(ImageRegion ra, string areaName)
    {
        var list = ra.FindMulti(new RecognitionObject
        {
            RecognitionType = RecognitionTypes.Ocr,
            RegionOfInterest = new Rect(ra.Width * 2 / 3, 0, ra.Width / 3, ra.Height),
            ReplaceDictionary = new Dictionary<string, string[]>
            {
                ["渊下宫"] = ["渊下宮"],
            },
        });
        try
        {
            string localized = GetAreaGameText(areaName);
            var hit = list.OrderByDescending(r => r.Y).FirstOrDefault(r => r.Text.Contains(localized));
            return hit is null ? null : new Rect(hit.X, hit.Y, hit.Width, hit.Height);
        }
        finally
        {
            list.ForEach(r => r.Dispose());
        }
    }

    private async Task<(bool Closed, BottomRightAreaResult? Area)> WaitMenuCloseButtonDisappearAsync(
        int timeoutMs, string? fixedCenterMap)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                using var ra = _runtime.CaptureToRectArea();
                using var found = ra.Find(_assets.MapCloseButtonWhiteRo);
                if (GeminiVision.HasPixels(ra) && !found.IsExist())
                {
                    return (true, fixedCenterMap is not null && BigMapBottomRightAreaReader.IsSimplifiedChinese(_cultureInfo)
                        ? BigMapBottomRightAreaReader.TryRead(ra, _cultureInfo, _logger)
                        : null);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogDebug("[GeminiSwitch] 检测地区菜单关闭按钮异常: {Msg}", ex.Message);
            }

            await PreciseDelayHelper.DelayAsync(_runtime, 15, _ct);
        }

        return (false, null);
    }
}
