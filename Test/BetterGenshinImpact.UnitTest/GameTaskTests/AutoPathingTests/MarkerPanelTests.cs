using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.GameTask.AutoPathing.MapMarker;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPathingTests;

public class MarkerPanelTests
{
    private static readonly PinScreen Existing = new(PinState.ExistingStar, new Point(1812, 1008), TrackButton.Start);
    private static readonly PinScreen Tracked = new(PinState.ExistingStar, Tracking: TrackButton.Stop);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreationRequiresStableFramesAndSubmitsOnlyOnce(bool alreadySelected)
    {
        var flow = new PinFlow();
        var create = new PinScreen(PinState.Create, new Point(1674, 135));
        var submit = new PinScreen(PinState.CreateStar, new Point(1692, 1008));
        var map = new PinScreen(PinState.Map);
        Assert.False(flow.Advance(Existing));
        Assert.False(flow.Advance(Existing));
        if (!alreadySelected)
        {
            Assert.False(flow.Advance(create));
            Assert.False(flow.Advance(map));
            Assert.False(flow.Advance(create));
            Assert.True(flow.Advance(create));
            Assert.False(flow.Advance(create));
            Assert.False(flow.Advance(create));
        }
        Assert.False(flow.Advance(submit));
        Assert.True(flow.Advance(submit));
        Assert.False(flow.Advance(submit));
        Assert.False(flow.Advance(submit));
        Assert.False(flow.Advance(map));
        Assert.False(flow.Finished);
        Assert.False(flow.Advance(map));
        Assert.True(flow.Finished);
    }

    [Fact]
    public void OverlapChoiceAndTrackingRequireConfirmationWithoutDoubleClicks()
    {
        var flow = new RouteTrackingPanel();
        var choice = new PinScreen(PinState.ChooseStar, new Point(1356, 734));
        Assert.Equal(TrackStep.Wait, flow.Advance(choice));
        Assert.Equal(TrackStep.ClickChoice, flow.Advance(choice));
        Assert.Equal(TrackStep.Wait, flow.Advance(choice));
        Assert.Equal(TrackStep.Wait, flow.Advance(Existing));
        Assert.Equal(TrackStep.ClickTrack, flow.Advance(Existing));
        Assert.Equal(TrackStep.Wait, flow.Advance(Existing));
        Assert.Equal(TrackStep.Wait, flow.Advance(choice));
        Assert.Equal(TrackStep.Wait, flow.Advance(choice));
        Assert.Equal(TrackStep.Wait, flow.Advance(Tracked));
        Assert.Equal(TrackStep.Confirmed, flow.Advance(Tracked));
    }

    [Fact]
    public void AlreadyTrackedNeedsNoClickAndOtherPanelsCannotTriggerTracking()
    {
        var flow = new RouteTrackingPanel();
        foreach (var state in new[] { PinState.Map, PinState.Create, PinState.CreateStar, PinState.Other })
        {
            var wrong = Existing with { State = state };
            Assert.Equal(TrackStep.Wait, flow.Advance(wrong));
            Assert.Equal(TrackStep.Wait, flow.Advance(wrong));
        }
        Assert.Equal(TrackStep.Wait, flow.Advance(Tracked));
        Assert.Equal(TrackStep.Confirmed, flow.Advance(Tracked));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CleanupOnlyConfirmsTheSameStarFilterAndWaitsAfterSuccess(bool expanded)
    {
        var flow = new PinFlow(cleanup: true);
        Assert.False(Twice(PinState.CreateStar));
        Assert.False(Twice(PinState.ExistingStar));
        Assert.False(Twice(PinState.ChooseStar));
        Assert.True(flow.UnsafeSelection(new PinScreen(PinState.Map)));
        Assert.True(Twice(PinState.OpenManager));
        if (!expanded) Assert.True(Twice(PinState.Manage));
        Assert.False(Twice(PinState.StarsOnly, 548));
        Assert.True(Twice(PinState.Filter, 550));
        Assert.False(Twice(PinState.StarsOnly, 382));
        Assert.False(Twice(PinState.ConfirmDelete));
        Assert.True(Twice(PinState.StarsOnly, 548));
        Assert.True(flow.UnsafeSelection(new PinScreen(PinState.Map)));
        Assert.True(flow.UnsafeSelection(new PinScreen(PinState.StarsOnly, FilterX: 382)));
        Assert.True(Twice(PinState.ConfirmDelete));
        Assert.False(Twice(PinState.ConfirmDelete));

        var map = new PinScreen(PinState.Map);
        var toast = new PinScreen(PinState.DeleteSuccess);
        Assert.False(flow.Advance(map, 100));
        Assert.False(flow.Advance(map, 800));
        Assert.False(flow.Finished);
        Assert.False(flow.Advance(toast, 900));
        Assert.False(flow.Advance(map, 1800));
        Assert.False(flow.Advance(toast, 1980));
        Assert.False(flow.Advance(map, 2400));
        Assert.False(flow.Advance(map, 2899));
        Assert.False(flow.Finished);
        Assert.False(flow.Advance(map, 2900));
        Assert.True(flow.Finished);

        bool Twice(PinState state, int filterX = 0)
        {
            var screen = new PinScreen(state, new Point(100, 100),
                state == PinState.OpenManager ? TrackButton.Start : TrackButton.Unknown, filterX);
            Assert.False(flow.Advance(screen));
            return flow.Advance(screen);
        }
    }

    [Fact]
    public void RealClickRequiresStableDirectUntrackedStarDetails()
    {
        var manager = new PinScreen(PinState.OpenManager, new Point(1874, 931), TrackButton.Start);
        var create = new PinScreen(PinState.Create, new Point(1674, 135));
        Assert.True(MapMarkerPanel.IsConfirmedBlocker(manager, manager));
        Assert.False(MapMarkerPanel.IsConfirmedBlocker(create, create));
        var selected = create with { State = PinState.CreateStar };
        Assert.False(MapMarkerPanel.IsConfirmedBlocker(selected, selected));
        Assert.Throws<InvalidOperationException>(() => MapMarkerPanel.IsConfirmedBlocker(manager, create));
        foreach (var other in new[] { Tracked, manager with { Tracking = TrackButton.Stop },
                     new PinScreen(PinState.ChooseStar, new Point(1356, 660)), new PinScreen(PinState.Other) })
            Assert.Throws<InvalidOperationException>(() => MapMarkerPanel.IsConfirmedBlocker(other, other));
    }

    [Fact]
    public void StopRequiresStableStopThenStableStartAndNeverStartsTracking()
    {
        var flow = new RouteTrackingPanel(stopping: true);
        var choice = new PinScreen(PinState.ChooseStar, new Point(1356, 734));
        var stop = Tracked with { Button = Existing.Button };
        Assert.Equal(TrackStep.Wait, flow.Advance(choice));
        Assert.Equal(TrackStep.ClickChoice, flow.Advance(choice));
        Assert.Equal(TrackStep.Wait, flow.Advance(choice));
        foreach (var wrong in new[] { Existing, Tracked, stop with { State = PinState.CreateStar },
                     stop with { State = PinState.Other }, stop with { Tracking = TrackButton.Unknown } })
        {
            Assert.Equal(TrackStep.Wait, flow.Advance(wrong));
            Assert.Equal(TrackStep.Wait, flow.Advance(wrong));
        }
        Assert.Equal(TrackStep.Wait, flow.Advance(stop));
        Assert.Equal(TrackStep.ClickStop, flow.Advance(stop));
        Assert.Equal(TrackStep.Wait, flow.Advance(stop));
        Assert.Equal(TrackStep.Wait, flow.Advance(Existing));
        Assert.Equal(TrackStep.Wait, flow.Advance(stop));
        Assert.Equal(TrackStep.Wait, flow.Advance(stop));
        Assert.Equal(TrackStep.Wait, flow.Advance(Existing));
        Assert.Equal(TrackStep.Confirmed, flow.Advance(Existing));
    }

    [Fact]
    public async Task CancelBeforeAnyPanelInput()
    {
        using var panel = new MapMarkerPanel();
        var ct = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => panel.CreateStarAsync(null!, 1920, 1080, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => panel.ConfirmBlockerAsync(null!, 1920, 1080, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => panel.ClearStarsAsync(null!, 1920, 1080, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RouteTrackingPanel().SelectAsync(null!, panel, 1920, 1080, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new MapMarkerNavigation(null!, null!).StopTrackingAsync(default, default, ct));
    }

    private static void Place(Mat frame, string name, int x, int y, string task = "AutoPathing/MapMarker")
    {
        var path = Path.Combine(AppContext.BaseDirectory, "GameTask", task, "Assets", "1920x1080", name + ".png");
        using var icon = Cv2.ImRead(path, ImreadModes.Grayscale);
        Assert.False(icon.Empty());
        using var area = new Mat(frame, new Rect(x - icon.Width / 2, y - icon.Height / 2, icon.Width, icon.Height));
        icon.CopyTo(area);
    }

    // 用项目模板模拟开图过程，不需要实际游戏窗口或玩家截图。
    private static GameCaptureRegion StopFrame(bool slider, bool detail = false)
    {
        using var gray = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        Place(gray, "MapSettingsButton", 57, 1020, "QuickTeleport");
        // 保留滑轨，避免纯色区域使带遮罩的归一化匹配分母为零。
        Cv2.Line(gray, new Point(48, 440), new Point(48, 639), Scalar.All(180));
        if (slider) Place(gray, "MapScaleButton", 48, 500, "QuickTeleport");
        if (detail) Place(gray, "PinManage", 1874, 931);
        return new GameCaptureRegion(gray.CvtColor(ColorConversionCodes.GRAY2BGR), 0, 0,
            drawingBoard: NullMaskWindowDrawingBoard.Instance);
    }

    [Fact]
    public async Task StopWaitsForSliderEvenWhenSettingsAreAlreadyVisible()
    {
        using var panel = new MapMarkerPanel();
        using var settings = StopFrame(false);
        using var ready = StopFrame(true);
        Assert.True(Bv.IsInBigMapUi(settings));
        Assert.False(MapMarkerNavigation.StopScaleReady(settings, panel));
        int frames = 0, waits = 0;
        double? Read()
        {
            var frame = ++frames == 3 ? ready : settings;
            if (!MapMarkerNavigation.StopScaleReady(frame, panel)) return null;
            // 与实际读取缩放相同，在通过检查的原帧再次识别滑块，直接核对其位置。
            using var slider = frame.Find(RecognitionAssets.Get("QuickTeleport", "MapScaleButton", frame));
            Assert.True(slider.IsExist());
            return slider.Y + slider.Height / 2d;
        }
        var y = await MapMarkerNavigation.WaitForStopZoomAsync(Read, (ms, _) =>
        {
            Assert.Equal(150, ms);
            waits++;
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.Equal(500d, y);
        Assert.Equal((3, 2), (frames, waits));
    }

    [Fact]
    public async Task StopTimesOutWithoutSliderAndRejectsAnOpenPanelImmediately()
    {
        using var panel = new MapMarkerPanel();
        using var settings = StopFrame(false);
        using var detail = StopFrame(true, detail: true);
        int frames = 0;
        double? Read()
        {
            frames++;
            return MapMarkerNavigation.StopScaleReady(settings, panel) ? 1d : null;
        }
        await Assert.ThrowsAsync<TimeoutException>(() =>
            MapMarkerNavigation.WaitForStopZoomAsync(Read, (_, _) => Task.CompletedTask, CancellationToken.None));
        Assert.Equal(40, frames);
        Assert.Throws<InvalidOperationException>(() => MapMarkerNavigation.StopScaleReady(detail, panel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MapMarkerNavigation.WaitForStopZoomAsync(Read, (_, _) => Task.CompletedTask, new CancellationToken(true)));
        Assert.Equal(40, frames);
    }

    [Fact]
    public void CreationCanSelectAndConfirmOnlyTheStar()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        using var panel = new MapMarkerPanel();
        Place(image, "PinManage", 1874, 931);
        Place(image, "PinCreate", 1692, 1008);
        Assert.Equal(new PinScreen(PinState.Create, new Point(1674, 135)), panel.Read(image));
        Place(image, "PinStarChosen", 1674, 135);
        Assert.Equal(new PinScreen(PinState.CreateStar, new Point(1692, 1008)), panel.Read(image));
    }

    [Fact]
    public void OnlyStarDetailsExposeTrackingAndStopNeverBecomesStart()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        using var panel = new MapMarkerPanel();
        Place(image, "PinManage", 1874, 931);
        Place(image, "PinExisting", 1472, 1008);
        Place(image, "PinTrack", 1812, 1008);
        Assert.Equal(PinState.Other, panel.Read(image, PinState.ExistingStar).State);
        Place(image, "PinStarChosen", 1674, 135);
        Assert.Equal(Existing, panel.Read(image, PinState.ExistingStar));
        Assert.Equal(new PinScreen(PinState.OpenManager, new Point(1874, 931), TrackButton.Start), panel.Read(image, PinState.OpenManager));
        Place(image, "StopTracking", 1812, 1008);
        Assert.Equal(Tracked, panel.Read(image, PinState.ExistingStar));
        Assert.Equal(Tracked with { Button = Existing.Button }, panel.Read(image, PinState.ExistingStar, stopping: true));
        Assert.Equal(PinState.Other, panel.Read(image, PinState.OpenManager).State);
        Place(image, "PinStatueTitle", 1549, 36);
        Assert.Equal(new PinScreen(PinState.Other), panel.Read(image, PinState.ExistingStar));
    }

    [Fact]
    public void BatchSelectionRejectsMultipleHighlightedTypes()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        using var panel = new MapMarkerPanel();
        Place(image, "PinBatch", 1613, 1020);
        Place(image, "PinFilterOn", 548, 916);
        image.Set<byte>(916, 591, 220);
        Assert.Equal(PinState.StarsOnly, panel.Read(image, PinState.StarsOnly).State);
        image.Set<byte>(902, 425, 220);
        image.Set<byte>(930, 425, 220);
        Assert.Equal(PinState.Other, panel.Read(image, PinState.StarsOnly).State);
        image.Set<byte>(902, 425, 38);
        image.Set<byte>(930, 425, 38);
        // 混选列的三个采样点即使全部变暗，大面积高亮仍须被拦截。
        Cv2.Rectangle(image, new Rect(407, 899, 36, 34), Scalar.All(220), -1);
        foreach (var y in new[] { 902, 916, 930 }) image.Set<byte>(y, 425, 38);
        Assert.Equal(PinState.Other, panel.Read(image, PinState.StarsOnly).State);
        Cv2.Rectangle(image, new Rect(407, 899, 36, 34), Scalar.All(38), -1);
        image.Set<byte>(916, 425, 220);
        Assert.Equal(PinState.Other, panel.Read(image, PinState.StarsOnly).State);
    }

    [Fact]
    public void MapChoicesUseTopMatchingRowAndIgnoreMapIconsWithoutLabels()
    {
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        using var panel = new MapMarkerPanel();
        Place(image, "PinChoiceStar", 1297, 512);
        Assert.Equal(PinState.Map, panel.Read(image).State);
        Assert.Equal(PinState.Map, panel.Read(image, PinState.ExistingStar).State);
        Place(image, "PinChoiceStar", 1297, 660);
        Place(image, "PinChoiceStar", 1297, 734);
        Cv2.Rectangle(image, new Rect(1330, 650, 35, 20), Scalar.All(248), -1);
        Cv2.Rectangle(image, new Rect(1330, 724, 35, 20), Scalar.All(248), -1);
        // 下方的图标匹配更清晰，仍须优先选择最上方的同类型选项。
        Cv2.Rectangle(image, new Rect(1294, 655, 4, 4), Scalar.All(80), -1);
        // CaptureMap 使用默认状态，定位前已有列表必须拒绝，点击后普通追踪仍选第一条。
        Assert.Equal(PinState.Other, panel.Read(image).State);
        Assert.Equal(new PinScreen(PinState.ChooseStar, new Point(1356, 660)), panel.Read(image, PinState.ExistingStar));
        Assert.Equal(PinState.Other, panel.Read(image, PinState.ExistingStar, stopping: true).State);
        Cv2.Rectangle(image, new Rect(1330, 724, 35, 20), Scalar.All(38), -1);
        Assert.Equal(new PinScreen(PinState.ChooseStar, new Point(1356, 660)),
            panel.Read(image, PinState.ExistingStar, stopping: true));
        Assert.Equal(PinState.Other, panel.Read(image, PinState.OpenManager).State);
        Assert.Equal(PinState.Map, panel.Read(image, PinState.Create).State);
    }

    [Fact]
    public void CleanupRequiresVerifiedEmptyFilterBeforeSelectingStar()
    {
        var flow = new PinFlow(cleanup: true);
        var selected = new PinScreen(PinState.StarsOnly, new Point(1730, 1020), FilterX: 548);
        Assert.True(flow.UnsafeSelection(selected));
        Assert.True(flow.UnsafeSelection(new PinScreen(PinState.Other)));
        Assert.True(flow.UnsafeSelection(new PinScreen(PinState.ConfirmDelete)));
        using var image = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(38));
        using var panel = new MapMarkerPanel();
        Place(image, "PinBatch", 1613, 1020);
        Place(image, "PinFilterStar", 550, 917);
        Assert.Equal(PinState.Other, panel.Read(image, PinState.Filter).State);
        Place(image, "PinNone", 209, 1031);
        var star = panel.Read(image, PinState.Filter);
        Assert.Equal(PinState.Filter, star.State);
        Assert.Equal(550, star.FilterX);
    }
}
