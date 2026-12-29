using System;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 按独立倍率解析键鼠操作节奏与画面识别等待。每次传送共享同一份倍率快照。
/// </summary>
internal sealed class GeminiDelayProfile
{
    public static GeminiDelayProfile Default { get; } = Create(1.0d, 1.0d);

    public double OperationDelayScale { get; }
    public double RecognitionDelayScale { get; }

    public int DragStepIntervalMs => Interpolate(OperationDelayScale, 1, 5, 16);
    public int OperationStepDelayMs => Interpolate(OperationDelayScale, 18, 25, 38);
    public int DragStep0HoldMs => Interpolate(OperationDelayScale, 25, 35, 48);
    public int DragMinBrakeHoldMs => Interpolate(OperationDelayScale, 75, 100, 135);
    public int ClickHoldMs => Interpolate(OperationDelayScale, 15, 20, 28);
    public int ClickPreDownMs => Interpolate(OperationDelayScale, 5, 6, 10);
    public int WheelPreScrollDelayMs => Interpolate(OperationDelayScale, 5, 10, 18);
    public int WheelNotchIntervalMs => Interpolate(OperationDelayScale, 2, 10, 20);
    public int SliderPostMoveSettleMs => Interpolate(OperationDelayScale, 10, 15, 25);
    public int OptionListClickPreDownMs => Interpolate(OperationDelayScale, 25, 35, 50);
    public int OptionListReclickPreDownMs => Interpolate(OperationDelayScale, 12, 15, 22);
    public int DragPreHoldMs => OperationStepDelayMs;

    public int SwallowProbeMs => Interpolate(RecognitionDelayScale, 220, 280, 360);
    public int FadeFirstDelayMs => Interpolate(RecognitionDelayScale, 200, 220, 280);
    public int FadeFirstPollMs => Math.Min(FadeFirstDelayMs, Interpolate(RecognitionDelayScale, 45, 60, 90));
    public int RepressGapMs => Interpolate(RecognitionDelayScale, 250, 280, 360);
    public int BigMapInputReadyDelayMs => Interpolate(RecognitionDelayScale, 50, 65, 90);
    public int UndergroundToGroundDelayMs => Interpolate(RecognitionDelayScale, 75, 95, 130);
    public int UndergroundToGroundPollTimeoutMs => Interpolate(RecognitionDelayScale, 250, 320, 450);
    public int WheelSettleMs => Interpolate(RecognitionDelayScale, 55, 75, 130);
    public int SliderZoomMotionWaitMs => Interpolate(RecognitionDelayScale, 160, 200, 280);
    public int SliderZoomMinSettleShortMs => Interpolate(RecognitionDelayScale, 35, 45, 70);
    public int SliderZoomMinSettleLongMs => Interpolate(RecognitionDelayScale, 70, 85, 120);
    public int SliderZoomStableTimeoutShortMs => Interpolate(RecognitionDelayScale, 180, 210, 300);
    public int SliderZoomStableTimeoutLongMs => Interpolate(RecognitionDelayScale, 260, 300, 420);
    public int TeyvatDirectClickOrZoomReadyAfterClickMs => Interpolate(RecognitionDelayScale, 160, 190, 250);
    public int TeyvatDragReadyAfterClickMs => Interpolate(RecognitionDelayScale, 510, 535, 595);
    public int TeyvatPostDrawerCloseSettleMs => Interpolate(RecognitionDelayScale, 25, 30, 45);
    public int CrossMapDragOrZoomReadyAfterClickMs => Interpolate(RecognitionDelayScale, 200, 230, 300);
    public int CrossMapDirectClickOrLocateReadyAfterClickMs => Interpolate(RecognitionDelayScale, 450, 480, 580);
    public int AreaDrawerOpenInitialDelayMs => Interpolate(RecognitionDelayScale, 100, 110, 140);
    public int AreaDrawerPollTimeoutMs => Interpolate(RecognitionDelayScale, 1000, 1100, 1500);
    public int AreaDrawerOcrFallbackDelayMs => Interpolate(RecognitionDelayScale, 220, 240, 320);
    public int AreaDrawerCloseInitialDelayMs => Interpolate(RecognitionDelayScale, 85, 95, 125);
    public int AreaDrawerCloseTimeoutMs => Interpolate(RecognitionDelayScale, 450, 500, 700);
    public int AreaStandaloneStableTimeoutMs => Interpolate(RecognitionDelayScale, 350, 400, 550);
    public int MoonCanonLongAnimTimeoutMs => Interpolate(RecognitionDelayScale, 6000, 7000, 9500);
    public int OptionListPopupDelayMs => Interpolate(RecognitionDelayScale, 250, 270, 350);
    public int OptionListRetryDelayMs => Interpolate(RecognitionDelayScale, 60, 70, 100);
    public int OptionListAppearTimeoutMs => Interpolate(RecognitionDelayScale, 1000, 1150, 1550);
    public int OptionListReclickGapMs => Interpolate(RecognitionDelayScale, 240, 270, 360);
    public int BasePopupTimeoutMs => Interpolate(RecognitionDelayScale, 500, 600, 850);
    public int ExtendedPopupTimeoutMs => Interpolate(RecognitionDelayScale, 1150, 1300, 1750);
    public int LoadingConfirmTimeoutMs => Interpolate(RecognitionDelayScale, 4500, 5000, 6500);
    public int LoadingScreenRequiredTimeoutMs => Interpolate(RecognitionDelayScale, 6000, 6600, 9000);
    public int UiConfirmRepressTimeoutMs => Interpolate(RecognitionDelayScale, 1800, 2000, 2600);
    public int NonTpDetectDelayMs => Interpolate(RecognitionDelayScale, 180, 200, 260);
    public int WhitePanelDismissDelayMs => Interpolate(RecognitionDelayScale, 210, 250, 330);
    public int PopupDismissAfterEscDelayMs => Interpolate(RecognitionDelayScale, 220, 250, 330);
    public int DragMotionWaitMs => Interpolate(RecognitionDelayScale, 130, 150, 220);
    public int DragStableTimeoutShortMs => Interpolate(RecognitionDelayScale, 250, 280, 400);
    public int DragStableTimeoutLongMs => Interpolate(RecognitionDelayScale, 320, 350, 500);
    public int DragMinSettleShortMs => Interpolate(RecognitionDelayScale, 25, 30, 45);
    public int DragMinSettleLongMs => Interpolate(RecognitionDelayScale, 65, 75, 110);
    public int DragMinSettleHighZoomMs => Interpolate(RecognitionDelayScale, 95, 110, 150);
    public int EdgeZoomSettleMs => Interpolate(RecognitionDelayScale, 100, 115, 160);
    public int ReturnMainUiPostDelayMs => Interpolate(RecognitionDelayScale, 400, 450, 600);
    public int BigMapRenderToleranceBaseMs => Interpolate(RecognitionDelayScale, 1500, 1600, 2200);
    public int BigMapRenderToleranceRetryStepMs => Interpolate(RecognitionDelayScale, 200, 220, 300);
    public int MoonCanonExtraBigMapRenderMs => Interpolate(RecognitionDelayScale, 4600, 5100, 6900);
    public int RetryOpenRenderWaitMs => Interpolate(RecognitionDelayScale, 1200, 1350, 1800);
    public int UnknownUiTryMapDelayMs => Interpolate(RecognitionDelayScale, 180, 200, 270);
    public int UnknownUiEscDelayMs => Interpolate(RecognitionDelayScale, 450, 500, 680);
    public int UnknownUiPollTimeoutMs => Interpolate(RecognitionDelayScale, 500, 560, 750);
    public int UnknownUiPostEscDelayMs => Interpolate(RecognitionDelayScale, 260, 300, 400);

    private GeminiDelayProfile(double operationDelayScale, double recognitionDelayScale)
    {
        OperationDelayScale = ClampScale(operationDelayScale);
        RecognitionDelayScale = ClampScale(recognitionDelayScale);
    }

    public static GeminiDelayProfile Create(double operationDelayScale, double recognitionDelayScale)
        => new(operationDelayScale, recognitionDelayScale);

    internal static int Interpolate(double scale, int v02, int v10, int v20, int minValue = 0)
    {
        double s = ClampScale(scale);
        double raw = s <= 1.0d
            ? v02 + (v10 - v02) * ((s - 0.2d) / 0.8d)
            : v10 + (v20 - v10) * (s - 1.0d);
        return Math.Max(minValue, (int)Math.Round(raw, MidpointRounding.AwayFromZero));
    }

    private static double ClampScale(double scale)
        => double.IsFinite(scale)
            ? Math.Clamp(scale, GeminiTeleportSettings.MinDelayScale, GeminiTeleportSettings.MaxDelayScale)
            : GeminiTeleportSettings.DefaultDelayScale;

    public int GetBigMapRenderToleranceMs(int retryCount)
        => BigMapRenderToleranceBaseMs + Math.Max(0, retryCount) * BigMapRenderToleranceRetryStepMs;

    public int GetRetryOpenTotalTimeoutMs(int baseTimeoutMs)
        => Interpolate(RecognitionDelayScale, baseTimeoutMs,
            (int)Math.Round(baseTimeoutMs * 1.1d), (int)Math.Round(baseTimeoutMs * 1.5d), minValue: 1000);

    public int GetDirectClickOrLocateReadyAfterClickMs(AreaSwitchKind kind)
        => kind == AreaSwitchKind.TeyvatSameMap
            ? TeyvatDirectClickOrZoomReadyAfterClickMs
            : CrossMapDirectClickOrLocateReadyAfterClickMs;

    public int GetDragReadyAfterClickMs(AreaSwitchKind kind)
        => kind is AreaSwitchKind.TeyvatSameMap or AreaSwitchKind.StandaloneOrRecovery
            ? TeyvatDragReadyAfterClickMs
            : CrossMapDragOrZoomReadyAfterClickMs;

    public int GetSliderZoomMinSettleMs(bool isLargeZoom)
        => isLargeZoom ? SliderZoomMinSettleLongMs : SliderZoomMinSettleShortMs;

    public int GetSliderZoomStableTimeoutMs(bool isLargeZoom)
        => isLargeZoom ? SliderZoomStableTimeoutLongMs : SliderZoomStableTimeoutShortMs;

    public int GetDragStableTimeoutMs(bool isLongDrag, bool isHighZoom = false)
        => isLongDrag || isHighZoom ? DragStableTimeoutLongMs : DragStableTimeoutShortMs;

    public int GetDragMinSettleMs(bool isLongDrag, bool isHighZoom = false)
    {
        if (isHighZoom)
        {
            return DragMinSettleHighZoomMs;
        }

        return isLongDrag ? DragMinSettleLongMs : DragMinSettleShortMs;
    }
}
