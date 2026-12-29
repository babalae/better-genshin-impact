using BetterGenshinImpact.GameTask.AutoTrackPath;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>每次传送创建独立快照，重试沿用相同设置，配置变更在下次传送时生效。</summary>
internal sealed class GeminiTeleportSettings
{
    internal GeminiTeleportSettings(TpConfig config)
    {
        var gemini = config.Gemini;
        OperationDelayScale = config.TeleportOperationDelayPercentage / 100d;
        lock (gemini.CalibrationLock)
        {
            ResetVersion = gemini.ResetVersion;
            MinZoomLevel = gemini.MinZoomLevel;
            MaxZoomLevel = gemini.MaxZoomLevel;
            RecognitionDelayScale = gemini.RecognitionDelayScale;
            EnableWheelZoom = gemini.EnableWheelZoom;
            WheelZoomMaxDelta = gemini.WheelZoomMaxDelta;
            AllowDragOutsideWindow = gemini.AllowDragOutsideWindow;
            UseFastOpenMap = gemini.UseFastOpenMap;
            DebugProbeMode = gemini.DebugProbeMode;
            CostSwitchAreaMs = gemini.CostSwitchAreaMs;
            CostZoomSliderBaseMs = gemini.CostZoomSliderBaseMs;
            CostZoomWheelBaseMs = gemini.CostZoomWheelBaseMs;
            CostDragFixedMs = gemini.CostDragFixedMs;
            CostDragMsPer100Px = gemini.CostDragMsPer100Px;
            CostLocalLocateMs = gemini.CostLocalLocateMs;
            CostSecondarySelectMs = gemini.CostSecondarySelectMs;
        }
    }

    internal int ResetVersion { get; }

    // 旧版拖图参数可能为 2.66 或 2.661。基米的几何直点、规划和拖图统一使用实测比例，
    // 地标定位则直接使用本帧拟合的世界视口。两者都不回写原传送设置。
    public double MapScaleFactor => TeleportClickSafeZone.CalibratedMapScaleFactor;

    public const double MinDelayScale = GeminiTeleportConfig.MinDelayScale;
    public const double DefaultDelayScale = GeminiTeleportConfig.DefaultDelayScale;
    public const double MaxDelayScale = GeminiTeleportConfig.MaxDelayScale;
    public const double DefaultCostSecondarySelectMs = GeminiTeleportConfig.DefaultCostSecondarySelectMs;
    public const double DefaultCostDragMsPer100Px = GeminiTeleportConfig.DefaultCostDragMsPer100Px;
    public const int DefaultCompletionPollIntervalMilliseconds = 200;

    /// <summary>最大缩放等级（1.0~6.0，数值越大地图缩得越小）。</summary>
    public double MaxZoomLevel { get; }

    /// <summary>最小缩放等级（1.0~6.0，相邻传送点附近的最放大下限）。</summary>
    public double MinZoomLevel { get; }

    /// <summary>传送整体操作延时档位，控制键鼠输入节奏。</summary>
    public double OperationDelayScale { get; }

    /// <summary>传送整体识别延时档位，控制画面识别等待和超时。</summary>
    public double RecognitionDelayScale { get; }

    /// <summary>小幅度缩放优先使用鼠标滚轮。</summary>
    public bool EnableWheelZoom { get; }

    /// <summary>滚轮缩放最大差值（0.1~2.5，|Δz| ≤ 该阈值时优先滚轮，否则走滑块）。</summary>
    public double WheelZoomMaxDelta { get; }

    /// <summary>允许拖动地图时鼠标超出游戏窗口（最高到当前显示器安全边界，窗口模式下可拉长单步跑道）。</summary>
    public bool AllowDragOutsideWindow { get; }

    /// <summary>使用聊天框、点击小地图和打开地图键的组合动作快速打开大地图，默认关闭。</summary>
    public bool UseFastOpenMap { get; }

    /// <summary>控制 Debug 级别的分阶段耗时摘要，常规传送结果日志不受影响。</summary>
    public bool DebugProbeMode { get; }

    public double CostSwitchAreaMs { get; }
    public double CostZoomSliderBaseMs { get; }
    public double CostZoomWheelBaseMs { get; }
    public double CostDragFixedMs { get; }
    public double CostDragMsPer100Px { get; }
    public double CostLocalLocateMs { get; }
    public double CostSecondarySelectMs { get; }

    public static double NormalizeDelayScale(double value)
        => double.IsFinite(value) ? System.Math.Clamp(value, MinDelayScale, MaxDelayScale) : DefaultDelayScale;

    internal GeminiDelayProfile CreateDelayProfile()
        => GeminiDelayProfile.Create(OperationDelayScale, RecognitionDelayScale);
}
