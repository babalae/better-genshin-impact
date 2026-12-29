using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

/// <summary>基米传送专用配置，数值在通知界面和触发保存前统一规范化。</summary>
public sealed partial class GeminiTeleportConfig : ObservableObject
{
    internal const double MinDelayScale = 0.2;
    internal const double DefaultDelayScale = 1;
    internal const double MaxDelayScale = 3;
    internal const double DefaultCostSwitchAreaMs = 595;
    internal const double DefaultCostZoomSliderBaseMs = 280;
    internal const double DefaultCostZoomWheelBaseMs = 80;
    internal const double DefaultCostDragFixedMs = 215;
    internal const double DefaultCostDragMsPer100Px = 10;
    internal const double DefaultCostLocalLocateMs = 55;
    internal const double DefaultCostSecondarySelectMs = 595;

    private double _minZoomLevel = 1;
    private double _maxZoomLevel = 6;
    private double _recognitionDelayScale = DefaultDelayScale;
    private double _wheelZoomMaxDelta = 1.1;

    // 原插件在最小值超过最大值时抬高上限，保持反序列化结果与 JSON 字段顺序无关。
    public double MinZoomLevel
    {
        get => _minZoomLevel;
        set
        {
            double min = ClampFinite(value, 1, 6, 1);
            if (min > MaxZoomLevel)
            {
                MaxZoomLevel = min;
            }

            SetProperty(ref _minZoomLevel, min);
        }
    }

    public double MaxZoomLevel
    {
        get => _maxZoomLevel;
        set => SetProperty(ref _maxZoomLevel, ClampFinite(value, MinZoomLevel, 6, 6));
    }

    public double RecognitionDelayScale
    {
        get => _recognitionDelayScale;
        set
        {
            // 识别延时按原插件的 0.2 倍档位取整，不改变公共传送操作间隔。
            double scale = ClampFinite(value, MinDelayScale, MaxDelayScale, DefaultDelayScale);
            SetProperty(ref _recognitionDelayScale, Math.Round(scale * 5, MidpointRounding.AwayFromZero) / 5);
        }
    }

    [ObservableProperty]
    private bool _enableWheelZoom = true;

    public double WheelZoomMaxDelta
    {
        get => _wheelZoomMaxDelta;
        set => SetProperty(ref _wheelZoomMaxDelta, ClampFinite(value, 0.1, 2.5, 1.1));
    }

    [ObservableProperty]
    private bool _allowDragOutsideWindow = true;

    [ObservableProperty]
    private bool _useFastOpenMap;

    [ObservableProperty]
    private bool _debugProbeMode = true;

    // 规划使用的耗时权重，单位毫秒。保留小数，避免小幅更新在持久化时丢失。
    private double _costSwitchAreaMs = DefaultCostSwitchAreaMs;
    private double _costZoomSliderBaseMs = DefaultCostZoomSliderBaseMs;
    private double _costZoomWheelBaseMs = DefaultCostZoomWheelBaseMs;
    private double _costDragFixedMs = DefaultCostDragFixedMs;
    private double _costDragMsPer100Px = DefaultCostDragMsPer100Px;
    private double _costLocalLocateMs = DefaultCostLocalLocateMs;
    private double _costSecondarySelectMs = DefaultCostSecondarySelectMs;

    public double CostSwitchAreaMs
    {
        get => _costSwitchAreaMs;
        set => SetProperty(ref _costSwitchAreaMs, ClampFinite(value, 50, 5000, DefaultCostSwitchAreaMs));
    }

    public double CostZoomSliderBaseMs
    {
        get => _costZoomSliderBaseMs;
        set => SetProperty(ref _costZoomSliderBaseMs, ClampFinite(value, 30, 3000, DefaultCostZoomSliderBaseMs));
    }

    public double CostZoomWheelBaseMs
    {
        get => _costZoomWheelBaseMs;
        set => SetProperty(ref _costZoomWheelBaseMs, ClampFinite(value, 20, 2000, DefaultCostZoomWheelBaseMs));
    }

    public double CostDragFixedMs
    {
        get => _costDragFixedMs;
        set => SetProperty(ref _costDragFixedMs, ClampFinite(value, 20, 3000, DefaultCostDragFixedMs));
    }

    public double CostDragMsPer100Px
    {
        get => _costDragMsPer100Px;
        set => SetProperty(ref _costDragMsPer100Px, ClampFinite(value, 1, 500, DefaultCostDragMsPer100Px));
    }

    public double CostLocalLocateMs
    {
        get => _costLocalLocateMs;
        set => SetProperty(ref _costLocalLocateMs, ClampFinite(value, 5, 1000, DefaultCostLocalLocateMs));
    }

    public double CostSecondarySelectMs
    {
        get => _costSecondarySelectMs;
        set => SetProperty(ref _costSecondarySelectMs, value <= 0 ? DefaultCostSecondarySelectMs
            : ClampFinite(value, 50, 3000, DefaultCostSecondarySelectMs));
    }

    // 旧传送尚未结束时也可重置。发布耗时样本前须在同一锁下核对快照版本。
    internal object CalibrationLock { get; } = new();
    internal int ResetVersion { get; private set; }

    public void Reset()
    {
        lock (CalibrationLock)
        {
            ResetVersion++;
            var defaults = new GeminiTeleportConfig();
            MinZoomLevel = defaults.MinZoomLevel;
            MaxZoomLevel = defaults.MaxZoomLevel;
            RecognitionDelayScale = defaults.RecognitionDelayScale;
            EnableWheelZoom = defaults.EnableWheelZoom;
            WheelZoomMaxDelta = defaults.WheelZoomMaxDelta;
            AllowDragOutsideWindow = defaults.AllowDragOutsideWindow;
            UseFastOpenMap = defaults.UseFastOpenMap;
            DebugProbeMode = defaults.DebugProbeMode;
            CostSwitchAreaMs = defaults.CostSwitchAreaMs;
            CostZoomSliderBaseMs = defaults.CostZoomSliderBaseMs;
            CostZoomWheelBaseMs = defaults.CostZoomWheelBaseMs;
            CostDragFixedMs = defaults.CostDragFixedMs;
            CostDragMsPer100Px = defaults.CostDragMsPer100Px;
            CostLocalLocateMs = defaults.CostLocalLocateMs;
            CostSecondarySelectMs = defaults.CostSecondarySelectMs;
        }
    }

    private static double ClampFinite(double value, double min, double max, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
