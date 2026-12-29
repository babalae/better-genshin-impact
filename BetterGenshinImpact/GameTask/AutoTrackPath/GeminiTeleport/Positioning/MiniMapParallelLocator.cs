using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGI.Plugin.GeminiTeleport;

internal sealed record MiniMapLocateResult(
    Point2f GenshinPos,
    bool NearEdge,
    double ElapsedMs,
    bool UsedGlobalMatch = false);

/// <summary>
/// L1 并行小地图定位器：
/// 在按 M 打开大地图之前截取主界面小地图区域副本，仅在有新鲜宿主导航先验时执行 ~15ms 局部模板匹配，
/// 与开图动画并行（不走 ~1.3s 无先验全局模板匹配，避免阻塞开图；并过滤空白渐入帧）。
/// </summary>
internal static class MiniMapParallelLocator
{
    private const double NavPriorMaxAgeMs = 10_000d;
    private const double EdgeMarginRatio = 0.08d;
    private const double BlankMiniMapMinStdDev = 12.0d;

    /// <summary>
    /// 有新鲜导航先验才截图：若已在大地图则标记并退出；若在主界面则启动后台定位。
    /// </summary>
    public static Task<MiniMapLocateResult?>? TryStartBeforeOpenMap(
        GeminiRuntime runtime,
        GeminiTeleportAssets assets,
        string mapName,
        string mapMatchingMethod,
        ILogger logger,
        CancellationToken ct,
        out bool alreadyInBigMap)
    {
        ct.ThrowIfCancellationRequested();
        alreadyInBigMap = false;
        Mat? miniMapCopy = null;
        Point2f navImg;
        double navAgeMs;
        SceneBaseMapByTemplateMatch sceneMap;

        try
        {
            NavigationPositionCache.InvalidateIfRuntimeChanged(runtime.Binding);
            if (!NavigationPositionCache.TryGetNavImagePrior(mapName, NavPriorMaxAgeMs, out navImg, out navAgeMs))
            {
                return null;
            }

            using var ra = runtime.CaptureToRectArea();
            using var scaleBtn = ra.Find(assets.MapScaleButtonRo);
            if (scaleBtn.IsExist())
            {
                alreadyInBigMap = true;
                return null;
            }

            if (!Bv.IsInMainUi(ra)
                || MapManager.GetMap(mapName, mapMatchingMethod) is not SceneBaseMapByTemplateMatch templateMap
                || !IsPointWithinMapBounds(navImg, templateMap.MapSize)
                || navImg.X <= 1
                || navImg.Y <= 1)
            {
                return null;
            }

            sceneMap = templateMap;
            Rect miniRect = MapAssets.Get(ra).MimiMapRect;
            int x = Math.Clamp(miniRect.X, 0, Math.Max(0, ra.SrcMat.Cols - 1));
            int y = Math.Clamp(miniRect.Y, 0, Math.Max(0, ra.SrcMat.Rows - 1));
            int w = Math.Clamp(miniRect.Width, 0, ra.SrcMat.Cols - x);
            int h = Math.Clamp(miniRect.Height, 0, ra.SrcMat.Rows - y);
            if (w < 32 || h < 32)
            {
                return null;
            }

            using var sub = new Mat(ra.SrcMat, new Rect(x, y, w, h));
            miniMapCopy = sub.Clone();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            logger.LogDebug(ex, "[GeminiLocate] 开图前小地图截图失败，跳过 L1 并行定位");
            return null;
        }

        Mat capturedMini = miniMapCopy;
        // 即使在线程池排队期间取消，也要进入任务释放截取副本。
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (capturedMini)
                {
                    ct.ThrowIfCancellationRequested();
                    // 空白雾帧/黑屏渐入保护：若小地图方差过低（< 12.0），直接放弃以免模板匹配漂移
                    Cv2.MeanStdDev(capturedMini, out _, out var stdDev);
                    double avgStdDev = (stdDev.Val0 + stdDev.Val1 + stdDev.Val2) / 3.0d;
                    if (avgStdDev < BlankMiniMapMinStdDev)
                    {
                        return null;
                    }

                    ct.ThrowIfCancellationRequested();
                    Point2f imgPos = sceneMap.GetMiniMapPosition(capturedMini, navImg.X, navImg.Y, rank: 0);
                    ct.ThrowIfCancellationRequested();
                    if (!IsPointWithinMapBounds(imgPos, sceneMap.MapSize))
                    {
                        return null;
                    }

                    if (!IsLocalMatchDisplacementPlausible(navImg, imgPos, navAgeMs))
                    {
                        logger.LogDebug(
                            "[GeminiLocate] L1 局部匹配位移过大，先验={Prior}、命中={Match}、缓存年龄={AgeMs:0}ms、位移上限={MaxJump:0}px",
                            navImg, imgPos, navAgeMs, GetMaxLocalJumpImagePx(navAgeMs));
                        return null;
                    }

                    var genshinNullable = sceneMap.ConvertImageCoordinatesToGenshinMapCoordinates(imgPos);
                    if (genshinNullable is not Point2f genshinPos
                        || !float.IsFinite(genshinPos.X)
                        || !float.IsFinite(genshinPos.Y))
                    {
                        return null;
                    }

                    return new MiniMapLocateResult(
                        genshinPos,
                        IsNearMapEdge(sceneMap, imgPos),
                        sw.Elapsed.TotalMilliseconds);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
            {
                logger.LogDebug(ex, "[GeminiLocate] L1 小地图并行定位异常");
                return null;
            }
        });
    }

    /// <summary>
    /// 等待后台小地图任务结束并返回结果；即使触发 softTimeout 也继续等待至任务退出，
    /// 确保不会在 <c>Tp()</c> 返回后仍残留后台任务与宿主导航竞争 <c>SceneBaseMapByTemplateMatch.PrevSuccessResult</c>。
    /// </summary>
    public static async Task<MiniMapLocateResult?> AwaitSafelyAsync(
        Task<MiniMapLocateResult?>? task,
        int extraWaitBudgetMs,
        ILogger logger,
        CancellationToken ct)
    {
        if (task is null)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }

        if (!task.IsCompleted && extraWaitBudgetMs > 0 && !ct.IsCancellationRequested)
        {
            await Task.WhenAny(task, Task.Delay(extraWaitBudgetMs, ct));
        }

        if (!task.IsCompleted)
        {
            logger.LogDebug("[GeminiLocate] L1 小地图仍在收尾，同步等待其安全退出避免状态竞争");
        }

        var result = await task;
        ct.ThrowIfCancellationRequested();
        return result;
    }

    internal static double GetMaxLocalJumpImagePx(double navAgeMs)
        => Math.Clamp(120.0 + Math.Max(0.0, navAgeMs) * 0.02, 120.0, 240.0);

    internal static bool IsLocalMatchDisplacementPlausible(Point2f navImg, Point2f matchedImg, double navAgeMs)
    {
        double dx = matchedImg.X - navImg.X;
        double dy = matchedImg.Y - navImg.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        return double.IsFinite(dist) && dist <= GetMaxLocalJumpImagePx(navAgeMs);
    }

    private static bool IsPointWithinMapBounds(Point2f imgPos, Size mapSize)
        => mapSize.Width > 0 && mapSize.Height > 0
           && imgPos.X > 0 && imgPos.Y > 0
           && imgPos.X < mapSize.Width && imgPos.Y < mapSize.Height;

    private static bool IsNearMapEdge(SceneBaseMap map, Point2f imgPos)
    {
        if (map.MapSize.Width <= 0 || map.MapSize.Height <= 0)
        {
            return false;
        }

        double mx = map.MapSize.Width * EdgeMarginRatio;
        double my = map.MapSize.Height * EdgeMarginRatio;
        return imgPos.X < mx
               || imgPos.X > map.MapSize.Width - mx
               || imgPos.Y < my
               || imgPos.Y > map.MapSize.Height - my;
    }
}
