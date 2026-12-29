using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 大地图缩放执行器：
/// 小幅度缩放优先使用滚轮，按步距偏差调整 EMA 收敛速度；大幅度缩放和滚轮兜底使用滑块。
/// 操作档位控制滚轮和滑块节奏，识别档位控制滚轮和滑块缩放后的画面停稳等待。
/// </summary>
internal sealed class MapZoomExecutor
{
    private const int ZoomButtonX1080 = 47;
    // 1080p 把手模板覆盖 x=35..60，x=62 仍可拖动且光标避开模板取样区。
    internal const double SliderDragX1080 = ZoomButtonX1080 + 15.0d;
    internal const int MaxWheelNotchesSingleShot = 10;
    private static readonly object CalibLock = new();
    private static double _wheelZoomPerNotch = 0.085;
    private static double _sliderBiasZoom = 0.0;

    private readonly GeminiRuntime _runtime;
    private readonly TpConfig _tpConfig;
    private readonly GeminiTeleportSettings _settings;
    private readonly ILogger _logger;
    private readonly CancellationToken _ct;
    private readonly GeminiDelayProfile _delays;
    private readonly Func<ImageRegion, double?> _measureFrameZoom;

    public MapZoomExecutor(
        GeminiRuntime runtime,
        TpConfig tpConfig,
        GeminiTeleportSettings settings,
        GeminiDelayProfile delays,
        Func<ImageRegion, double?> measureFrameZoom,
        ILogger logger,
        CancellationToken ct)
    {
        _runtime = runtime;
        _tpConfig = tpConfig;
        _settings = settings;
        _logger = logger;
        _ct = ct;
        _delays = delays;
        _measureFrameZoom = measureFrameZoom;
    }

    public static double CurrentWheelZoomPerNotch
    {
        get
        {
            lock (CalibLock)
            {
                return _wheelZoomPerNotch;
            }
        }
    }

    private static double CurrentSliderBiasZoom
    {
        get
        {
            lock (CalibLock)
            {
                return _sliderBiasZoom;
            }
        }
    }

    public async Task<double> AdjustZoomAsync(
        double currentZoom,
        double targetZoom,
        Func<double> measureZoom,
        TeleportProbeSession? probe = null,
        bool moveCursorToCenterAfter = true,
        double? maxAllowedZoom = null,
        bool isUndergroundDarkened = false)
    {
        _ct.ThrowIfCancellationRequested();
        targetZoom = Math.Clamp(targetZoom, 1.0d, 6.0d);
        if (currentZoom is not (>= 1.0d and <= 6.0d))
        {
            currentZoom = measureZoom();
        }

        if (IsZoomAtTarget(currentZoom, targetZoom, _tpConfig.PrecisionThreshold, maxAllowedZoom))
        {
            return currentZoom;
        }

        double delta = Math.Abs(targetZoom - currentZoom);
        int estNotches = (int)Math.Round(delta / Math.Max(0.02, CurrentWheelZoomPerNotch));
        if (_settings.EnableWheelZoom && delta <= _settings.WheelZoomMaxDelta && estNotches <= MaxWheelNotchesSingleShot)
        {
            double afterWheel = await AdjustByWheelAsync(currentZoom, targetZoom, measureZoom, probe, maxAllowedZoom);
            double remaining = Math.Abs(afterWheel - targetZoom);
            if (IsZoomAtTarget(afterWheel, targetZoom, Math.Max(_tpConfig.PrecisionThreshold, 0.12d), maxAllowedZoom))
            {
                return afterWheel;
            }

            // 仍未到位（如误差偏大或需要继续微调）
            if (remaining <= _settings.WheelZoomMaxDelta && Math.Abs(afterWheel - currentZoom) >= 0.03d)
            {
                afterWheel = await AdjustByWheelAsync(afterWheel, targetZoom, measureZoom, probe, maxAllowedZoom);
                if (IsZoomAtTarget(afterWheel, targetZoom, Math.Max(_tpConfig.PrecisionThreshold, 0.12d), maxAllowedZoom))
                {
                    return afterWheel;
                }
            }

            _logger.LogDebug("[GeminiZoom] 滚轮未完全到位({Cur:0.00}→{Target:0.00})，回退滑块补齐", afterWheel, targetZoom);
            return await AdjustBySliderAsync(afterWheel, targetZoom, probe, moveCursorToCenterAfter, maxAllowedZoom, isUndergroundDarkened);
        }

        return await AdjustBySliderAsync(currentZoom, targetZoom, probe, moveCursorToCenterAfter, maxAllowedZoom, isUndergroundDarkened);
    }

    private async Task<double> AdjustByWheelAsync(
        double currentZoom,
        double targetZoom,
        Func<double> measureZoom,
        TeleportProbeSession? probe,
        double? maxAllowedZoom)
    {
        long startTick = Stopwatch.GetTimestamp();
        // 光标置于地图安全中心再滚动
        MoveTo1080P(960, 540);
        await PreciseDelayHelper.DelayAsync(_runtime, _delays.WheelPreScrollDelayMs, _ct);

        // 缩放语义：1.0 最大(放大), 6.0 最小(缩小)；向下滚(-1)增大 zoomLevel，向上滚(+1)减小 zoomLevel
        int sign = targetZoom > currentZoom ? -1 : 1;
        double perNotch = CurrentWheelZoomPerNotch;
        int notches = Math.Clamp((int)Math.Round(Math.Abs(targetZoom - currentZoom) / Math.Max(0.02, perNotch)), 1, MaxWheelNotchesSingleShot);

        int intervalMs = _delays.WheelNotchIntervalMs;
        for (int i = 0; i < notches; i++)
        {
            _ct.ThrowIfCancellationRequested();
            _runtime.Input.Foreground.Mouse.VerticalScroll(sign);
            if (i + 1 < notches)
            {
                await PreciseDelayHelper.DelayAsync(_runtime, intervalMs, _ct);
            }
        }

        await PreciseDelayHelper.DelayAsync(_runtime, _delays.WheelSettleMs, _ct);
        double afterZoom = measureZoom();
        double actualDelta = afterZoom - currentZoom;

        if (actualDelta * (targetZoom - currentZoom) > 0 && Math.Abs(actualDelta) >= 0.03d)
        {
            if (IsZoomAtTarget(afterZoom, targetZoom, Math.Max(_tpConfig.PrecisionThreshold, 0.12d), maxAllowedZoom))
            {
                _runtime.Calibration.RecordWheel(Stopwatch.GetElapsedTime(startTick).TotalMilliseconds, notches);
            }
            double measuredPerNotch = Math.Clamp(Math.Abs(actualDelta) / notches, 0.02d, 0.25d);
            lock (CalibLock)
            {
                double relDiff = Math.Abs(measuredPerNotch - _wheelZoomPerNotch) / Math.Max(0.02d, _wheelZoomPerNotch);
                double alpha = relDiff > 0.25d ? 0.7d : 0.3d;
                _wheelZoomPerNotch = Math.Clamp(_wheelZoomPerNotch * (1.0d - alpha) + measuredPerNotch * alpha, 0.02d, 0.25d);
            }
        }

        probe?.RecordZoom("wheel");
        return afterZoom;
    }

    public async Task<double> AdjustBySliderAsync(
        double currentZoom,
        double targetZoom,
        TeleportProbeSession? probe = null,
        bool moveCursorToCenterAfter = true,
        double? maxAllowedZoom = null,
        bool isUndergroundDarkened = false)
    {
        if (currentZoom is not (>= 1.0d and <= 6.0d))
        {
            throw new RetryException("无法读取滑块拖动前的缩放档位");
        }

        targetZoom = Math.Clamp(targetZoom, 1.0d, 6.0d);
        double bias = (targetZoom > 1.05d && targetZoom < 5.95d) ? CurrentSliderBiasZoom : 0.0d;
        double aimedZoom = Math.Clamp(targetZoom - bias, 1.0d, 6.0d);

        double targetY = _tpConfig.ZoomStartY + (_tpConfig.ZoomEndY - _tpConfig.ZoomStartY) * (aimedZoom - 1.0d) / 5.0d;
        var sampleBefore = new Vec3b[MapDragExecutor.MapSamplePointCount];
        int opDelay = _delays.OperationStepDelayMs;
        double targetTolerance = Math.Max(_tpConfig.PrecisionThreshold, 0.15d);
        double afterZoom;
        for (int attempt = 0; ; attempt++)
        {
            long startTick = Stopwatch.GetTimestamp();
            double initialY = _tpConfig.ZoomStartY + (_tpConfig.ZoomEndY - _tpConfig.ZoomStartY) * (currentZoom - 1.0d) / 5.0d;
            double zoomDelta = Math.Abs(currentZoom - targetZoom);
            bool hasSampleBefore = TryCaptureSliderCanvasSamples(sampleBefore);
            bool sampleIsFlat = hasSampleBefore && MapDragExecutor.IsMapSampleFlat(sampleBefore, MapDragExecutor.MapSampleThreshold(10, isUndergroundDarkened));

            MoveTo1080P(SliderDragX1080, initialY);
            await PreciseDelayHelper.DelayAsync(_runtime, opDelay, _ct);
            try
            {
                _runtime.PressLeft();
                await PreciseDelayHelper.DelayAsync(_runtime, opDelay, _ct);
                MoveTo1080P(SliderDragX1080, targetY);
                await PreciseDelayHelper.DelayAsync(_runtime, opDelay, _ct);
            }
            finally
            {
                _runtime.ReleaseLeft();
            }

            if (moveCursorToCenterAfter)
            {
                await PreciseDelayHelper.DelayAsync(_runtime, opDelay, _ct);
                MoveTo1080P(960, 540);
                await PreciseDelayHelper.DelayAsync(_runtime, _delays.SliderPostMoveSettleMs, _ct);
            }

            var (settled, sampledZoom) = await WaitSliderCanvasSettleAsync(
                hasSampleBefore ? sampleBefore : null, sampleIsFlat, zoomDelta, targetZoom,
                maxAllowedZoom, cursorOnSlider: !moveCursorToCenterAfter, isUndergroundDarkened: isUndergroundDarkened);
            if (settled && sampledZoom is double settledZoom)
            {
                afterZoom = settledZoom;
                if ((afterZoom - currentZoom) * (targetZoom - currentZoom) > 0 && Math.Abs(afterZoom - currentZoom) >= 0.03d)
                {
                    _runtime.Calibration.RecordSlider(Stopwatch.GetElapsedTime(startTick).TotalMilliseconds, moveCursorToCenterAfter);
                }
                break;
            }

            // 超时边缘补采一帧，避免画布刚好晚几毫秒完成渲染时把已到位的结果误判成失败重试。
            double? fallbackZoom = TryReadZoomAfterTimeout(moveCursorOffSlider: !moveCursorToCenterAfter);
            if (IsZoomAtTarget(fallbackZoom, targetZoom, targetTolerance, maxAllowedZoom))
            {
                afterZoom = fallbackZoom!.Value;
                _logger.LogDebug("[GeminiZoom] 滑块缩放超时后补读确认已到位 target={Target:0.00} actual={Actual:0.00}",
                    targetZoom, afterZoom);
                break;
            }

            if (fallbackZoom is double nearZoom && nearZoom is >= 1.0d and <= 6.0d
                && Math.Abs(nearZoom - targetZoom) <= 0.35d
                && maxAllowedZoom is double maxZ && nearZoom > maxZ)
            {
                if (targetZoom > 1.15d && targetZoom < 5.85d)
                {
                    double observedBias = Math.Clamp(nearZoom - aimedZoom, -0.18d, 0.18d);
                    lock (CalibLock)
                    {
                        _sliderBiasZoom = Math.Clamp(_sliderBiasZoom * 0.4 + observedBias * 0.6, -0.18d, 0.18d);
                    }
                }

                if (_settings.EnableWheelZoom)
                {
                    double nudged = await AdjustByWheelAsync(
                        nearZoom, Math.Clamp(targetZoom - 0.05d, 1.0d, maxZ), () => _measureFrameZoom(CaptureFrame()) ?? nearZoom, probe, maxAllowedZoom);
                    if (IsZoomAtTarget(nudged, targetZoom, targetTolerance, maxAllowedZoom))
                    {
                        afterZoom = nudged;
                        _logger.LogDebug("[GeminiZoom] 滑块略超上限({Near:0.00}>{Max:0.00})，滚轮微调到位({Actual:0.00})",
                            nearZoom, maxZ, afterZoom);
                        break;
                    }
                }
            }

            if (attempt == 0 && fallbackZoom is double observedZoom && Math.Abs(observedZoom - currentZoom) <= 0.08d)
            {
                _logger.LogDebug("[GeminiZoom] 滑块拖动疑似被吞（target={Target:0.00} actual={Actual:0.00}），原地补拖一次",
                    targetZoom, observedZoom);
                currentZoom = observedZoom;
                continue;
            }

            _logger.LogDebug("[GeminiZoom] 滑块缩放停稳或到位确认超时 target={Target:0.00} actual={Actual:0.00}",
                targetZoom, fallbackZoom ?? sampledZoom);
            throw new RetryException("滑块缩放后的地图画布未能确认停稳或到位");
        }

        if (targetZoom > 1.15d && targetZoom < 5.85d && Math.Abs(afterZoom - targetZoom) <= 0.35d)
        {
            double observedBias = Math.Clamp(afterZoom - aimedZoom, -0.18d, 0.18d);
            lock (CalibLock)
            {
                _sliderBiasZoom = Math.Clamp(_sliderBiasZoom * 0.4 + observedBias * 0.6, -0.18d, 0.18d);
            }
        }

        probe?.RecordZoom("slider");
        return afterZoom;
    }

    private async Task<(bool Settled, double? Zoom)> WaitSliderCanvasSettleAsync(
        Vec3b[]? sampleBefore, bool sampleIsFlat, double zoomDelta, double targetZoom,
        double? maxAllowedZoom, bool cursorOnSlider, bool isUndergroundDarkened)
    {
        int sampleThreshold = MapDragExecutor.MapSampleThreshold(3, isUndergroundDarkened);
        var curSamples = new Vec3b[MapDragExecutor.MapSamplePointCount];
        var prevSamples = new Vec3b[MapDragExecutor.MapSamplePointCount];
        bool needsMotion = sampleBefore is not null && !sampleIsFlat && zoomDelta >= 0.25d;
        bool motionSeen = !needsMotion;
        bool isLargeZoom = zoomDelta >= 1.2d;
        int minSettleMs = _delays.GetSliderZoomMinSettleMs(isLargeZoom);
        int stableTimeoutMs = _delays.GetSliderZoomStableTimeoutMs(isLargeZoom);
        double targetTolerance = Math.Max(_tpConfig.PrecisionThreshold, 0.15d);
        const int pollMs = 13;
        int hits = 0;
        bool hasPrev = false;
        double? sampledZoom = null;
        long startTick = Stopwatch.GetTimestamp();
        long lastMotionTick = startTick;
        long settleTick = startTick;

        while (Stopwatch.GetElapsedTime(motionSeen ? settleTick : startTick).TotalMilliseconds
               < (motionSeen ? stableTimeoutMs : _delays.SliderZoomMotionWaitMs))
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                using var frame = _runtime.CaptureToRectArea();
                if (MapDragExecutor.TryCaptureCentralMapSamples(frame.SrcMat, curSamples))
                {
                    if (!motionSeen)
                    {
                        bool canvasMoved = MapDragExecutor.CountCloseMapSamples(curSamples, sampleBefore!, sampleThreshold) <= 9;
                        if (!canvasMoved && Stopwatch.GetElapsedTime(startTick).TotalMilliseconds >= 60)
                        {
                            double? earlyZoom = _measureFrameZoom(frame);
                            if (IsZoomAtTarget(earlyZoom, targetZoom, targetTolerance, maxAllowedZoom))
                            {
                                sampledZoom = earlyZoom;
                                canvasMoved = true;
                            }
                        }

                        if (canvasMoved)
                        {
                            motionSeen = true;
                            settleTick = lastMotionTick = Stopwatch.GetTimestamp();
                        }
                    }

                    if (motionSeen)
                    {
                        // 相邻帧至少 10 点一致，允许少量地名或图标渐显。
                        if (hasPrev && MapDragExecutor.CountCloseMapSamples(curSamples, prevSamples, sampleThreshold) >= 10)
                        {
                            hits++;
                        }
                        else
                        {
                            hits = 0;
                            lastMotionTick = Stopwatch.GetTimestamp();
                            sampledZoom = null;
                        }

                        if (hits >= 2 && Stopwatch.GetElapsedTime(lastMotionTick).TotalMilliseconds >= minSettleMs)
                        {
                            sampledZoom = _measureFrameZoom(frame);
                            if (IsZoomAtTarget(sampledZoom, targetZoom, targetTolerance, maxAllowedZoom))
                            {
                                return (true, sampledZoom);
                            }

                            if (cursorOnSlider && sampledZoom is not (>= 1.0d and <= 6.0d))
                            {
                                cursorOnSlider = false;
                                MoveTo1080P(960, 540);
                            }
                        }

                        (curSamples, prevSamples) = (prevSamples, curSamples);
                        hasPrev = true;
                    }
                }
                else
                {
                    hasPrev = false;
                    hits = 0;
                    sampledZoom = null;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                _logger.LogDebug(ex, "[GeminiZoom] 滑块缩放画布采样失败");
                hasPrev = false;
                hits = 0;
                sampledZoom = null;
            }

            await PreciseDelayHelper.DelayAsync(_runtime, pollMs, _ct);
        }

        return (false, sampledZoom);
    }

    internal static bool IsZoomAtTarget(double? measuredZoom, double targetZoom, double tolerance, double? maxAllowedZoom)
        => measuredZoom is >= 1.0d and <= 6.0d
           && Math.Abs(measuredZoom.Value - targetZoom) <= tolerance
           && (maxAllowedZoom is null || measuredZoom.Value <= maxAllowedZoom.Value);

    private double? TryReadZoomAfterTimeout(bool moveCursorOffSlider)
    {
        _ct.ThrowIfCancellationRequested();
        try
        {
            using var frame = _runtime.CaptureToRectArea();
            double? zoom = _measureFrameZoom(frame);
            if (zoom is >= 1.0d and <= 6.0d)
            {
                return zoom;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            _logger.LogDebug(ex, "[GeminiZoom] 超时补读缩放失败");
        }

        if (!moveCursorOffSlider)
        {
            return null;
        }

        try
        {
            MoveTo1080P(960, 540);
            using var retryFrame = _runtime.CaptureToRectArea();
            return _measureFrameZoom(retryFrame);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            _logger.LogDebug(ex, "[GeminiZoom] 移离滑块补读缩放失败");
            return null;
        }
    }

    private bool TryCaptureSliderCanvasSamples(Span<Vec3b> samples)
    {
        _ct.ThrowIfCancellationRequested();
        try
        {
            using var snapshot = _runtime.CaptureToRectArea();
            return MapDragExecutor.TryCaptureCentralMapSamples(snapshot.SrcMat, samples);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            _logger.LogDebug(ex, "[GeminiZoom] 滑块缩放画布采样失败");
            return false;
        }
    }

    public void MoveTo1080P(double x1080, double y1080)
        => FastInputHelper.MoveTo1080P(_runtime, x1080, y1080);
}
