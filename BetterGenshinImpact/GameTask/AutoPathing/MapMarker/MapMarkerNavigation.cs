using BetterGenshinImpact.Core.Input;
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
        var correction = await TrackStarAsync(movement, destination, ct);
        movement = movement with { FacingCorrection = correction };
        var result = await new MarkerWalker(runtime).RunAsync(ct, movement, endJudgment);
        ct.ThrowIfCancellationRequested();
        if (!result.Arrived)
            throw new InvalidOperationException($"标记导航未{(movement.FacingOnly ? "朝向" : "到达")} {destination}，{result.State}。");
        if (movement.FacingOnly) Logger.LogInformation("标记导航 已朝向 {Point}", destination);
        else Logger.LogInformation("标记导航 已到达 {Point}", destination);
    }

    // 每个节点独立开图、选点、确认。失败不进入普通移动或批量重试。
    private async Task<double> TrackStarAsync(MarkerMovement movement, Point2d destination, CancellationToken ct)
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
            using (var before = CaptureMap()) zoom = tp.GetBigMapZoomLevel(before);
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
                    return view.Value.Choice.FacingCorrection;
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
                    await tp.MoveMapTo(destination.X, destination.Y, mapName, level);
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

        ImageRegion CaptureMap()
        {
            ct.ThrowIfCancellationRequested();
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
                using var frame = CaptureMap();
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
