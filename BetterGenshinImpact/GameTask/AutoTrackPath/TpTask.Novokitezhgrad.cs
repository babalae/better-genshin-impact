using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Exceptions;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Linq;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

/// <summary>新基捷城雪原放大后特征较少，使用秘境和相邻锚点的图标确认点击位置。</summary>
public partial class TpTask
{
    /// <summary>影蚀的遗伤在提瓦特地图中的点位编号。</summary>
    private const string NovokitezhgradDomainId = "2364";

    /// <summary>秘境左上方的分层传送锚点编号。</summary>
    private const string NovokitezhgradWaypointId = "2353";

    /// <summary>只处理这两个点互为最近邻的普通传送，保留强制坐标和禁用缩放时的原有行为。</summary>
    private bool ShouldUseNovokitezhgradIcons(TeleportTargetContext target)
    {
        return _tpConfig.MapZoomEnabled && !target.Force && target.MapName == nameof(MapTypes.Teyvat)
            && (target.TargetTp.Id, target.NearTp.Id) is (NovokitezhgradDomainId, NovokitezhgradWaypointId)
                or (NovokitezhgradWaypointId, NovokitezhgradDomainId);
    }

    /// <summary>缩略地图上秘境可见，分层锚点隐藏。目标为锚点或秘境无法确认时，放大后再配对。</summary>
    private async Task ClickNovokitezhgradTarget(TeleportTargetContext target)
    {
        var targetIsDomain = target.TargetTp.Id == NovokitezhgradDomainId;
        var view = await PrepareTeleportClickView(target, stopAtOverview: targetIsDomain, keepViewBeforeZoom: true);
        if (targetIsDomain && IsZoomCloseEnough(view.ZoomLevel, GetTeleportTravelZoomLevel()))
        {
            if (TryClickOverviewDomain(view))
            {
                return;
            }

            // 缩略图没有可靠命中时重新检查视野，再按原流程放大并验证两个图标。
            Logger.LogDebug("缩略地图未确认秘境，回退到放大配对");
            view = await PrepareTeleportClickView(target, keepViewBeforeZoom: true);
        }

        await ClickZoomedNovokitezhgradTarget(target, view, targetIsDomain);
    }

    /// <summary>点击前用新帧确认地图仍处于缩略状态，且投影位置附近只有一个匹配的秘境图标。</summary>
    private bool TryClickOverviewDomain(TeleportClickView view)
    {
        using var frame = _runtime.CaptureToRectArea();
        if (!Bv.IsInBigMapUi(frame) || !IsZoomCloseEnough(GetBigMapZoomLevel(frame), GetTeleportTravelZoomLevel()))
        {
            return false;
        }

        // 只接受距投影中心半个图标以内的匹配，避免点到其他秘境。
        var hit = NovokitezhgradMapIcons.FindOverviewDomain(frame.CacheGreyMat, GetMapIconTemplate("Domain.png"),
            view.ClickX, view.ClickY, 12 * _zoomOutMax1080PRatio);
        if (hit == null || !IsGameRegionPointInClickableArea(hit.Value.X, hit.Value.Y, view.RequiredVisibleRadius))
        {
            return false;
        }

        var (x, y, score) = hit.Value;
        frame.ClickTo(x, y);
        Logger.LogDebug("缩略地图直接点击秘境 坐标=({X},{Y}) 缩放={Zoom:F2} 匹配度={Score:F3}", x, y, view.ZoomLevel, score);
        return true;
    }

    /// <summary>新基捷城的秘境和分层锚点互为参照。预测只用于搜索，点击必须落在实际匹配的图标上。</summary>
    private async Task ClickZoomedNovokitezhgradTarget(TeleportTargetContext target, TeleportClickView view, bool targetIsDomain)
    {
        var domain = targetIsDomain ? target.TargetTp : target.NearTp;
        var waypoint = targetIsDomain ? target.NearTp : target.TargetTp;
        var domainTemplate = GetMapIconTemplate("Domain.png");
        var waypointTemplate = GetMapIconTemplate("TeleportWaypoint.png");

        // 地图可能已经放得足够大。用准备阶段认可的实际缩放检查画面是否稳定，仍按当前帧投影。
        var preparedZoomLevel = view.AdjustedZoomLevel ?? view.ZoomLevel;

        // 给地图缩放和图标淡入留出时间。每次都在同一帧内同时验证两个图标。
        const int maxAttempts = 3;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            await _runtime.Delay(120, ct);
            using var frame = _runtime.CaptureToRectArea();
            if (!Bv.IsInBigMapUi(frame))
            {
                continue;
            }

            var zoom = GetBigMapZoomLevel(frame);
            if (!IsZoomCloseEnough(zoom, preparedZoomLevel))
            {
                continue;
            }

            var predicted = PredictTeleportClickPositionAfterZoom(view, zoom);
            var pixelsPerUnit = _tpConfig.MapScaleFactor * _zoomOutMax1080PRatio / zoom;
            // 提瓦特世界坐标的正方向与屏幕坐标相反。
            var offset = new Point2d((waypoint.X - domain.X) * pixelsPerUnit, (waypoint.Y - domain.Y) * pixelsPerUnit);
            // 最后一帧才允许单图标回退，偏差限制在 1080p 下约一个秘境图标的宽度内。
            double? singleRadius = attempt == maxAttempts - 1 ? 24 * _zoomOutMax1080PRatio : null;
            var match = NovokitezhgradMapIcons.FindTarget(frame.CacheGreyMat, domainTemplate, waypointTemplate,
                new Point2d(predicted.ClickX, predicted.ClickY), offset, targetIsDomain,
                AbsoluteMapIconMaxCorrection * _zoomOutMax1080PRatio, singleRadius);
            if (match == null || !IsGameRegionPointInClickableArea(match.Value.X, match.Value.Y, view.RequiredVisibleRadius))
            {
                continue;
            }

            var hit = match.Value;
            frame.ClickTo(hit.X, hit.Y);
            if (hit.DomainScore.HasValue && hit.WaypointScore.HasValue)
            {
                Logger.LogDebug("图标配对成功 目标={Id} 缩放={Zoom:F2} 匹配={Hit}", target.TargetTp.Id, zoom, hit);
            }
            else
            {
                Logger.LogDebug("单图标回退成功 目标={Id} 缩放={Zoom:F2} 匹配={Hit}", target.TargetTp.Id, zoom, hit);
            }
            return;
        }

        throw new TpPointNotActivate($"未能在安全区内确认新基捷城目标图标 {target.TargetTp.Id}，跳过点击");
    }

    /// <summary>按资源文件名复用快速传送已加载并按分辨率缩放的灰度模板。</summary>
    private Mat GetMapIconTemplate(string name)
    {
        return _assets.MapChooseIconRoList.First(ro => GetMapChooseIconFileName(ro) == name).TemplateImageGreyMat
            ?? throw new InvalidOperationException($"缺少传送图标模板 {name}");
    }
}
