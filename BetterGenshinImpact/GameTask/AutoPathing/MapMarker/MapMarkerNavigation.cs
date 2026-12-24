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
    // 仅同一实例刚完成的节点可停止。保存实际选中星的世界位置，不能跨视口复用像素。
    private (MarkerMovement Leg, Point2d Destination, Point2d Star, double Zoom)? _completed;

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
        var tracked = await TrackStarAsync(movement, destination, ct);
        var result = await new MarkerWalker(runtime).RunAsync(ct,
            movement with { FacingCorrection = tracked.Choice.FacingCorrection }, endJudgment);
        ct.ThrowIfCancellationRequested();
        if (!result.Arrived)
            throw new InvalidOperationException($"标记导航未{(movement.FacingOnly ? "朝向" : "到达")} {destination}，{result.State}。");
        var grid = tracked.Grid;
        _completed = (movement, destination, new Point2d((grid.OffsetX - tracked.Choice.Pixel.X) / grid.PixelsPerUnit,
            (grid.OffsetY - tracked.Choice.Pixel.Y) / grid.PixelsPerUnitY), tracked.Zoom);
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
        Logger.LogInformation("标记导航 准备停止追踪 {Point}，原追踪星 {Star}，原缩放 {Zoom:F2}", destination, completed.Star, completed.Zoom);
        int width, height;
        using (var main = CaptureFrame(runtime, ct))
        {
            width = main.Width;
            height = main.Height;
            if (!Bv.IsInMainUi(main) || Bv.IsInBigMapUi(main))
                throw new InvalidOperationException("停止追踪前未确认主界面。");
            MapMarkerPanel.CheckFrame(runtime, main, width, height, ct);
            runtime.Input.Foreground.SimulateAction(GIActions.OpenMap);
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
            await tp.AdjustMapZoomLevel(currentZoom, level);
            await runtime.Delay(500, ct);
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
                var projected = grid.Project(completed.Star);
                var choice = new MarkerPlacement(MarkerStep.Outside, projected);
                if (MarkerPlacement.CanClick(projected, width, height))
                {
                    var targets = detector.DetectForPlacement(frame.CacheGreyMat, projected);
                    if (!targets.Any(t => t.Kind == MapTargetDetector.Star &&
                            projected.DistanceTo(new Point(t.X, t.Y)) <= 6 * Math.Min(width / 1920d, 1)) &&
                        detector.FindExistingStar(frame.CacheGreyMat, projected, movement, grid) is { } star)
                        targets.Add(star);
                    choice = LocateTrackedStar(projected, targets, frame.SrcMat, !movement.FacingOnly && !moved);
                    if (choice.Step is (MarkerStep.Reuse or MarkerStep.CoveredByPlayer) &&
                        detector.HasBrightStopNeighbor(frame.CacheGreyMat, choice.Pixel, StopClearance))
                        choice = new MarkerPlacement(MarkerStep.Obstructed, choice.Pixel);
                    // 一帧发现邻星即放弃本档，不能等它漏检后点击。放大后重新做双帧定位。
                    if (choice.Step == MarkerStep.Obstructed)
                    {
                        zoomLimit = Math.Min(level, zoom);
                        Logger.LogDebug("标记导航 停止追踪有邻星遮挡，缩放 {Zoom:F2}，位置 {Pixel}，本档不点击", zoom, choice.Pixel);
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
                    await tp.MoveMapToMarker(completed.Star.X, completed.Star.Y, mapName, level);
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
        throw new InvalidOperationException("无法稳定定位原追踪星，未点击停止追踪。");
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

    // 停止时先复用实际选星档位，仍无法区分才逐档放大，避免缩小后将两星合并成同名列表。
    internal static IEnumerable<double> StopZoomLevels(double zoom)
    {
        for (; zoom > 1; zoom -= .25) yield return zoom;
        yield return 1;
    }

    // 雪地实测相隔 38 px 仍会触发同名列表。停止时留出两个星标的半对角线之和。
    private const int StopClearance = 48;

    // 已到达时角色可能盖住整颗星。仅允许已确认星的重投影与实际角色箭头重合，详情仍须独立确认。
    internal static MarkerPlacement LocateTrackedStar(Point projected, IReadOnlyList<MapTarget> targets,
        Mat image, bool arrived)
    {
        var scale = Math.Min(image.Width / 1920d, 1);
        var stars = targets.Where(t => t.Kind == MapTargetDetector.Star &&
            projected.DistanceTo(new Point(t.X, t.Y)) <= 6 * scale).ToArray();
        // 6 px 只用于认定目标。实际点击必须检查整个图标范围，箭头遮挡时不能排除任何可见星。
        bool Blocked(Point pixel, MapTarget? selected) => targets.Any(t => t.Kind == MapTargetDetector.Star &&
            t != selected && (MarkerPlacement.BlocksStarClick(t, pixel, scale) ||
                pixel.DistanceTo(new Point(t.X, t.Y)) <= StopClearance * scale));
        if (stars.Length > 1) return new(MarkerStep.Obstructed, projected);
        if (stars.Length == 1 && stars[0].Score >= .82)
        {
            var pixel = new Point(stars[0].X, stars[0].Y);
            if (Blocked(pixel, stars[0])) return new(MarkerStep.Obstructed, pixel);
            if (MarkerPlacement.CanClick(pixel, image.Width, image.Height)) return new(MarkerStep.Reuse, pixel);
        }
        if (arrived && stars.Length == 0 && MarkerPlacement.CenterDistance(projected, image.Width, image.Height) <= 20 * scale &&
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
    private async Task<MarkerView> TrackStarAsync(MarkerMovement movement, Point2d destination, CancellationToken ct)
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

        // 保留提交前的低分辨率视口，防止同一缩放下地图发生平移后误选旧星。
        using var creationView = new Mat();
        using var firstBefore = new Mat();
        using var secondBefore = new Mat();
        bool allowChange = width == 1920 && height == 1080 && !movement.Precise && !movement.FacingOnly;
        bool cleared = false;
        bool sawLightStar = false;
        bool sawExistingStar = false;
        MarkerView? created = null;
        // 只在本节点提交后使用，不跨缩放、清理或下一个节点复用屏幕位置。
        Point[]? starsBeforeCreation = null;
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
            await tp.AdjustMapZoomLevel(zoom, level);
            await runtime.Delay(500, ct);

            // 每次缩放、拖图、清理或创建标记后，都在同一张新截图中重新定位和识别图标。
            while (true)
            {
                var view = await ReadAndClickAsync(level);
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
                    // 先尝试放大分离。最大放大后仅在新建位置验证实际弹出的面板。
                    if (level > 1)
                    {
                        blocked = true;
                        zoomLimit = 1.75;
                        zoomCenter = view.Value.Grid.WorldCenter(width, height);
                        failure = "旧星遮挡目标，放大后未能确认位置";
                        break;
                    }
                    if (await panel.ConfirmBlockerAsync(runtime, width, height, ct))
                    {
                        Logger.LogWarning("标记导航 新建位置被旧星阻挡，将批量删除当前场景全部六角星");
                        await panel.ClearStarsAsync(runtime, width, height, ct);
                        cleared = true;
                        continue;
                    }
                    // 实际打开了新建详情，继续使用本次点击，不再点击地图。
                    selection = MarkerStep.Create;
                }
                if (selection == MarkerStep.Create)
                {
                    created = view.Value with { Choice = view.Value.Choice with { Step = MarkerStep.Create } };
                    await panel.CreateStarAsync(runtime, width, height, ct);
                    await runtime.Delay(300, ct);
                    continue;
                }
                if (selection == MarkerStep.Outside)
                {
                    failure = "目标不在大地图可点击范围内";
                    if (moved) break;
                    moved = true;
                    // 两帧视口已稳定。仅首次拖图前的视口中心代表角色，之后缩放不能覆盖它。
                    movement = movement with { PlayerOrigin = view.Value.Grid.WorldCenter(width, height) };
                    zoomCenter = null;
                    CheckBinding(runtime, ct);
                    await tp.MoveMapToMarker(destination.X, destination.Y, mapName, level);
                    await runtime.Delay(500, ct);
                    continue;
                }
                blocked = true;
                zoomCenter = view.Value.Grid.WorldCenter(width, height);
                zoomLimit = 1.75;
                failure = "目标位置被其他图标遮挡，或无法区分相邻六角星";
                break;
            }
        }
        throw new InvalidOperationException($"标记导航无法追踪 {destination}，{failure}。");

        MarkerView? ReadPlan(ImageRegion frame, double level, HashSet<Point> observedStars)
        {
            Rect world = default;
            double zoom;
            MarkerProjection? reading;
            if (created is { } saved)
            {
                // 提交后不再拖动地图。仅在同缩放下原地回读，禁止背景重匹配漂移到其他星。
                zoom = tp.GetBigMapZoomLevel(frame);
                reading = saved.ProjectionForConfirmation(zoom);
                if (reading == null || !SameView(creationView, frame.CacheGreyMat)) return null;
            }
            else
            {
                if (!tp.TryGetBigMapView(frame, mapName, out world, out zoom)) return null;
                reading = MarkerProjection.FromView(world, width, height, zoom);
            }
            if (reading is not { } grid) return null;
            if (zoomCenter is { } center &&
                MarkerPlacement.CenterDistance(grid.Project(center), width, height) > 8 * Math.Min(width / 1920d, 1))
                return null;

            var targets = detector.DetectForPlacement(frame.CacheGreyMat, grid.Project(destination));
            sawLightStar |= targets.Any(t => t.Supplemental);
            if (cleared && created == null && targets.Any(t => t.Kind == MapTargetDetector.Star))
                throw new InvalidOperationException("清理后仍检测到六角星，停止标点，不重复清理。");
            // 同一次读图中任一帧见过的旧星都不能因提交前最后一帧漏检而变成新星。
            if (created == null)
                foreach (var target in targets.Where(t => t.Kind == MapTargetDetector.Star))
                    observedStars.Add(new Point(target.X, target.Y));
            var choice = MarkerPlacement.Decide(destination, movement, grid, targets, width, height,
                created == null ? null : starsBeforeCreation, sawLightStar);
            // 保留普通判断，让第二帧也能独立复核。疑点跨帧和缩放保留，后续漏检不能恢复新建或清理权限。
            if (created == null && !cleared && choice.Step == MarkerStep.Create &&
                detector.FindExistingStar(frame.CacheGreyMat, grid.Project(destination), movement, grid) is { } star)
            {
                sawExistingStar = true;
                observedStars.Add(new Point(star.X, star.Y));
                targets.Add(star);
                choice = MarkerPlacement.Decide(destination, movement, grid, targets, width, height, sawLightStar: true);
            }
            if (sawExistingStar && choice.Step is MarkerStep.Create or MarkerStep.CheckOverlap)
                choice = new MarkerPlacement(MarkerStep.Obstructed, grid.Project(destination));
            // 只给直接新建保留补查资格。重叠即使经校准变成新建，也不能恢复资格。
            var projected = grid.Project(destination);
            if (allowChange && (frame is not GameCaptureRegion || cleared || moved || sawLightStar || sawExistingStar ||
                targets.Any(t => Math.Abs(t.X - projected.X) <= 70 && Math.Abs(t.Y - projected.Y) <= 70) ||
                created == null && choice.Step is not (MarkerStep.Create or MarkerStep.TooClose)))
                allowChange = false;

            var view = new MarkerView(choice, projected, zoom, grid, world);
            if (allowChange && created is { } original && starsBeforeCreation != null &&
                choice.Step == MarkerStep.Unconfirmed && original.Zoom == zoom && original.Grid == grid &&
                original.Projected == projected &&
                detector.ReadNewStar(frame.CacheGreyMat, projected, original.Choice.Pixel, movement, grid,
                    firstBefore, secondBefore) is { } appeared)
            {
                // 原候选和旧星集合保持不变。补查只能确认这个峰，不能授权新建、重试或清理。
                var confirmed = MarkerPlacement.Decide(destination, movement, grid, [.. targets, appeared],
                    width, height, starsBeforeCreation, sawLightStar: true);
                if (confirmed.Step == MarkerStep.Reuse && confirmed.Pixel == new Point(appeared.X, appeared.Y))
                    return view with { Choice = confirmed, FromChange = true };
            }
            if (choice.Step != MarkerStep.CheckOverlap || level > 1) return view;
            if (!view.CanInspectOverlap(level, cleared))
                throw new InvalidOperationException("未确认最大放大或已清理过旧星，停止操作。");

            // 两次读帧各自独立校准。没有可靠配对时只接受新建面板，绝不清理。
            var calibration = tp.CalibrateMarkerLocation(frame, mapName, world, view.Projected);
            if (calibration is not { } verified)
                return view with { Choice = new MarkerPlacement(MarkerStep.Create, choice.Pixel) };
            var corrected = MarkerPlacement.Recheck(destination, movement, grid, choice, targets, width, height,
                verified.Transform, verified.Residual);
            return new MarkerView(corrected.Choice, corrected.Grid.Project(destination), zoom, corrected.Grid, world);
        }

        async Task<MarkerView?> ReadAndClickAsync(double level)
        {
            MarkerView? previous = null;
            var observedStars = new HashSet<Point>();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt != 0) await runtime.Delay(250, ct);
                using var frame = CaptureMap(panel, width, height, ct);
                if (ReadPlan(frame, level, observedStars) is not { } plan ||
                    created != null && plan.Choice.Step != MarkerStep.Reuse)
                {
                    previous = null;
                    continue;
                }

                // 所有点击均要求连续两帧投影、缩放、目标图标及决策一致。
                if (previous is not { } last || !plan.IsStableWith(last, width, height))
                {
                    if (allowChange && plan.Choice.Step == MarkerStep.Create)
                        allowChange = detector.CaptureBefore(frame.CacheGreyMat, plan.Projected, firstBefore);
                    previous = plan;
                    continue;
                }

                var choice = plan.Choice;
                if (choice.Step == MarkerStep.CheckOverlap && level > 1) return plan;
                if (choice.Step is MarkerStep.CheckOverlap or MarkerStep.Reuse or MarkerStep.Create)
                {
                    Logger.LogDebug("标记导航 {Step}，缩放 {Zoom:F2}，投影 {Projected}，点击 {Pixel}",
                        choice.Step, plan.Zoom, plan.Projected, choice.Pixel);
                    if (choice.Step is MarkerStep.Create or MarkerStep.CheckOverlap)
                    {
                        if (allowChange)
                            allowChange = choice.Step == MarkerStep.Create && last.Grid == plan.Grid &&
                                last.Zoom == plan.Zoom && last.Projected == plan.Projected && last.Choice.Pixel == choice.Pixel &&
                                detector.CaptureBefore(frame.CacheGreyMat, plan.Projected, secondBefore);
                        starsBeforeCreation = observedStars.ToArray();
                        Cv2.Resize(frame.CacheGreyMat, creationView, new Size(160, 90), 0, 0, InterpolationFlags.Area);
                    }
                    MapMarkerPanel.CheckFrame(runtime, frame, width, height, ct);
                    frame.ClickTo(choice.Pixel.X, choice.Pixel.Y);
                }
                return plan;
            }
            if (created != null)
                throw new InvalidOperationException($"未能确认新建的六角星 {destination}，停止追踪。");
            Logger.LogWarning("标记导航 连续四帧未能确认稳定的投影和操作，不点击地图。");
            return null;
        }
    }

    // 容许星标和界面局部变化，不接受整张地图移动。比较缩略图以抑制捕获噪声。
    internal static bool SameView(Mat before, Mat current)
    {
        if (before.Empty() || current.Empty()) return false;
        using var after = new Mat();
        Cv2.Resize(current, after, before.Size(), 0, 0, InterpolationFlags.Area);
        return Cv2.Norm(before, after, NormTypes.L1) / (before.Width * before.Height) <= 3;
    }

    // 一次定位和图标判断来自同一张截图，不持有原帧。
    internal readonly record struct MarkerView(MarkerPlacement Choice, Point Projected, double Zoom,
        MarkerProjection Grid, Rect World)
    {
        internal bool FromChange { get; init; }

        // 尚未清理且实际缩放到位，才能进入后续的地标与筛选校验。
        internal bool CanInspectOverlap(double requestedZoom, bool cleared) =>
            !cleared && Choice.Step == MarkerStep.CheckOverlap && requestedZoom == 1 && Zoom is >= .95 and <= 1.05;

        // 新建回读只接受原视口。
        internal MarkerProjection? ProjectionForConfirmation(double zoom) =>
            Choice.Step == MarkerStep.Create && Math.Abs(Zoom - zoom) <= .05 ? Grid : null;

        // 检查相邻两帧的世界中心、比例及点击对象。
        public bool IsStableWith(MarkerView previous, int width, int height)
        {
            // 补查必须连续两帧命中同一峰，不与普通识别拼接。
            if (FromChange != previous.FromChange || FromChange && Choice.Pixel != previous.Choice.Pixel) return false;
            var tolerance = 3 * Math.Min(width / 1920d, 1);
            if (Choice.Step == MarkerStep.CheckOverlap &&
                (Choice.Blocker is not Point star || previous.Choice.Blocker is not Point lastStar ||
                 star.DistanceTo(lastStar) > 1 || Choice.Pixel.DistanceTo(previous.Choice.Pixel) > 1)) return false;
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
