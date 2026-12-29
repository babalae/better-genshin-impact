using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Exceptions;
using BetterGenshinImpact.GameTask.Common.Job;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Helpers;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vanara.PInvoke;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 传送点点击、按 F 触发传送确认及两阶段落地等待执行器：
/// - 操作档位控制前景点击节奏；
/// - 识别档位控制面板与渐变检测时机，按 F 后从同一时刻计算首次识别和补按门槛；
/// - 水下/地下跨层点击自动采用延长的面板超时；「添加标记」白底关闭按钮严禁误入二次选点，失手时原位居中补点；
/// - 触发传送后前 1200ms 零截图静默等待，随后按配置间隔（默认 200ms）轻量轮询主界面。
/// </summary>
internal sealed class TeleportConfirmExecutor
{
    private enum FastConfirmStatus
    {
        Entered,
        OptionListDetected,
        NonTeleportPanelDetected,
        MapExitedWithoutTransition,
        Timeout,
    }

    private enum PointConfirmStatus
    {
        Missed,
        Confirmed,
        OptionListClosed,
        MapExitedWithoutTransition,
    }

    internal enum TransitionStatus { TransitionObserved, MapExitedWithoutTransition, TimedOut }

    // 同一次传送确认的快路径、二次选点和补按共用实际按键时间。
    internal sealed class ConfirmAttempt
    {
        private long? _lastConfirmKeyPressTick;

        public bool LoadingScreenSeen { get; set; }

        public bool TryPress(long now, int gapMs, Action press)
        {
            if (_lastConfirmKeyPressTick is long last && !CanRepressConfirm(now, last, gapMs))
            {
                return false;
            }

            press();
            _lastConfirmKeyPressTick = now;
            return true;
        }
    }

    internal sealed class TransitionWatch(int exitGraceMs)
    {
        private long? _mapExitedAt;

        public long? MapExitDeadline => _mapExitedAt + exitGraceMs;

        public TransitionStatus? Observe(long now, bool hasMapUi, bool loadingScreen, double lumDelta, bool inMainUi)
        {
            if (!hasMapUi && !inMainUi && (loadingScreen || lumDelta >= 20.0))
            {
                return TransitionStatus.TransitionObserved;
            }

            _mapExitedAt = hasMapUi ? null : _mapExitedAt ?? now;
            return MapExitDeadline is long deadline && now >= deadline
                ? TransitionStatus.MapExitedWithoutTransition
                : null;
        }
    }

    private sealed class OptionCandidate
    {
        public required string IconType { get; init; }
        public required string Text { get; init; }
        public required Rect IconRect { get; init; }
        public required Rect ClickRect { get; init; }
    }

    private readonly GeminiRuntime _runtime;
    private readonly AllConfig _config;
    private readonly GeminiTeleportAssets _assets;
    private readonly BlessingOfTheWelkinMoonTask _welkinTask;
    private readonly ILogger _logger;
    private readonly CancellationToken _ct;
    private readonly GeminiDelayProfile _delays;
    private readonly Rect _captureRect;

    public TeleportConfirmExecutor(
        GeminiRuntime runtime,
        AllConfig config,
        GeminiDelayProfile delays,
        GeminiTeleportAssets assets,
        BlessingOfTheWelkinMoonTask welkinTask,
        ILogger logger,
        CancellationToken ct)
    {
        _runtime = runtime;
        _config = config;
        _assets = assets;
        _welkinTask = welkinTask;
        _logger = logger;
        _ct = ct;
        _delays = delays;
        _captureRect = runtime.SystemInfo.ScaleMax1080PCaptureRect;
    }

    internal static string GetCanonicalIconTypeFromFileName(string iconFileName)
    {
        return iconFileName switch
        {
            "TeleportWaypoint.png" or "MarkTransPointMoonTower.png" => "TeleportWaypoint",
            "StatueOfTheSeven.png" => "Goddess",
            "Domain.png" or "Domain2.png" => "Domain",
            "ObsidianTotemPole.png" => "NatlanObsidianTotemPole",
            "NodKraiMeetingPoint.png" => "NodKraiMeetingPoint",
            "SnezhnayaMeetingPoint.png" => "SnezhnayaMeetingPoint",
            "Novokitezhgrad.png" => "Novokitezhgrad",
            "Train.png" => "Train",
            "TheCatsTail.png" => "TheCatsTail",
            "StygianOnslaught.png" => "StygianOnslaught",
            _ => iconFileName.Replace(".png", string.Empty, StringComparison.Ordinal),
        };
    }

    internal static string GetCanonicalTargetType(string? targetType)
    {
        return targetType switch
        {
            "OneTimeDomain" or "BlessDomain" or "ForgeryDomain" or "MasteryDomain" or "TrounceDomain" => "Domain",
            _ => targetType ?? string.Empty,
        };
    }

    internal static bool HasKnownChooseIconType(string? targetType)
    {
        return GetCanonicalTargetType(targetType) is
            "TeleportWaypoint" or
            "Goddess" or
            "Domain" or
            "NatlanObsidianTotemPole" or
            "NodKraiMeetingPoint" or
            "SnezhnayaMeetingPoint" or
            "Novokitezhgrad" or
            "Train" or
            "TheCatsTail" or
            "StygianOnslaught";
    }

    internal static bool ArePointsIndistinguishableInOptionList(GiTpPosition a, GiTpPosition b)
    {
        if (!string.Equals(GetCanonicalTargetType(a.Type), GetCanonicalTargetType(b.Type), StringComparison.Ordinal))
        {
            return false;
        }

        string nameA = NormalizeOptionText(a.Name);
        string nameB = NormalizeOptionText(b.Name);
        if (!string.IsNullOrEmpty(nameA) && !string.IsNullOrEmpty(nameB) && !string.Equals(nameA, nameB, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static string NormalizeOptionText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return new string(text.Where(ch =>
            !char.IsWhiteSpace(ch)
            && ch is not ('-' or '－' or '·' or '•' or '>' or '＞' or '「' or '」' or '『' or '』' or '[' or ']' or '(' or ')' or '（' or '）')).ToArray());
    }

    private static bool IsStrongNameMatch(string normalizedCandidate, string normalizedTarget)
    {
        if (string.IsNullOrEmpty(normalizedCandidate) || string.IsNullOrEmpty(normalizedTarget))
        {
            return false;
        }

        int minLen = Math.Min(normalizedCandidate.Length, normalizedTarget.Length);
        if (minLen >= 2
            && (string.Equals(normalizedCandidate, normalizedTarget, StringComparison.Ordinal)
                || normalizedCandidate.Contains(normalizedTarget, StringComparison.Ordinal)
                || normalizedTarget.Contains(normalizedCandidate, StringComparison.Ordinal)))
        {
            return true;
        }

        int overlap = normalizedCandidate.Count(ch => normalizedTarget.Contains(ch));
        return overlap >= 3 && overlap * 10 >= minLen * 6;
    }

    private bool TryPressConfirmKey(ConfirmAttempt confirm)
    {
        _ct.ThrowIfCancellationRequested();
        return confirm.TryPress(Environment.TickCount64, _delays.RepressGapMs,
            () => _runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_F));
    }

    public async Task ClickPointAndConfirmAsync(
        double clickX,
        double clickY,
        bool requireLoadingScreen,
        Func<double, double, bool> isFallbackClickSafe,
        TeleportProbeSession? probe = null,
        GiTpPosition? targetTp = null,
        bool prioritizeRecomputeOnMiss = false,
        Func<Task<(double ClickX, double ClickY)?>>? recenterAndRecomputeClickAsync = null)
    {
        bool optionListReopened = false;
        var confirm = new ConfirmAttempt();

        async Task<bool> ClickAndTryConfirmAsync(double x, double y)
        {
            while (true)
            {
                await FastInputHelper.FastClickCaptureAsync(
                    _runtime,
                    _captureRect.Width,
                    _captureRect.Height,
                    x,
                    y,
                    preDownMs: _delays.ClickPreDownMs,
                    holdMs: _delays.ClickHoldMs,
                    _ct);

                var status = await TryConfirmAfterClickAsync(targetTp, confirm);
                if (status == PointConfirmStatus.MapExitedWithoutTransition)
                {
                    throw new RetryException("大地图已关闭，未观察到传送过渡");
                }

                if (status != PointConfirmStatus.OptionListClosed || optionListReopened)
                {
                    return status == PointConfirmStatus.Confirmed;
                }

                optionListReopened = true;
                _logger.LogDebug("[GeminiConfirm] 选项列表点击后关闭，原位重开 ({X:0},{Y:0})", x, y);
            }
        }

        bool transitionObserved = await ClickAndTryConfirmAsync(clickX, clickY);
        if (!transitionObserved)
        {
            double clickX1080 = clickX * 1920.0 / Math.Max(1, _captureRect.Width);
            double clickY1080 = clickY * 1080.0 / Math.Max(1, _captureRect.Height);
            bool isNearEdge = clickX1080 < 420.0 || clickX1080 > 1500.0 || clickY1080 < 180.0 || clickY1080 > 900.0;
            double fallbackY = Math.Max(1.0, clickY - 10.0 * _runtime.SystemInfo.ZoomOutMax1080PRatio);
            bool useOffsetFallback = !isNearEdge && !prioritizeRecomputeOnMiss && isFallbackClickSafe(clickX, fallbackY);

            if (useOffsetFallback)
            {
                _logger.LogDebug("[GeminiConfirm] 精确中心点击未命中传送面板，改点微偏上方(-10px)({X:0},{Y:0})", clickX, fallbackY);
                transitionObserved = await ClickAndTryConfirmAsync(clickX, fallbackY);
            }

            if (!transitionObserved && recenterAndRecomputeClickAsync is not null)
            {
                _logger.LogDebug("[GeminiConfirm] 点击未命中({Reason})，尝试精定位补点",
                    prioritizeRecomputeOnMiss ? "几何直点" : isNearEdge ? "近屏幕边缘" : useOffsetFallback ? "已试-10px" : "偏移点受遮挡");
                await DismissWhitePanelIfOpenAsync();
                if (await recenterAndRecomputeClickAsync() is not (double rx, double ry))
                {
                    throw new TpPointNotActivate("原位回中重精定位未能将传送点拉入安全区");
                }

                transitionObserved = await ClickAndTryConfirmAsync(rx, ry);
            }

            if (!transitionObserved)
            {
                throw new TpPointNotActivate("点击未命中传送点或弹出非传送面板");
            }
        }

        probe?.MarkActionCompleted();

        await WaitForTeleportCompletionAsync(requireLoadingScreen, transitionObserved, confirm);
    }

    private async Task<PointConfirmStatus> TryConfirmAfterClickAsync(GiTpPosition? targetTp, ConfirmAttempt confirm)
    {
        long clickEnd = Stopwatch.GetTimestamp();
        var (status, optionFrame) = await FastConfirmByFKeyAsync(confirm);
        using var ownedOptionFrame = optionFrame;
        if (status == FastConfirmStatus.Entered)
        {
            return PointConfirmStatus.Confirmed;
        }

        if (status == FastConfirmStatus.MapExitedWithoutTransition)
        {
            return PointConfirmStatus.MapExitedWithoutTransition;
        }

        if (status == FastConfirmStatus.NonTeleportPanelDetected)
        {
            await DismissWhitePanelIfOpenAsync(knownWhiteCloseOpen: true);
            return PointConfirmStatus.Missed;
        }

        if (status == FastConfirmStatus.OptionListDetected && ownedOptionFrame is not null)
        {
            return await ClickTpPointFromUiAsync(ownedOptionFrame, targetTp, confirm, scanAttempts: 3,
                firstFrameMayBeAnimating: true, optionStart: clickEnd);
        }
        using (var raCheck = _runtime.CaptureToRectArea())
        {
            using var tpBtn = raCheck.Find(_assets.TeleportButtonRo);
            if (tpBtn.IsExist())
            {
                return await ConfirmVisibleTeleportButtonAsync(raCheck, confirm);
            }

            using var whiteClose = raCheck.Find(_assets.MapCloseButtonWhiteRo);
            if (whiteClose.IsExist())
            {
                await DismissWhitePanelIfOpenAsync(knownWhiteCloseOpen: true);
                return PointConfirmStatus.Missed;
            }

            if (HasAnyMapChooseIcon(raCheck))
            {
                return await ClickTpPointFromUiAsync(raCheck, targetTp, confirm, scanAttempts: 3);
            }

            using var mapClose = raCheck.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", raCheck));
            if (mapClose.IsExist())
            {
                return await TryHandleOptionListOnceAsync(raCheck, targetTp, confirm);
            }
        }

        await PreciseDelayHelper.DelayAsync(_runtime, _delays.OptionListPopupDelayMs, _ct);
        using var raOption = _runtime.CaptureToRectArea();
        return await TryHandleOptionListOnceAsync(raOption, targetTp, confirm);
    }

    private async Task DismissWhitePanelIfOpenAsync(bool knownWhiteCloseOpen = false)
    {
        using (var ra = _runtime.CaptureToRectArea())
        {
            using var scaleBtn = ra.Find(_assets.MapScaleButtonRo);
            if (!scaleBtn.IsExist())
            {
                return;
            }

            using var whiteClose = ra.Find(_assets.MapCloseButtonWhiteRo);
            using var mapClose = ra.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", ra));
            if (!whiteClose.IsExist() && (!knownWhiteCloseOpen || mapClose.IsExist()))
            {
                return;
            }
        }

        _runtime.Input.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
        await WaitForMapOverlayDismissalAsync(
            Math.Min(120, _delays.WhitePanelDismissDelayMs),
            Math.Max(_delays.WhitePanelDismissDelayMs + 160, 420));
    }

    internal async Task WaitForMapOverlayDismissalAsync(int initialWaitMs, int timeoutMs,
        bool checkTeleportButton = false, Action<ImageRegion>? onDismissed = null)
    {
        var sw = Stopwatch.StartNew();
        await PreciseDelayHelper.DelayAsync(_runtime, initialWaitMs, _ct);
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            using (var ra = _runtime.CaptureToRectArea())
            {
                using var scaleBtn = ra.Find(_assets.MapScaleButtonRo);
                if (!scaleBtn.IsExist())
                {
                    return;
                }

                using var whiteClose = ra.Find(_assets.MapCloseButtonWhiteRo);
                using var mapClose = ra.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", ra));
                using var tpBtn = checkTeleportButton ? ra.Find(_assets.TeleportButtonRo) : null;
                using var settings = onDismissed is not null && !mapClose.IsExist()
                    ? ra.Find(RecognitionAssets.Get("QuickTeleport", "MapSettingsButton", ra)) : null;
                if (!whiteClose.IsExist() && (mapClose.IsExist() || settings?.IsExist() == true)
                    && tpBtn?.IsExist() != true && sw.ElapsedMilliseconds >= _delays.WhitePanelDismissDelayMs)
                {
                    onDismissed?.Invoke(ra);
                    return;
                }
            }

            await PreciseDelayHelper.DelayAsync(_runtime, 15, _ct);
        }
    }

    private Task<PointConfirmStatus> TryHandleOptionListOnceAsync(
        ImageRegion imageRegion, GiTpPosition? targetTp, ConfirmAttempt confirm)
        => ClickTpPointFromUiAsync(imageRegion, targetTp, confirm, scanAttempts: 1);

    private async Task<PointConfirmStatus> ClickTpPointFromUiAsync(
        ImageRegion imageRegion,
        GiTpPosition? targetTp,
        ConfirmAttempt confirm,
        int scanAttempts,
        bool firstFrameMayBeAnimating = false,
        long? optionStart = null)
    {
        OptionCandidate? chosenCandidate = null;
        for (int attempt = 0; attempt < scanAttempts; attempt++)
        {
            _ct.ThrowIfCancellationRequested();
            if (attempt > 0)
            {
                optionStart = null;
                await PreciseDelayHelper.DelayAsync(_runtime, _delays.OptionListRetryDelayMs, _ct);
            }

            using var ownedCapture = attempt > 0 ? _runtime.CaptureToRectArea() : null;
            var curRegion = ownedCapture ?? imageRegion;
            using var tpBtn = curRegion.Find(_assets.TeleportButtonRo);
            if (tpBtn.IsExist())
            {
                return await ConfirmVisibleTeleportButtonAsync(curRegion, confirm);
            }

            using var whiteClose = curRegion.Find(_assets.MapCloseButtonWhiteRo);
            if (whiteClose.IsExist())
            {
                await DismissWhitePanelIfOpenAsync(knownWhiteCloseOpen: true);
                return PointConfirmStatus.Missed;
            }

            chosenCandidate = await TryClickMapChooseCandidateAsync(
                curRegion, targetTp, requireStrongName: scanAttempts > 1,
                frameMayBeAnimating: attempt == 0 && firstFrameMayBeAnimating);
            if (chosenCandidate is not null)
            {
                break;
            }

            if (attempt + 1 < scanAttempts)
            {
                using var mapClose = curRegion.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", curRegion));
                if (mapClose.IsExist())
                {
                    return PointConfirmStatus.Missed;
                }
            }
        }

        if (chosenCandidate is null)
        {
            return PointConfirmStatus.Missed;
        }

        long lastClickAt = Environment.TickCount64;
        long appearDeadline = lastClickAt + _delays.OptionListAppearTimeoutMs;
        int reclickCount = 0;
        long nextReclickProbeTick = lastClickAt;
        int reclickGapMs = _delays.OptionListReclickGapMs;
        int closedCheckDelayMs = Math.Min(180, reclickGapMs);
        while (Environment.TickCount64 < appearDeadline)
        {
            _ct.ThrowIfCancellationRequested();
            using var ra = _runtime.CaptureToRectArea();
            using var tpBtn = ra.Find(_assets.TeleportButtonRo);
            if (tpBtn.IsExist())
            {
                // 只计列表出现、选中、详情就绪的额外耗时，不含确认键、过渡或加载。
                long ready = Stopwatch.GetTimestamp();
                var status = await ConfirmVisibleTeleportButtonAsync(ra, confirm);
                if (status == PointConfirmStatus.Confirmed && optionStart is long start && reclickCount == 0)
                {
                    _runtime.Calibration.RecordSecondary(Stopwatch.GetElapsedTime(start, ready).TotalMilliseconds);
                }
                return status;
            }

            long elapsedSinceClick = Environment.TickCount64 - lastClickAt;
            if (elapsedSinceClick >= closedCheckDelayMs)
            {
                using var mapClose = ra.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", ra));
                if (mapClose.IsExist())
                {
                    return PointConfirmStatus.OptionListClosed;
                }

                if (reclickCount < 2 && elapsedSinceClick >= reclickGapMs && Environment.TickCount64 >= nextReclickProbeTick)
                {
                    using var whiteClose = ra.Find(_assets.MapCloseButtonWhiteRo);
                    if (whiteClose.IsExist())
                    {
                        await DismissWhitePanelIfOpenAsync(knownWhiteCloseOpen: true);
                        return PointConfirmStatus.Missed;
                    }

                    var clicked = await TryClickMapChooseCandidateAsync(
                        ra, targetTp, _delays.OptionListReclickPreDownMs, requireStrongName: scanAttempts > 1);
                    long now = Environment.TickCount64;
                    if (clicked is not null)
                    {
                        reclickCount++;
                        lastClickAt = now;
                    }

                    nextReclickProbeTick = now + _delays.OptionListRetryDelayMs;
                }
            }

            await PreciseDelayHelper.DelayAsync(_runtime, 20, _ct);
        }

        return PointConfirmStatus.Missed;
    }

    private async Task<PointConfirmStatus> ConfirmVisibleTeleportButtonAsync(ImageRegion imageRegion, ConfirmAttempt confirm)
    {
        double baseLum = TeleportLoadingDetector.ComputeCenterLuminance(imageRegion.SrcMat, _runtime.SystemInfo.ScaleTo1080PRatio);
        bool pressed = TryPressConfirmKey(confirm);
        var status = await WaitLoadingOrMapExitWithRepressAsync(
            baseLum, _delays.UiConfirmRepressTimeoutMs, maxRepress: 4, confirm, pressed);
        return status switch
        {
            TransitionStatus.TransitionObserved => PointConfirmStatus.Confirmed,
            TransitionStatus.MapExitedWithoutTransition => PointConfirmStatus.MapExitedWithoutTransition,
            _ => PointConfirmStatus.Missed,
        };
    }

    private async Task<(FastConfirmStatus Status, ImageRegion? OptionFrame)> FastConfirmByFKeyAsync(ConfirmAttempt confirm)
    {
        int basePopupTimeoutMs = _delays.BasePopupTimeoutMs;
        int extendedPopupTimeoutMs = _delays.ExtendedPopupTimeoutMs;
        int loadingTimeoutMs = _delays.LoadingConfirmTimeoutMs;
        int nonTpDetectDelayMs = _delays.NonTpDetectDelayMs;

        long startTick = Stopwatch.GetTimestamp();
        long popupDeadline = Environment.TickCount64 + basePopupTimeoutMs;
        bool extendedForLayerSwitch = false;
        bool buttonSeen = false;
        bool firstPressed = false;
        double baseLum = 0.0;

        while (true)
        {
            _ct.ThrowIfCancellationRequested();
            bool lastMapCloseEmpty = false;
            bool lastWhiteCloseExist = false;

            ImageRegion? ra = null;
            try
            {
                ra = _runtime.CaptureToRectArea();
                using var found = ra.Find(_assets.TeleportButtonRo);
                if (found.IsExist())
                {
                    baseLum = TeleportLoadingDetector.ComputeCenterLuminance(ra.SrcMat, _runtime.SystemInfo.ScaleTo1080PRatio);
                    firstPressed = TryPressConfirmKey(confirm);
                    buttonSeen = true;
                    break;
                }

                double elapsedMs = Stopwatch.GetElapsedTime(startTick).TotalMilliseconds;
                using var mapClose = ra.Find(RecognitionAssets.Get("QuickTeleport", "MapCloseButton", ra));
                if (mapClose.IsEmpty())
                {
                    lastMapCloseEmpty = true;
                    using var whiteClose = ra.Find(_assets.MapCloseButtonWhiteRo);
                    lastWhiteCloseExist = whiteClose.IsExist();

                    if (lastWhiteCloseExist)
                    {
                        if (elapsedMs >= nonTpDetectDelayMs)
                        {
                            return (FastConfirmStatus.NonTeleportPanelDetected, null);
                        }
                    }
                    else if (HasAnyMapChooseIcon(ra))
                    {
                        var optionFrame = ra;
                        ra = null;
                        return (FastConfirmStatus.OptionListDetected, optionFrame);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogDebug("[GeminiConfirm] 探测传送按钮异常: {Msg}", ex.Message);
            }
            finally
            {
                ra?.Dispose();
            }

            long now = Environment.TickCount64;
            if (now >= popupDeadline)
            {
                if (!extendedForLayerSwitch && lastMapCloseEmpty && !lastWhiteCloseExist)
                {
                    // 水下/地下跨层传送会先播放约 700~900ms 切层动画再弹出面板，自动放宽一次超时避免误判
                    extendedForLayerSwitch = true;
                    popupDeadline = Environment.TickCount64 + (extendedPopupTimeoutMs - basePopupTimeoutMs);
                    _logger.LogDebug("[GeminiConfirm] 疑似触发水下/地下跨层动画，宽限等待传送面板弹出");
                }
                else
                {
                    break;
                }
            }

            await PreciseDelayHelper.DelayAsync(_runtime, 20, _ct);
        }

        if (!buttonSeen)
        {
            return (FastConfirmStatus.Timeout, null);
        }

        var status = await WaitLoadingOrMapExitWithRepressAsync(baseLum, loadingTimeoutMs, maxRepress: 3, confirm, firstPressed);
        return (status switch
        {
            TransitionStatus.TransitionObserved => FastConfirmStatus.Entered,
            TransitionStatus.MapExitedWithoutTransition => FastConfirmStatus.MapExitedWithoutTransition,
            _ => FastConfirmStatus.Timeout,
        }, null);
    }

    private async Task<TransitionStatus> WaitLoadingOrMapExitWithRepressAsync(
        double baseLum, int timeoutMs, int maxRepress, ConfirmAttempt confirm, bool firstPressed)
    {
        long loadingDeadline = Environment.TickCount64 + timeoutMs;
        if (firstPressed)
        {
            await PreciseDelayHelper.DelayAsync(_runtime, _delays.FadeFirstPollMs, _ct);
        }

        int repressCount = 0;
        var transition = new TransitionWatch(_delays.SwallowProbeMs);
        while (Environment.TickCount64 < (transition.MapExitDeadline ?? loadingDeadline))
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                using var ra = _runtime.CaptureToRectArea();
                double scale = _runtime.SystemInfo.ScaleTo1080PRatio;
                double lumDelta = Math.Abs(TeleportLoadingDetector.ComputeCenterLuminance(ra.SrcMat, scale) - baseLum);
                using var found = ra.Find(_assets.TeleportButtonRo);
                bool buttonVisible = found.IsExist();
                using var scaleButton = buttonVisible ? null : ra.Find(_assets.MapScaleButtonRo);
                // 弹层收放也会改变中心亮度，地图控件仍在时不能据此确认已传送。
                bool hasMapUi = buttonVisible || scaleButton?.IsExist() == true || Bv.IsInBigMapUi(ra);
                bool loading = !hasMapUi && TeleportLoadingDetector.IsLoadingScreen(ra.SrcMat, scale);
                // 普通关图也可能让亮度跳变。已经到主界面的帧不能用该跳变证明传送。
                bool inMainUi = !hasMapUi && (loading || lumDelta >= 20.0) && Bv.IsInMainUi(ra);
                long now = Environment.TickCount64;
                var status = transition.Observe(now, hasMapUi, loading, lumDelta, inMainUi);
                if (status.HasValue)
                {
                    confirm.LoadingScreenSeen |= loading && status == TransitionStatus.TransitionObserved;
                    return status.Value;
                }

                if (buttonVisible && lumDelta < 12.0 && repressCount < maxRepress && TryPressConfirmKey(confirm))
                {
                    repressCount++;
                    _logger.LogDebug("[GeminiConfirm] 阶段 2 亮度未变化，容错重按 F 键（第 {N} 次）", repressCount);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogDebug("[GeminiConfirm] 阶段 2 异常: {Msg}", ex.Message);
            }

            await PreciseDelayHelper.DelayAsync(_runtime, 16, _ct);
        }

        return transition.MapExitDeadline.HasValue ? TransitionStatus.MapExitedWithoutTransition : TransitionStatus.TimedOut;
    }

    internal static bool CanRepressConfirm(long now, long lastPressAt, int gapMs) => now - lastPressAt >= gapMs;

    private bool HasAnyMapChooseIcon(ImageRegion imageRegion)
    {
        var roi = _assets.MapChooseIconRoi;
        if (roi.Width <= 0
            || roi.Height <= 0
            || roi.X < 0
            || roi.Y < 0
            || roi.X + roi.Width > imageRegion.CacheGreyMat.Cols
            || roi.Y + roi.Height > imageRegion.CacheGreyMat.Rows)
        {
            return false;
        }

        bool isHdrCapture = _config.CaptureMode == nameof(CaptureModes.WindowsGraphicsCaptureHdr);
        double defaultThreshold = isHdrCapture ? 0.7 : 0.75;
        using var mapChooseIconRoi = imageRegion.CacheGreyMat[roi];
        int count = Math.Min(_assets.MapChooseIconGreyMatList.Count, _assets.MapChooseIconRoList.Count);
        for (int i = 0; i < count; i++)
        {
            double roThreshold = _assets.MapChooseIconRoList[i].Threshold;
            double threshold = roThreshold > 0 ? Math.Min(defaultThreshold, roThreshold) : defaultThreshold;
            var hits = MatchTemplateHelper.MatchOnePicForOnePic(
                mapChooseIconRoi,
                _assets.MapChooseIconGreyMatList[i],
                null,
                threshold);
            foreach (var relativeIconRect in hits)
            {
                var iconRect = relativeIconRect + roi.Location;
                if (BigMapBottomRightAreaReader.HasOptionRowVisualSignature(imageRegion.SrcMat, iconRect, isHdrCapture))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private async Task WaitForTeleportCompletionAsync(bool requireLoadingScreen, bool transitionObserved, ConfirmAttempt confirm)
    {
        if (!transitionObserved)
        {
            throw new TeleportLoadingTimeoutException("未观察到传送过渡，无法确认落地");
        }

        if (requireLoadingScreen && !confirm.LoadingScreenSeen)
        {
            int loadingTimeoutMs = _delays.LoadingScreenRequiredTimeoutMs;
            bool seen = await WaitForLoadingScreenAsync(timeoutMs: loadingTimeoutMs, intervalMs: 200);
            if (!seen)
            {
                _logger.LogWarning("[传送] 未观察到传送过渡页，疑似传送被打断");
                throw new TeleportLoadingTimeoutException($"阶段 1 在 {loadingTimeoutMs / 1000.0:0.#}s 内未观察到传送过渡页");
            }
        }
        else if (!requireLoadingScreen)
        {
            // 两阶段低 CPU 等待：触发传送后前 1200ms 零截图静默等待，随后每 200ms 轻量轮询主界面
            await _runtime.Delay(1200, _ct);
        }

        const int pollMs = GeminiTeleportSettings.DefaultCompletionPollIntervalMilliseconds;
        const int maxAttempts = 60_000 / pollMs;
        var waitSw = Stopwatch.StartNew();

        for (int i = 0; i < maxAttempts; i++)
        {
            _ct.ThrowIfCancellationRequested();
            bool runHeavyChecks = i == 0 || i % 5 == 0;
            bool shouldCheckWelkin = !requireLoadingScreen && waitSw.ElapsedMilliseconds >= 4000 && i % 8 == 0;
            bool buttonFound = false;

            using (var capture = _runtime.CaptureToRectArea())
            {
                if (requireLoadingScreen && GeminiVision.IsInRevivePrompt(capture))
                {
                    _logger.LogWarning("[传送] 传送过程中检测到复苏弹窗，疑似角色死亡");
                    throw new TeleportLoadingTimeoutException("传送中检测到复苏弹窗，传送失败");
                }

                if (Bv.IsInMainUi(capture))
                {
                    _ct.ThrowIfCancellationRequested();
                    return;
                }

                if (runHeavyChecks)
                {
                    using var btn = capture.Find(_assets.TeleportButtonRo);
                    buttonFound = btn.IsExist();
                }
            }

            if (buttonFound)
            {
                TryPressConfirmKey(confirm);
            }

            await _runtime.Delay(pollMs, _ct);
            if (shouldCheckWelkin)
            {
                await _welkinTask.Start(_ct);
            }
        }

        throw new TeleportLoadingTimeoutException("传送等待超时");
    }

    private async Task<bool> WaitForLoadingScreenAsync(int timeoutMs, int intervalMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            _ct.ThrowIfCancellationRequested();
            using var capture = _runtime.CaptureToRectArea();
            if (GeminiVision.IsInRevivePrompt(capture))
            {
                throw new TeleportLoadingTimeoutException("传送中检测到复苏弹窗，传送失败");
            }

            if (TeleportLoadingDetector.IsLoadingScreen(capture.SrcMat, _runtime.SystemInfo.ScaleTo1080PRatio))
            {
                return true;
            }

            await _runtime.Delay(intervalMs, _ct);
        }

        return false;
    }

    private async Task<OptionCandidate?> TryClickMapChooseCandidateAsync(
        ImageRegion curRegion, GiTpPosition? targetTp, int? preDownMs = null, bool requireStrongName = false,
        bool frameMayBeAnimating = false)
    {
        (OptionCandidate? chosen, bool needsVerification, bool isAmbiguousDuplicate) = Inspect(curRegion);
        if (chosen is null)
        {
            return null;
        }

        if (!isAmbiguousDuplicate && !needsVerification && !frameMayBeAnimating)
        {
            return await ClickAsync(curRegion, chosen);
        }

        await PreciseDelayHelper.DelayAsync(_runtime, _delays.OptionListRetryDelayMs, _ct);
        using var verificationFrame = _runtime.CaptureToRectArea();
        var (verified, _, verifiedAmbiguous) = Inspect(verificationFrame);
        if (verifiedAmbiguous)
        {
            throw new RetryException($"二次选点出现多个同名候选项（{verified?.Text ?? chosen.Text}），放大重试以避免误传");
        }

        if (verified is null || !IsSameOptionRow(chosen.IconType, chosen.Text, chosen.IconRect.Y,
                verified.IconType, verified.Text, verified.IconRect.Y, verificationFrame.Width / 1920.0))
        {
            return null;
        }

        return await ClickAsync(verificationFrame, verified);

        (OptionCandidate?, bool, bool) Inspect(ImageRegion frame)
        {
            try
            {
                return FindMapChooseCandidate(frame, targetTp, requireStrongName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogDebug(ex, "[GeminiConfirm] 二次选点候选识别异常");
                return default;
            }
        }

        async Task<OptionCandidate> ClickAsync(ImageRegion frame, OptionCandidate candidate)
        {
            _logger.LogDebug("传送：点击 {Option} (type={Type})", candidate.Text, candidate.IconType);
            using var clickRa = frame.DeriveCrop(candidate.ClickRect);
            await FastInputHelper.FastClickRegionAsync(
                _runtime, clickRa, preDownMs: preDownMs ?? _delays.OptionListClickPreDownMs,
                holdMs: _delays.ClickHoldMs, _ct);
            return candidate;
        }
    }

    internal static bool IsSameOptionRow(
        string firstIcon, string firstText, int firstY, string secondIcon, string secondText, int secondY, double assetScale)
        => string.Equals(firstIcon, secondIcon, StringComparison.Ordinal)
           && string.Equals(NormalizeOptionText(firstText), NormalizeOptionText(secondText), StringComparison.Ordinal)
           && Math.Abs(firstY - secondY) <= Math.Max(1, Math.Round(6 * assetScale));

    private (OptionCandidate? Candidate, bool NeedsVerification, bool IsAmbiguousDuplicate) FindMapChooseCandidate(
        ImageRegion curRegion, GiTpPosition? targetTp, bool requireStrongName)
    {
        var roi = _assets.MapChooseIconRoi;
        if (roi.Width <= 0
            || roi.Height <= 0
            || roi.X < 0
            || roi.Y < 0
            || roi.X + roi.Width > curRegion.CacheGreyMat.Cols
            || roi.Y + roi.Height > curRegion.CacheGreyMat.Rows)
        {
            return default;
        }

        bool isHdrCapture = _config.CaptureMode == nameof(CaptureModes.WindowsGraphicsCaptureHdr);
        double defaultThreshold = isHdrCapture ? 0.7 : 0.72;
        double assetScale = curRegion.Width / 1920.0;
        var candidates = new List<OptionCandidate>();
        var visualRows = new List<(string IconType, Rect Rect)>();
        string expectedName = requireStrongName ? NormalizeOptionText(targetTp?.Name) : string.Empty;
        string? preferredCanonicalType = targetTp is not null && HasKnownChooseIconType(targetTp.Type)
            ? GetCanonicalTargetType(targetTp.Type)
            : null;

        using var mapChooseIconRoi = curRegion.CacheGreyMat[roi];
        int count = Math.Min(_assets.MapChooseIconGreyMatList.Count, _assets.MapChooseIconRoList.Count);

        void CollectIcons(bool onlyMatchingPreferredType)
        {
            for (int i = 0; i < count; i++)
            {
                var iconRo = _assets.MapChooseIconRoList[i];
                string iconFileName = (iconRo.Name ?? string.Empty).Replace("MapChooseIcon", string.Empty, StringComparison.Ordinal);
                string iconType = GetCanonicalIconTypeFromFileName(iconFileName);
                bool matchesPreferred = preferredCanonicalType is not null
                                        && string.Equals(iconType, preferredCanonicalType, StringComparison.Ordinal);
                if (preferredCanonicalType is not null && onlyMatchingPreferredType != matchesPreferred)
                {
                    continue;
                }

                double threshold = iconRo.Threshold > 0 ? Math.Min(defaultThreshold, iconRo.Threshold) : defaultThreshold;
                var hits = MatchTemplateHelper.MatchOnePicForOnePic(
                    mapChooseIconRoi,
                    _assets.MapChooseIconGreyMatList[i],
                    null,
                    threshold);

                foreach (var relativeIconRect in hits.OrderBy(r => r.Y))
                {
                    var iconRect = relativeIconRect + roi.Location;

                    if (candidates.Any(c => Math.Abs(c.IconRect.X - iconRect.X) <= 6 && Math.Abs(c.IconRect.Y - iconRect.Y) <= 6)
                        || !BigMapBottomRightAreaReader.HasOptionRowVisualSignature(curRegion.SrcMat, iconRect, isHdrCapture))
                    {
                        continue;
                    }

                    if (!visualRows.Any(c => Math.Abs(c.Rect.X - iconRect.X) <= 6 && Math.Abs(c.Rect.Y - iconRect.Y) <= 6))
                    {
                        visualRows.Add((iconType, iconRect));
                    }

                    int tx = Math.Clamp(iconRect.Right + (int)Math.Round(4 * assetScale), 0, Math.Max(0, curRegion.SrcMat.Cols - 1));
                    int ty = Math.Clamp(iconRect.Y - (int)Math.Round(6 * assetScale), 0, Math.Max(0, curRegion.SrcMat.Rows - 1));
                    int tw = Math.Clamp((int)Math.Round(280 * assetScale), 0, curRegion.SrcMat.Cols - tx);
                    int th = Math.Clamp(iconRect.Height + (int)Math.Round(12 * assetScale), 0, curRegion.SrcMat.Rows - ty);
                    if (tw <= 10 || th <= 8)
                    {
                        continue;
                    }

                    string cleanText = TryReadOptionText(curRegion, tx, ty, tw, th, isHdrCapture);
                    if (cleanText.Length <= 1
                        || (expectedName.Length > 1 && !IsStrongNameMatch(NormalizeOptionText(cleanText), expectedName)))
                    {
                        continue;
                    }

                    candidates.Add(new OptionCandidate
                    {
                        IconType = iconType,
                        Text = cleanText,
                        IconRect = iconRect,
                        ClickRect = new Rect(tx, ty, tw, th),
                    });
                }
            }
        }

        OptionCandidate? chosen = null;
        if (preferredCanonicalType is not null)
        {
            CollectIcons(onlyMatchingPreferredType: true);
            chosen = candidates.Count > 0 ? ChooseBestCandidate(candidates, targetTp) : null;
        }

        if (chosen is null)
        {
            CollectIcons(onlyMatchingPreferredType: false);
            chosen = candidates.Count > 0 ? ChooseBestCandidate(candidates, targetTp) : null;
        }

        if (chosen is null)
        {
            return targetTp is null ? default : (TryFindCandidateByTargetName(curRegion, targetTp, isHdrCapture), true, false);
        }

        string chosenName = NormalizeOptionText(chosen.Text);
        bool isAmbiguousDuplicate = targetTp is not null
                                    && !string.IsNullOrEmpty(chosenName)
                                    && candidates.Count(row => string.Equals(row.IconType, chosen.IconType, StringComparison.Ordinal)
                                        && IsStrongNameMatch(NormalizeOptionText(row.Text), chosenName)) > 1;
        bool needsVerification = preferredCanonicalType != chosen.IconType
                                 || chosenName != NormalizeOptionText(targetTp?.Name)
                                 || visualRows.Count(row => row.IconType == chosen.IconType) > 1
                                 || candidates.Count(row => IsStrongNameMatch(NormalizeOptionText(row.Text), chosenName)) > 1;
        return (chosen, needsVerification, isAmbiguousDuplicate);
    }

    private OptionCandidate? TryFindCandidateByTargetName(ImageRegion curRegion, GiTpPosition targetTp, bool isHdrCapture)
    {
        string normalizedTargetName = NormalizeOptionText(targetTp.Name);
        if (string.IsNullOrEmpty(normalizedTargetName))
        {
            return null;
        }

        double assetScale = curRegion.Width / 1920.0;
        var roi = _assets.MapChooseIconRoi;
        var textSearchRect = new Rect(
            roi.Right - (int)Math.Round(12 * assetScale),
            roi.Y,
            (int)Math.Round(280 * assetScale),
            roi.Height).ClampTo(curRegion.SrcMat);
        if (textSearchRect.Width <= 10 || textSearchRect.Height <= 8)
        {
            return null;
        }

        return TryMatchUniqueOptionInColumn(curRegion, targetTp, normalizedTargetName, textSearchRect, assetScale, isHdrCapture, useLabFilter: !isHdrCapture)
            ?? TryMatchUniqueOptionInColumn(curRegion, targetTp, normalizedTargetName, textSearchRect, assetScale, isHdrCapture, useLabFilter: isHdrCapture);
    }

    private OptionCandidate? TryMatchUniqueOptionInColumn(
        ImageRegion curRegion,
        GiTpPosition targetTp,
        string normalizedTargetName,
        Rect textSearchRect,
        double assetScale,
        bool isHdrCapture,
        bool useLabFilter)
    {
        bool HasPillBackground(Rect rect)
        {
            int pad = (int)Math.Round(4 * assetScale);
            int iconSize = Math.Max(rect.Height + pad * 2, (int)Math.Round(32 * assetScale));
            int iconRight = Math.Max(0, rect.X - pad);
            var syntheticIconRect = new Rect(
                Math.Max(0, iconRight - iconSize),
                Math.Max(0, rect.Y + rect.Height / 2 - iconSize / 2),
                Math.Max(1, Math.Min(iconSize, iconRight)),
                iconSize);
            return BigMapBottomRightAreaReader.HasOptionRowVisualSignature(curRegion.SrcMat, syntheticIconRect, isHdrCapture);
        }

        var matches = new List<(string Text, Rect TextRect)>();
        if (!useLabFilter)
        {
            var textRegions = curRegion.FindMulti(RecognitionObject.Ocr(textSearchRect));
            try
            {
                foreach (var region in textRegions)
                {
                    string clean = CleanOptionDisplayText(region.Text);
                    if (clean.Length > 1 && clean.Length <= 24 && IsStrongNameMatch(NormalizeOptionText(clean), normalizedTargetName))
                    {
                        var rect = region.ToRect().ClampTo(curRegion.SrcMat);
                        if (rect.Width > 0 && rect.Height > 0 && HasPillBackground(rect))
                        {
                            matches.Add((clean, rect));
                        }
                    }
                }
            }
            finally
            {
                textRegions.ForEach(region => region.Dispose());
            }
        }
        else
        {
            using var labCol = BigMapBottomRightAreaReader.PreprocessOptionColumnForOcr(curRegion.SrcMat, textSearchRect);
            if (labCol is null)
            {
                return null;
            }

            var ocrResult = OcrFactory.Paddle.OcrResult(labCol);
            foreach (var ocrRegion in ocrResult.Regions)
            {
                string clean = CleanOptionDisplayText(ocrRegion.Text);
                if (clean.Length > 1 && clean.Length <= 24 && IsStrongNameMatch(NormalizeOptionText(clean), normalizedTargetName))
                {
                    var localRect = ocrRegion.Rect.BoundingRect().ClampTo(labCol);
                    if (localRect.Width > 0 && localRect.Height > 0)
                    {
                        var rect = (localRect + textSearchRect.Location).ClampTo(curRegion.SrcMat);
                        if (rect.Width > 0 && rect.Height > 0 && HasPillBackground(rect))
                        {
                            matches.Add((clean, rect));
                        }
                    }
                }
            }
        }

        if (matches.Count != 1 || matches[0].TextRect.Width <= 0 || matches[0].TextRect.Height <= 0)
        {
            return null;
        }

        var textRect = matches[0].TextRect;
        int horizontalPadding = (int)Math.Round(12 * assetScale);
        int verticalPadding = (int)Math.Round(8 * assetScale);
        int minClickWidth = (int)Math.Round(220 * assetScale);
        var clickRect = new Rect(
            textRect.X - horizontalPadding,
            textRect.Y - verticalPadding,
            Math.Max(minClickWidth, textRect.Width + horizontalPadding * 2),
            textRect.Height + verticalPadding * 2).ClampTo(curRegion.SrcMat);
        if (clickRect.Width <= 10 || clickRect.Height <= 8)
        {
            return null;
        }

        return new OptionCandidate
        {
            IconType = GetCanonicalTargetType(targetTp.Type),
            Text = matches[0].Text,
            IconRect = new Rect(_assets.MapChooseIconRoi.X, clickRect.Y, _assets.MapChooseIconRoi.Width, clickRect.Height),
            ClickRect = clickRect,
        };
    }

    private static string TryReadOptionText(ImageRegion curRegion, int x, int y, int width, int height, bool isHdrCapture)
    {
        if (!isHdrCapture)
        {
            using var labMat = BigMapBottomRightAreaReader.PreprocessOptionRowText(curRegion.SrcMat, new Rect(x, y, width, height));
            if (labMat is not null)
            {
                var ocr = OcrFactory.Paddle;
                string clean = CleanOptionDisplayText(ocr.OcrWithoutDetector(labMat));
                if (clean.Length > 1)
                {
                    return clean;
                }

                clean = CleanOptionDisplayText(ocr.OcrResult(labMat).Text);
                if (clean.Length > 1)
                {
                    return clean;
                }
            }
        }

        using var ra = curRegion.DeriveCrop(x, y, width, height);
        using var plainRegion = ra.Find(new RecognitionObject
        {
            RecognitionType = RecognitionTypes.Ocr,
        });
        return CleanOptionDisplayText(plainRegion.Text);
    }

    private static string CleanOptionDisplayText(string? text)
        => string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace(">", string.Empty, StringComparison.Ordinal)
                .Replace("＞", string.Empty, StringComparison.Ordinal)
                .Trim();

    private static OptionCandidate? ChooseBestCandidate(List<OptionCandidate> candidates, GiTpPosition? targetTp)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var ordered = candidates.OrderBy(c => c.IconRect.Y).ToList();
        if (targetTp is null)
        {
            return ordered[0];
        }

        string canonicalTargetType = GetCanonicalTargetType(targetTp.Type);
        bool hasKnownType = HasKnownChooseIconType(targetTp.Type);
        string normalizedTargetName = NormalizeOptionText(targetTp.Name);
        OptionCandidate? best = null;
        int bestScore = int.MinValue;

        foreach (var candidate in ordered)
        {
            bool typeMatches = hasKnownType
                               && string.Equals(candidate.IconType, canonicalTargetType, StringComparison.Ordinal);
            string normalizedCand = NormalizeOptionText(candidate.Text);
            bool strongName = IsStrongNameMatch(normalizedCand, normalizedTargetName);
            if (!typeMatches && !strongName)
            {
                continue;
            }

            int nameOverlapChars = string.IsNullOrEmpty(normalizedTargetName)
                ? 0
                : normalizedCand.Count(ch => normalizedTargetName.Contains(ch));
            int score = (typeMatches ? 100 : 0) + (strongName ? 50 : 0) + nameOverlapChars;
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }
}
