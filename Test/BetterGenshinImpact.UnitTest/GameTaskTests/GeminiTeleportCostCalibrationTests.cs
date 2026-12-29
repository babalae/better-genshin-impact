using System.Text.Json;
using BetterGI.Plugin.GeminiTeleport;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

public class GeminiTeleportCostCalibrationTests
{
    [Fact]
    public void SuccessfulAttemptPublishesSevenWeightsOnceForNextTeleport()
    {
        var tp = new TpConfig();
        var config = tp.Gemini;
        var current = new GeminiTeleportSettings(tp);
        var calibration = new TeleportCostCalibration();
        int changes = 0;
        config.PropertyChanged += (_, _) => changes++;
        calibration.BeginAttempt(current.CreateDelayProfile());
        calibration.RecordSwitch(AreaSwitchKind.TeyvatSameMap, 165, 190);
        calibration.RecordSlider(320, movedCursorBack: true);
        calibration.RecordWheel(144, 4);
        calibration.RecordDrag(beforeBrakeMs: 214, movingMs: 84, settleMs: 75, steps: 10);
        calibration.RecordLocalLocate(35);
        calibration.RecordSecondary(500);
        Assert.Equal(0, changes);

        calibration.Publish(config, current.ResetVersion);
        calibration.Publish(config, current.ResetVersion);
        Assert.Equal(7, changes);
        Assert.Equal(595, current.CostSwitchAreaMs);
        Assert.Equal(55, current.CostLocalLocateMs);
        var options = ConfigService.JsonOptions;
        var saved = JsonSerializer.SerializeToElement(tp, options);
        var next = new GeminiTeleportSettings(saved.Deserialize<TpConfig>(options)!);
        Assert.Equal(600.25, next.CostSwitchAreaMs);
        Assert.Equal(282, next.CostZoomSliderBaseMs);
        Assert.Equal(81, next.CostZoomWheelBaseMs);
        Assert.Equal(215.75, next.CostDragFixedMs);
        Assert.Equal(10.1, next.CostDragMsPer100Px, 8);
        Assert.Equal(54, next.CostLocalLocateMs);
        Assert.Equal(590.25, next.CostSecondarySelectMs);
    }

    [Theory]
    [InlineData(0.2, 0.2, true)]
    [InlineData(0.2, 3.0, false)]
    [InlineData(1.0, 1.0, true)]
    [InlineData(2.0, 0.4, true)]
    [InlineData(3.0, 3.0, false)]
    public void EstimatedDurationDoesNotFeedDelayScaleBackIntoWeights(double operation, double recognition, bool returnCursor)
    {
        var d = GeminiDelayProfile.Create(operation, recognition);
        var config = new GeminiTeleportConfig { CostSwitchAreaMs = 900 };
        var cp = new CostModelParams(900, 280, 80, 215, 10, 55, true, 1.1, 0.1, d, 1);
        var calibration = new TeleportCostCalibration();
        calibration.BeginAttempt(d);
        calibration.RecordSwitch(AreaSwitchKind.TeyvatSameMap, 900 + CostModelParams.SwitchDelta(d) - d.TeyvatDragReadyAfterClickMs,
            d.TeyvatDirectClickOrZoomReadyAfterClickMs);
        double sliderMs = TeleportPathPlanner.EstimateZoomCostMs(2.0, 5.0, cp);
        double skippedMs = returnCursor ? 0 : d.OperationStepDelayMs + d.SliderPostMoveSettleMs;
        calibration.RecordSlider(sliderMs - skippedMs, returnCursor);
        calibration.RecordWheel(TeleportPathPlanner.EstimateZoomCostMs(2.0, 2.5, cp), 5);
        double movingMs = CostModelParams.DragDistanceFactor(d, 15) * 10;
        calibration.RecordDrag(215 + CostModelParams.DragFixedDelta(d) + movingMs - d.DragMinBrakeHoldMs,
            movingMs, d.DragMinBrakeHoldMs, 15);
        calibration.RecordSecondary(595 + CostModelParams.SecondaryDelta(d));
        calibration.Publish(config, config.ResetVersion);

        Assert.Equal(900, config.CostSwitchAreaMs, 8);
        Assert.Equal(280, config.CostZoomSliderBaseMs, 8);
        Assert.Equal(80, config.CostZoomWheelBaseMs, 8);
        Assert.Equal(215, config.CostDragFixedMs, 8);
        Assert.Equal(10, config.CostDragMsPer100Px, 8);
        Assert.Equal(595, config.CostSecondarySelectMs, 8);
    }

    [Fact]
    public void RetryDiscardsFailedAttemptAndPauseDiscardsWholeAttempt()
    {
        var config = new GeminiTeleportConfig();
        var calibration = new TeleportCostCalibration();
        calibration.BeginAttempt(GeminiDelayProfile.Default);
        calibration.RecordLocalLocate(100);
        calibration.BeginAttempt(GeminiDelayProfile.Default);
        calibration.RecordLocalLocate(80);
        calibration.Interrupt();
        calibration.RecordLocalLocate(90);
        calibration.Publish(config, config.ResetVersion);
        Assert.Equal(55, config.CostLocalLocateMs);

        calibration.BeginAttempt(GeminiDelayProfile.Default);
        calibration.RecordLocalLocate(100);
        calibration.BeginAttempt(GeminiDelayProfile.Default);
        calibration.RecordLocalLocate(35);
        calibration.Publish(config, config.ResetVersion);
        Assert.Equal(54, config.CostLocalLocateMs);
    }

    [Fact]
    public void ResetInvalidatesRunningAttemptButNewAttemptCanLearn()
    {
        var tp = new TpConfig();
        var config = tp.Gemini;
        var old = new GeminiTeleportSettings(tp);
        var calibration = new TeleportCostCalibration();
        calibration.BeginAttempt(old.CreateDelayProfile());
        calibration.RecordLocalLocate(90);
        config.Reset();
        calibration.Publish(config, old.ResetVersion);
        Assert.Equal(55, config.CostLocalLocateMs);

        var current = new GeminiTeleportSettings(tp);
        calibration.BeginAttempt(current.CreateDelayProfile());
        calibration.RecordLocalLocate(35);
        calibration.Publish(config, current.ResetVersion);
        Assert.Equal(54, config.CostLocalLocateMs);
    }

    [Fact]
    public void InvalidSamplesAndOtherMapTypesCannotChangeWeights()
    {
        var config = new GeminiTeleportConfig();
        int changes = 0;
        config.PropertyChanged += (_, _) => changes++;
        var calibration = new TeleportCostCalibration();
        calibration.BeginAttempt(GeminiDelayProfile.Default);
        calibration.RecordSwitch(AreaSwitchKind.CrossToIndependentMap, 100, 900);
        calibration.RecordSwitch(AreaSwitchKind.IndependentToTeyvat, 100, 900);
        calibration.RecordSwitch(AreaSwitchKind.StandaloneOrRecovery, 100, 900);
        calibration.RecordSlider(double.NaN, false);
        calibration.RecordSlider(0, false);
        calibration.RecordWheel(140, 0);
        calibration.RecordWheel(140, 11);
        calibration.RecordDrag(100, 110, 10, 10);
        calibration.RecordDrag(150, 50, 10, 2);
        calibration.RecordDrag(150, 50, 10, 41);
        calibration.RecordLocalLocate(double.PositiveInfinity);
        calibration.RecordLocalLocate(-1);
        calibration.RecordLocalLocate(1000);
        calibration.RecordSecondary(5000);
        calibration.Publish(config, config.ResetVersion);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void MultipleSamplesUseOrderedBoundedEmaAndNotifyOnce()
    {
        var config = new GeminiTeleportConfig();
        int changes = 0;
        config.PropertyChanged += (_, _) => changes++;
        var calibration = new TeleportCostCalibration();
        calibration.BeginAttempt(GeminiDelayProfile.Default);
        calibration.RecordLocalLocate(180);
        calibration.RecordLocalLocate(35);
        calibration.Publish(config, config.ResetVersion);
        // 180 ms 先按当前值的两倍限幅，55 → 57.75 → 56.6125。
        Assert.Equal(56.6125, config.CostLocalLocateMs, 8);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void ConcurrentAttemptsMergeWithLatestWeights()
    {
        var config = new GeminiTeleportConfig();
        Parallel.For(0, 16, _ =>
        {
            var calibration = new TeleportCostCalibration();
            calibration.BeginAttempt(GeminiDelayProfile.Default);
            calibration.RecordLocalLocate(35);
            calibration.Publish(config, config.ResetVersion);
        });
        Assert.Equal(35 + 20 * Math.Pow(0.95, 16), config.CostLocalLocateMs, 8);
    }
}
