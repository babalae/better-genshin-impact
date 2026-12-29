using BetterGenshinImpact.GameTask.AutoTrackPath;
using System;
using System.Collections.Generic;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>只暂存当前尝试中已确认生效的操作。成功后按发生顺序校准下一次规划的权重。</summary>
internal sealed class TeleportCostCalibration
{
    private enum Cost { Switch, Slider, Wheel, DragFixed, DragDistance, Locate, Secondary }

    private const double Alpha = 0.05;
    private readonly List<(Cost Kind, double Ms)> _samples = [];
    private GeminiDelayProfile _delays = GeminiDelayProfile.Default;
    private volatile bool _interrupted;

    internal void BeginAttempt(GeminiDelayProfile delays)
    {
        _samples.Clear();
        _interrupted = false;
        _delays = delays;
    }

    internal void Interrupt() => _interrupted = true;

    internal void RecordSwitch(AreaSwitchKind kind, double beforeClickMs, double afterClickMs)
    {
        // 规划只在提瓦特同图跳板间竞价。缩放可提前开始，估价时才扣掉它与拖动解锁的重叠。
        if (kind != AreaSwitchKind.TeyvatSameMap || !(beforeClickMs > 0 && afterClickMs > 0)) return;
        double readyMs = Math.Max(afterClickMs, _delays.TeyvatDragReadyAfterClickMs);
        Add(Cost.Switch, beforeClickMs + readyMs - CostModelParams.SwitchDelta(_delays));
    }

    internal void RecordSlider(double elapsedMs, bool movedCursorBack)
    {
        if (!(elapsedMs > 0)) return;
        // 滑块基准含回中前的一步等待和回中后的停稳。省去回中时补回同档等待再折算。
        double skippedMs = movedCursorBack ? 0 : _delays.OperationStepDelayMs + _delays.SliderPostMoveSettleMs;
        Add(Cost.Slider, elapsedMs + skippedMs - CostModelParams.SliderDelta(_delays));
    }

    internal void RecordWheel(double elapsedMs, int notches)
    {
        if (!(elapsedMs > 0) || notches is < 1 or > MapZoomExecutor.MaxWheelNotchesSingleShot) return;
        Add(Cost.Wheel, elapsedMs - CostModelParams.WheelStepsMs(_delays, notches) - CostModelParams.WheelDelta(_delays));
    }

    internal void RecordDrag(double beforeBrakeMs, double movingMs, double settleMs, int steps)
    {
        if (!(movingMs > 0 && beforeBrakeMs > movingMs && settleMs >= 0) ||
            steps is < 3 or > MapDragExecutor.MaxMoveSteps) return;

        // 只把实际移动的时间按步数归入距离项。停稳与刹车重叠，期间的定位另计。
        double fixedMs = beforeBrakeMs - movingMs + Math.Max(settleMs, _delays.DragMinBrakeHoldMs);
        Add(Cost.DragFixed, fixedMs - CostModelParams.DragFixedDelta(_delays));
        Add(Cost.DragDistance, movingMs / CostModelParams.DragDistanceFactor(_delays, steps));
    }

    internal void RecordLocalLocate(double elapsedMs) => Add(Cost.Locate, elapsedMs);

    internal void RecordSecondary(double elapsedMs)
    {
        if (elapsedMs > 0) Add(Cost.Secondary, elapsedMs - CostModelParams.SecondaryDelta(_delays));
    }

    private void Add(Cost kind, double ms)
    {
        if (!_interrupted && double.IsFinite(ms) && ms > 0) _samples.Add((kind, ms));
    }

    internal void Publish(GeminiTeleportConfig config, int resetVersion)
    {
        if (_interrupted || _samples.Count == 0) return;

        double Update(Cost kind, double current, double initial)
        {
            foreach (var sample in _samples)
            {
                // 排除偶发的长时间卡顿。单次观测最多让权重上浮 5%，保留正常的小幅变化。
                if (sample.Kind != kind || sample.Ms > 4 * Math.Max(initial, current)) continue;
                current += Alpha * (Math.Min(sample.Ms, current * 2) - current);
            }
            return current;
        }

        // 多个运行实例按当前值依次合并。只发布每项最终值，通过原有属性通知、防抖保存。
        lock (config.CalibrationLock)
        {
            if (_interrupted || config.ResetVersion != resetVersion) return;
            config.CostSwitchAreaMs = Update(Cost.Switch, config.CostSwitchAreaMs, GeminiTeleportConfig.DefaultCostSwitchAreaMs);
            config.CostZoomSliderBaseMs = Update(Cost.Slider, config.CostZoomSliderBaseMs, GeminiTeleportConfig.DefaultCostZoomSliderBaseMs);
            config.CostZoomWheelBaseMs = Update(Cost.Wheel, config.CostZoomWheelBaseMs, GeminiTeleportConfig.DefaultCostZoomWheelBaseMs);
            config.CostDragFixedMs = Update(Cost.DragFixed, config.CostDragFixedMs, GeminiTeleportConfig.DefaultCostDragFixedMs);
            config.CostDragMsPer100Px = Update(Cost.DragDistance, config.CostDragMsPer100Px, GeminiTeleportConfig.DefaultCostDragMsPer100Px);
            config.CostLocalLocateMs = Update(Cost.Locate, config.CostLocalLocateMs, GeminiTeleportConfig.DefaultCostLocalLocateMs);
            config.CostSecondarySelectMs = Update(Cost.Secondary, config.CostSecondarySelectMs, GeminiTeleportConfig.DefaultCostSecondarySelectMs);
            _samples.Clear();
        }
    }
}
