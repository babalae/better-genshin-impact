using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 只执行当前节点的移动或原地转向。传送、动作、重试及下一节点仍由 PathExecutor 负责。
internal sealed class MapMarkerNavigation(GameRuntime runtime, TpTask tp)
{
    // 仅同一实例刚完成的节点可停止。保存实际选中牛头的世界位置，不能跨视口复用像素。
    private (MarkerMovement Leg, Point2d Destination, Point2d Bull, double Zoom)? _completed;

    // 解绑或输入后端已切换时，旧节点不得继续操作窗口。
    internal static void CheckBinding(GameRuntime runtime, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        runtime.ThrowIfStopping();
        if (!ReferenceEquals(InputHub.Backend, runtime.Input))
            throw new InvalidOperationException("游戏运行环境已变化，停止标记导航。");
    }

    // 截图前后都核对绑定，期间发生取消或换绑时释放该帧。
    internal static ImageRegion CaptureFrame(GameRuntime runtime, CancellationToken ct)
    {
        CheckBinding(runtime, ct);
        var frame = runtime.CaptureToRectArea();
        try
        {
            CheckBinding(runtime, ct);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    // 目标只是局部搜索中心，不能把路线坐标或上次匹配缓存当成角色位置。
    internal void CheckClearance(MarkerMovement leg, Point2d destination, string method, CancellationToken ct)
    {
        CheckBinding(runtime, ct);
        var start = Stopwatch.GetTimestamp();
        Point2f? position;
        int width;
        try
        {
            if (MapManager.GetMap(leg.Map, method) is not SceneBaseMapByTemplateMatch map || map.Type != leg.Map)
                return;
            using var image = CaptureGameImageNoRetry(runtime.Capture);
            CheckBinding(runtime, ct);
            if (image == null) return;
            using var content = new CaptureContent(image, 0, 0, runtime.SystemInfo);
            var frame = content.CaptureRectArea;
            if (!Bv.IsInMainUi(frame) || Bv.IsInBigMapUi(frame)) return;
            width = frame.Width;
            using var mini = new Mat(frame.SrcMat, MapAssets.Get(frame).MimiMapRect);
            position = map.MatchLoadedMiniMap(mini, new Point2f((float)destination.X, (float)destination.Y));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            CheckBinding(runtime, ct);
            Logger.LogDebug(e, "标记导航无法预判净距，改用开图检查");
            return;
        }

        CheckBinding(runtime, ct);
        if (MarkerProjection.ClearlyTooClose(position, destination, width, Stopwatch.GetElapsedTime(start)))
            throw new InvalidOperationException($"标记导航拒绝路线，节点 {destination} 距当前位置 {position} 过近，" +
                $"预计最大放大仍不足 {MarkerPlacement.CenterClearance(width):F1} px。");
    }

    // 只有详情明确显示停止追踪，才允许执行移动或转向。
    public async Task MoveAsync(MarkerMovement movement, Point2d destination,
        CancellationToken ct, Action<ImageRegion> endJudgment)
    {
        ct.ThrowIfCancellationRequested();
        if (movement.FacingOnly) Logger.LogInformation("标记导航 原地朝向 {Point}", destination);
        else Logger.LogInformation("标记导航 前往 {Point}，移动模式 {Mode}", destination, movement.MoveMode);
        _completed = null;
        var tracked = await TrackBullAsync(movement, destination, ct);
        var result = await new MarkerWalker(runtime).RunAsync(ct,
            movement with { FacingCorrection = tracked.Choice.FacingCorrection }, endJudgment);
        ct.ThrowIfCancellationRequested();
        if (!result.Arrived)
            throw new InvalidOperationException($"标记导航未{(movement.FacingOnly ? "朝向" : "到达")} {destination}，{result.State}。");
        var grid = tracked.Grid;
        _completed = (movement, destination, grid.Unproject(tracked.Choice.Pixel), tracked.Zoom);
        if (movement.FacingOnly) Logger.LogInformation("标记导航 已朝向 {Point}", destination);
        else Logger.LogInformation("标记导航 已到达 {Point}", destination);
    }

    // 仅查看刚完成的目标详情。与建点分开，不执行保存、清理或开始追踪。
    public async Task StopTrackingAsync(MarkerMovement movement, Point2d destination, CancellationToken ct)
    {
        CheckBinding(runtime, ct);
        if (_completed is not { } completed || completed.Leg != movement || completed.Destination != destination)
            throw new InvalidOperationException("没有对应的已完成标记，禁止停止追踪。");
        _completed = null;
        using var panel = new MapMarkerPanel();
        using var detector = new MapTargetDetector();
        var mapName = movement.Map.ToString();
        Logger.LogInformation("标记导航 准备停止追踪 {Point}，原追踪牛头 {Bull}，原缩放 {Zoom:F2}", destination, completed.Bull, completed.Zoom);
        int width, height;
        Stopwatch? opening;
        using (var main = CaptureFrame(runtime, ct))
        {
            width = main.Width;
            height = main.Height;
            if (!Bv.IsInMainUi(main) || Bv.IsInBigMapUi(main))
                throw new InvalidOperationException("停止追踪前未确认主界面。");
            MapMarkerPanel.CheckFrame(runtime, main, width, height, ct);
            runtime.Input.Foreground.SimulateAction(GIActions.OpenMap);
            opening = Stopwatch.StartNew();
        }
        await runtime.Delay(550, ct);

        double? ReadStopZoom()
        {
            using var frame = CaptureFrame(runtime, ct);
            MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
            if (!StopScaleReady(frame, panel)) return null;
            MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
            var zoom = tp.GetBigMapZoomLevel(frame);
            MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
            return zoom;
        }

        bool moved = false;
        double zoomLimit = double.MaxValue;
        foreach (var level in StopZoomLevels(completed.Zoom))
        {
            if (level >= zoomLimit) continue;
            var currentZoom = await WaitForStopZoomAsync(ReadStopZoom, runtime.Delay, ct);
            CheckBinding(runtime, ct);
            await AdjustMarkerZoomAsync(currentZoom, level, tp.AdjustMapZoomLevelWithResult, runtime.Delay, ct);
            // 滑块可读时地图仍可能在展开。仅首次定位前补足开图时间，已等待的缩放时间也计入。
            if (opening != null)
            {
                CheckBinding(runtime, ct);
                await WaitForStopOpeningAsync(opening.ElapsedMilliseconds, runtime.Delay, ct);
                opening = null;
            }
            MarkerView? previous = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) await runtime.Delay(250, ct);
                using var frame = CaptureFrame(runtime, ct);
                MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                if (!StopScaleReady(frame, panel) ||
                    !tp.TryGetBigMapView(frame, mapName, out var world, out var zoom) ||
                    MarkerProjection.FromView(world, width, height, zoom) is not { } grid)
                {
                    previous = null;
                    continue;
                }

                // 滚轮量化可能导致请求放大后实际仍停在冲突档位。
                if (zoom >= zoomLimit) break;
                var projected = grid.Project(completed.Bull);
                var choice = new MarkerPlacement(MarkerStep.Outside, projected);
                if (MarkerPlacement.CanSearch(projected, width, height))
                {
                    var targets = detector.DetectForPlacement(frame.CacheGreyMat, projected, MarkerScan.Stop);
                    if (!targets.Any(t => t.Kind == MapTargetDetector.Bull &&
                            projected.DistanceTo(new Point(t.X, t.Y)) <= 6 * Math.Min(width / 1920d, 1)) &&
                        detector.FindExistingBull(frame.CacheGreyMat, projected, movement, grid) is { } bull)
                        targets.Add(bull);
                    choice = LocateTrackedBull(projected, targets, frame.SrcMat, !movement.FacingOnly && !moved);
                    if (choice.Step is (MarkerStep.Reuse or MarkerStep.CoveredByPlayer) &&
                        detector.HasBrightStopNeighbor(frame.CacheGreyMat, choice.Pixel, StopClearance))
                        choice = new MarkerPlacement(MarkerStep.Obstructed, choice.Pixel);
                    // 一帧发现邻近的牛头即放弃本档，不能等它漏检后点击。放大后重新做双帧定位。
                    if (choice.Step == MarkerStep.Obstructed)
                    {
                        zoomLimit = Math.Min(level, zoom);
                        Logger.LogDebug("标记导航 停止追踪有邻近的牛头遮挡，缩放 {Zoom:F2}，位置 {Pixel}，本档不点击", zoom, choice.Pixel);
                        break;
                    }
                }
                var view = new MarkerView(choice, projected, zoom, grid, world);
                if (previous is not { } last || !view.IsStableWith(last, width, height))
                {
                    previous = view;
                    continue;
                }
                Logger.LogDebug("标记导航 停止追踪定位 {Step}，缩放 {Zoom:F2}，投影 {Projected}，位置 {Pixel}",
                    choice.Step, zoom, projected, choice.Pixel);
                MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                if (choice.Step == MarkerStep.Outside && movement.FacingOnly && !moved)
                {
                    moved = true;
                    previous = null;
                    await tp.MoveMapToMarker(completed.Bull.X, completed.Bull.Y, mapName, level);
                    await runtime.Delay(500, ct);
                    // 拖图后视口已变，即使在最大放大档也要从头采样确认两帧。
                    attempt = -1;
                    continue;
                }
                if (choice.Step is not (MarkerStep.Reuse or MarkerStep.CoveredByPlayer)) break;
                frame.ClickTo(choice.Pixel.X, choice.Pixel.Y);
                await new RouteTrackingPanel(stopping: true).SelectAsync(runtime, panel, width, height, ct);
                Logger.LogInformation("标记导航 已停止追踪 {Point}，已返回主界面", destination);
                return;
            }
        }
        throw new InvalidOperationException("无法稳定定位原追踪牛头，未点击停止追踪。");
    }

    // 只补足首次开图尚未经过的动画时间，滑块重试和实际缩放耗时均已计入。
    internal static async Task WaitForStopOpeningAsync(long elapsedMs, Func<int, CancellationToken, Task> delay,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        const int openingMs = 950;
        if (elapsedMs < openingMs)
            await delay(openingMs - (int)elapsedMs, ct);
        ct.ThrowIfCancellationRequested();
    }

    // 移动和停追使用同一缩放反馈。无操作时直接重新抓帧，滚轮或滑块操作仍须等待。
    internal static async Task AdjustMarkerZoomAsync(double current, double target,
        Func<double, double, Task<bool>> adjust, Func<int, CancellationToken, Task> delay, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool adjusted = await adjust(current, target);
        if (!adjusted) return;
        await delay(500, ct);
    }

    // 设置按钮可能先于滑块出现。只在同一帧确认滑块和纯地图后读取缩放。
    internal static bool StopScaleReady(ImageRegion frame, MapMarkerPanel panel)
    {
        using var slider = frame.Find(RecognitionAssets.Get("QuickTeleport", "MapScaleButton", frame));
        if (slider.IsEmpty()) return false;
        if (panel.Read(frame.CacheGreyMat).State != PinState.Map)
            throw new InvalidOperationException("停止追踪时地图面板未关闭，停止操作。");
        return true;
    }

    // 保留开图等待上限，等待期间不持有截图。仅缺少滑块可重试，其他异常直接传出。
    internal static async Task<double> WaitForStopZoomAsync(Func<double?> read,
        Func<int, CancellationToken, Task> delay, CancellationToken ct)
    {
        for (int i = 0; i < 40; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (read() is { } zoom) return zoom;
            if (i < 39) await delay(150, ct);
        }
        throw new TimeoutException("停止追踪时等待大地图缩放滑块超时。");
    }

    // 停止时先复用选中牛头时的实际缩放档位，仍无法区分才逐档放大，避免缩小后将两个牛头合并成同名列表。
    internal static IEnumerable<double> StopZoomLevels(double zoom)
    {
        for (; zoom > 1; zoom -= .25) yield return zoom;
        yield return 1;
    }

    // 停止追踪时沿用同名列表的安全间距，避免选中相邻标记。
    private const int StopClearance = 48;

    // 已到达时角色可能盖住整个牛头。仅允许已确认牛头的重投影与实际角色箭头重合，详情仍须独立确认。
    internal static MarkerPlacement LocateTrackedBull(Point projected, IReadOnlyList<MapTarget> targets,
        Mat image, bool arrived)
    {
        var scale = Math.Min(image.Width / 1920d, 1);
        var bulls = targets.Where(t => t.Kind == MapTargetDetector.Bull &&
            projected.DistanceTo(new Point(t.X, t.Y)) <= 6 * scale).ToArray();
        // 6 px 只用于认定目标。实际点击必须检查整个图标范围，箭头遮挡时不能排除任何可见牛头。
        bool Blocked(Point pixel, MapTarget? selected) => targets.Any(t => t.Kind == MapTargetDetector.Bull &&
            t != selected && (MarkerPlacement.BlocksBullClick(t, pixel, scale) ||
                pixel.DistanceTo(new Point(t.X, t.Y)) <= StopClearance * scale));
        if (bulls.Length > 1) return new(MarkerStep.Obstructed, projected);
        if (bulls.Length == 1 && bulls[0].Score >= .82)
        {
            var pixel = new Point(bulls[0].X, bulls[0].Y);
            if (Blocked(pixel, bulls[0])) return new(MarkerStep.Obstructed, pixel);
            if (MarkerPlacement.CanClick(pixel, image.Width, image.Height)) return new(MarkerStep.Reuse, pixel);
        }
        if (arrived && bulls.Length == 0 && MarkerPlacement.CenterDistance(projected, image.Width, image.Height) <= 20 * scale &&
            image.Channels() is 3 or 4)
        {
            if (Blocked(projected, null)) return new(MarkerStep.Obstructed, projected);
            // 角色箭头在 1080p 下约 36 px。中心须有足够的青色像素，且不能是铺满窗口的同色背景。
            int radius = (int)Math.Round(25 * scale);
            using var area = new Mat(image, new Rect(image.Width / 2 - radius, image.Height / 2 - radius,
                radius * 2 + 1, radius * 2 + 1));
            using var arrow = new Mat();
            Cv2.InRange(area, new Scalar(200, 175, 0, 0), new Scalar(255, 255, 90, 255), arrow);
            int inner = (int)Math.Round(11 * scale);
            using var core = new Mat(arrow, new Rect(radius - inner, radius - inner, inner * 2 + 1, inner * 2 + 1));
            if (Cv2.CountNonZero(core) > core.Width * core.Height / 2 && Cv2.CountNonZero(arrow) < area.Width * area.Height / 2)
                return new(MarkerStep.CoveredByPlayer, projected);
        }
        return new(MarkerStep.Unconfirmed, projected);
    }

    private ImageRegion CaptureMap(MapMarkerPanel panel, int width, int height, CancellationToken ct)
    {
        var frame = CaptureFrame(runtime, ct);
        try
        {
            MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
            if (!Bv.IsInBigMapUi(frame) || panel.Read(frame.CacheGreyMat).State != PinState.Map)
                throw new InvalidOperationException("标记导航未能确认大地图已就绪。");
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    // 每个节点独立开图、选点、确认。失败不进入普通移动或批量重试。
    private async Task<MarkerView> TrackBullAsync(MarkerMovement movement, Point2d destination, CancellationToken ct)
    {
        var mapName = movement.Map.ToString();
        using var detector = new MapTargetDetector();
        using var panel = new MapMarkerPanel();
        CheckBinding(runtime, ct);
        await tp.OpenBigMapUi(mapName: mapName);
        await runtime.Delay(550, ct);

        int width, height;
        using (var frame = CaptureFrame(runtime, ct))
        {
            width = frame.Width;
            height = frame.Height;
        }

        bool cleared = false;
        bool sawLightBull = false;
        MarkerView? created = null;
        // 只在本节点提交后使用，不跨缩放、清理或下一个节点复用屏幕位置。
        IReadOnlyCollection<(Point Pixel, Point2d World)>? beforeCreation = null;
        Point2d? zoomCenter = null;
        double zoomLimit = double.MaxValue;
        bool moved = false;
        bool blocked = false;
        var failure = "大地图坐标未知";
        foreach (var level in ZoomLevels(TpTask.GetDisplayTpPointZoomLevel(mapName)))
        {
            if (level > zoomLimit) continue;
            if (!blocked && level < 2) break;

            double zoom;
            using (var before = CaptureMap(panel, width, height, ct)) zoom = tp.GetBigMapZoomLevel(before);
            CheckBinding(runtime, ct);
            await AdjustMarkerZoomAsync(zoom, level, tp.AdjustMapZoomLevelWithResult, runtime.Delay, ct);

            // 每次缩放、拖图、清理或创建标记后，都在同一张新截图中重新定位和识别图标。
            while (true)
            {
                var view = await ReadAndClickAsync();
                if (view == null)
                {
                    failure = "无法获得稳定的大地图视口";
                    break;
                }
                var selection = view.Value.Choice.Step;
                if (selection == MarkerStep.TooClose)
                {
                    var distance = MarkerPlacement.PlayerDistance(view.Value.Choice.Pixel, movement, view.Value.Grid, width, height);
                    blocked = true;
                    zoomLimit = MarkerPlacement.ZoomForClearance(view.Value.Zoom, level, distance, width, destination, moved);
                    zoomCenter = view.Value.Grid.WorldCenter(width, height);
                    Logger.LogInformation("标记导航 目标距角色 {Distance:F1} px，放大后重新定位", distance);
                    break;
                }
                if (selection == MarkerStep.Reuse)
                {
                    await new RouteTrackingPanel().SelectAsync(runtime, panel, width, height, ct);
                    return view.Value;
                }
                if (selection == MarkerStep.CheckOverlap)
                {
                    if (!await panel.ConfirmBlockerAsync(runtime, width, height, ct))
                        throw new InvalidOperationException("未打开牛头详情，禁止清理。");
                    Logger.LogWarning("标记导航 搜索范围内牛头不唯一或精度不足，将批量删除当前场景全部牛头");
                    movement = movement with { PlayerOrigin = movement.PlayerOrigin ?? view.Value.Grid.WorldCenter(width, height) };
                    await panel.ClearBullsAsync(runtime, width, height, ct);
                    cleared = true;
                    zoomCenter = null;
                    continue;
                }
                if (selection == MarkerStep.Create)
                {
                    created = view.Value;
                    // 保存后可能平移，角色仍在原世界位置；拖图前已记录的位置优先。
                    movement = movement with { PlayerOrigin = movement.PlayerOrigin ?? view.Value.Grid.WorldCenter(width, height) };
                    await panel.CreateBullAsync(runtime, width, height, ct);
                    continue;
                }
                if (selection == MarkerStep.Outside)
                {
                    failure = "目标不在大地图可点击范围内";
                    if (moved) break;
                    moved = true;
                    // 两帧视口已稳定。仅首次拖图前的视口中心代表角色，之后缩放不能覆盖它。
                    movement = movement with { PlayerOrigin = movement.PlayerOrigin ?? view.Value.Grid.WorldCenter(width, height) };
                    zoomCenter = null;
                    CheckBinding(runtime, ct);
                    await tp.MoveMapToMarker(destination.X, destination.Y, mapName, level);
                    await runtime.Delay(500, ct);
                    continue;
                }
                blocked = true;
                zoomCenter = view.Value.Grid.WorldCenter(width, height);
                zoomLimit = 1.75;
                failure = "目标位置被其他图标遮挡，或无法区分相邻的牛头";
                break;
            }
        }
        throw new InvalidOperationException($"标记导航无法追踪 {destination}，{failure}。");

        MarkerView? ReadPlan(ImageRegion frame, HashSet<(Point Pixel, Point2d World)> observedBulls)
        {
            // 保存时界面亮度和地图位置都可能变化，定位、投影、识别必须使用同一帧。
            if (!tp.TryGetBigMapView(frame, mapName, out var world, out var zoom)) return null;
            var reading = MarkerProjection.FromView(world, width, height, zoom);
            if (reading is not { } grid) return null;
            if (created is { } saved && (!saved.CanConfirm(zoom, grid) || beforeCreation == null)) return null;
            if (created == null && zoomCenter is { } center &&
                MarkerPlacement.CenterDistance(grid.Project(center), width, height) > 8 * Math.Min(width / 1920d, 1))
                return null;
            var bullsBeforeCreation = created == null ? null : beforeCreation?.Select(old => grid.Project(old.World)).ToArray();

            var projected = grid.Project(destination);
            bool search = MarkerPlacement.CanSearch(projected, width, height) &&
                MarkerPlacement.PlayerDistance(projected, movement, grid, width, height) >= MarkerPlacement.CenterClearance(width);
            var scan = created == null ? MarkerScan.Placement : MarkerScan.Readback;
            var targets = search
                ? detector.DetectForPlacement(frame.CacheGreyMat, projected, scan) : new List<MapTarget>();
            if (search &&
                !targets.Any(t => t.Kind == MapTargetDetector.Bull && projected.DistanceTo(new Point(t.X, t.Y)) <= 6) &&
                detector.FindExistingBull(frame.CacheGreyMat, projected, movement, grid) is { } bull)
                targets.Add(bull);

            sawLightBull |= targets.Any(t => t.Supplemental);
            if (created == null)
                foreach (var target in targets.Where(t => t.Kind == MapTargetDetector.Bull))
                {
                    var pixel = new Point(target.X, target.Y);
                    observedBulls.Add((pixel, grid.Unproject(pixel)));
                }
            var choice = MarkerPlacement.Decide(destination, movement, grid, targets, width, height,
                bullsBeforeCreation, sawLightBull);
            var view = new MarkerView(choice, projected, zoom, grid, world);
            if (choice.Step != MarkerStep.CheckOverlap) return view;
            if (cleared || created != null) return null;

            // 局部判断不能授权清理。校准可能平移投影，先保留全图地标并要求初判完全一致。
            targets = detector.DetectForPlacement(frame.CacheGreyMat, projected, MarkerScan.Full);
            var full = MarkerPlacement.Decide(destination, movement, grid, targets, width, height,
                bullsBeforeCreation, sawLightBull);
            if (full != choice) return null;

            // 清理不可撤销，独立地标校准失败时不能改为点击空白处。
            var calibration = tp.CalibrateMarkerLocation(frame, mapName, world, projected);
            if (calibration is not { } verified) return null;
            var corrected = MarkerPlacement.Recheck(destination, movement, grid, choice, targets, width, height,
                verified.Transform, verified.Residual);
            return new MarkerView(corrected.Choice, corrected.Grid.Project(destination), zoom, corrected.Grid, world);
        }

        async Task<MarkerView?> ReadAndClickAsync()
        {
            MarkerView? previous = null;
            var observedBulls = new HashSet<(Point Pixel, Point2d World)>();
            var closing = created != null ? Stopwatch.StartNew() : null;
            int wait = closing != null ? 400 : 0;
            for (int attempt = 0; attempt < 4;)
            {
                if (wait > 0) await runtime.Delay(wait, ct);
                using var frame = CaptureFrame(runtime, ct);
                MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                bool map = Bv.IsInBigMapUi(frame) && panel.Read(frame.CacheGreyMat).State == PinState.Map;
                // 等待关闭不消耗定位次数，首张纯地图立即用于定位，之后不再重置等待。
                if (closing != null && WaitForSavedMap(map, closing.ElapsedMilliseconds))
                {
                    wait = 130;
                    continue;
                }
                closing = null;
                attempt++;
                wait = 250;
                if (!map || ReadPlan(frame, observedBulls) is not { } plan)
                {
                    previous = null;
                    continue;
                }

                // 新建和复用共用本帧判断，唯一且精度合格即点击。保存后未加载时只重读。
                if (plan.TryClickBull(beforeCreation ?? [], width, Click)) return plan;
                if (created != null) continue;

                if (previous is not { } last || !plan.IsStableWith(last, width, height))
                {
                    previous = plan;
                    continue;
                }

                if (plan.Choice.Step == MarkerStep.Create) beforeCreation = observedBulls;
                if (plan.Choice.Step is MarkerStep.Create or MarkerStep.CheckOverlap)
                    Click(plan.Choice.Pixel);
                return plan;

                void Click(Point pixel)
                {
                    Logger.LogDebug("标记导航 {Step}，缩放 {Zoom:F2}，投影 {Projected}，点击 {Pixel}",
                        plan.Choice.Step, plan.Zoom, plan.Projected, pixel);
                    MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                    frame.ClickTo(pixel.X, pixel.Y);
                }
            }
            if (created != null)
                throw new InvalidOperationException($"未能确认新建的牛头 {destination}，停止追踪。");
            Logger.LogWarning("标记导航 连续四帧未能确认稳定的投影和操作，不点击地图。");
            return null;
        }
    }

    internal static bool WaitForSavedMap(bool map, long elapsed)
    {
        if (elapsed >= MapMarkerPanel.PanelTimeoutMs)
            throw new InvalidOperationException("标记保存后等待面板关闭超时。");
        return !map;
    }

    // 一次定位和图标判断来自同一张截图，不持有原帧。
    internal readonly record struct MarkerView(MarkerPlacement Choice, Point Projected, double Zoom,
        MarkerProjection Grid, Rect World)
    {
        // 允许视口平移，缩放读数和两轴实际比例仍须与提交前一致。
        internal bool CanConfirm(double zoom, MarkerProjection current) =>
            Choice.Step == MarkerStep.Create && Math.Abs(Zoom - zoom) <= .05 &&
            Math.Abs(current.PixelsPerUnit / Grid.PixelsPerUnit - 1) <= .01 &&
            Math.Abs(current.PixelsPerUnitY / Grid.PixelsPerUnitY - 1) <= .01;

        // 定位偏移仍可能把旧标记误判为新标记，原像素也重合时拒绝点击。
        internal bool TryClickBull(IReadOnlyCollection<(Point Pixel, Point2d World)> before, int width, Action<Point> click)
        {
            if (Choice.Step != MarkerStep.Reuse) return false;
            var pixel = Choice.Pixel;
            var tolerance = Math.Max(3 * Math.Min(width / 1920d, 1), 1);
            if (before.Any(old => old.Pixel.DistanceTo(pixel) <= tolerance)) return false;
            click(pixel);
            return true;
        }

        // 检查相邻两帧的世界中心、比例及点击对象。
        public bool IsStableWith(MarkerView previous, int width, int height)
        {
            var tolerance = 3 * Math.Min(width / 1920d, 1);
            if (Choice.Step == MarkerStep.CheckOverlap &&
                (Choice.Blocker is not Point bull || previous.Choice.Blocker is not Point lastBull ||
                 bull.DistanceTo(lastBull) > 1 || Choice.Pixel.DistanceTo(previous.Choice.Pixel) > 1)) return false;
            return Choice.Step == previous.Choice.Step && Math.Abs(Zoom - previous.Zoom) <= .05 &&
                   Math.Abs(Choice.FacingCorrection - previous.Choice.FacingCorrection) <= 1 &&
                   Math.Abs(Grid.PixelsPerUnit / previous.Grid.PixelsPerUnit - 1) <= .01 &&
                   Math.Abs(Grid.PixelsPerUnitY / previous.Grid.PixelsPerUnitY - 1) <= .01 &&
                   MarkerPlacement.CenterDistance(Grid.Project(previous.Grid.WorldCenter(width, height)), width, height) <= tolerance &&
                   Projected.DistanceTo(previous.Projected) <= tolerance &&
                   Choice.Pixel.DistanceTo(previous.Choice.Pixel) <= tolerance;
        }
    }

    // 缩小以增加可见地标。遮挡时转为放大，直到能单独点击该节点。
    private static IEnumerable<double> ZoomLevels(double maximum)
    {
        foreach (var level in new[] { 2.0, 2.5, 3, 3.5, 4, 1.75, 1.5, 1.25, 1 })
            if (level <= maximum) yield return level;
    }
}
