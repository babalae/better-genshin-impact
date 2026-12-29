using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGI.Plugin.GeminiTeleport;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

/// <summary>
/// 基米传送可插拔实现：通过 <see cref="ITpTaskFactory"/> 接入主程序，默认不启用，不影响内置标准传送。
/// </summary>
[PluggableImpl("gemini", "基米传送", IsDefault = false,
    Description = "基于多级定位、耗时代价规划与实测自校准的大地图传送引擎。")]
public sealed class GeminiTpTaskFactory : ITpTaskFactory
{
    /// <inheritdoc />
    public ITpTask Create(GameRuntime runtime, AllConfig config, CancellationToken ct)
        => new GeminiTpTaskAdapter(runtime, config, ct);
}

internal sealed class GeminiTpTaskAdapter(GameRuntime runtime, AllConfig config, CancellationToken ct) : ITpTask
{
    private readonly TpTask _fallback = new(runtime, config, ct);
    private readonly TpConfig _tpConfig = config.TpConfig;

    // 固定神像由基米 Tp 自行开图，避免两套地图就绪判定在动画中重复按 M；就近选择仍需先开图读地图中心。
    internal static bool ShouldPreOpenMapForStatue(bool useNearestStatue) => useNearestStatue;

    public async Task TpToStatueOfTheSeven()
    {
        if (ShouldPreOpenMapForStatue(_tpConfig.IsReviveInNearestStatueOfTheSeven))
        {
            await _fallback.CheckInBigMapUi();
        }

        string? country = _tpConfig.ReviveStatueOfTheSevenCountry;
        string? area = _tpConfig.ReviveStatueOfTheSevenArea;
        double x = _tpConfig.ReviveStatueOfTheSevenPointX;
        double y = _tpConfig.ReviveStatueOfTheSevenPointY;

        if (_tpConfig.IsReviveInNearestStatueOfTheSeven)
        {
            var center = _fallback.GetBigMapCenterPoint(MapTypes.Teyvat.ToString());
            var nearest = TpTask.GetNearestGoddess(center.X, center.Y);
            country = nearest.Country;
            area = nearest.Level1Area;
            x = nearest.X;
            y = nearest.Y;
        }

        TaskControl.Logger.LogInformation("将传送至 {Country} {Area} 七天神像", country, area);
        await Tp(x, y, MapTypes.Teyvat.ToString(), force: false);
        await runtime.Delay((int)(_tpConfig.HpRestoreDuration * 1000), ct);
    }

    public Task<(double, double)> Tp(double tpX, double tpY, string mapName = "Teyvat", bool force = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, runtime.Stopping);
        var gemini = new GeminiTpTask(runtime, config, linked.Token);
        return gemini.Tp(tpX, tpY, mapName, force);
    }

    public Task OpenBigMapUi(int retryCount = 3, string? mapName = null) => _fallback.OpenBigMapUi(retryCount, mapName);
    public Task CheckInBigMapUi(string? mapName = null) => _fallback.CheckInBigMapUi(mapName);
    public Task MoveMapTo(double x, double y, string mapName, double finalZoomLevel = 2) => _fallback.MoveMapTo(x, y, mapName, finalZoomLevel);
    public Task ClickMapPoint(double x, double y, string mapName) => _fallback.ClickMapPoint(x, y, mapName);
    public Task MouseClickAndMove(int x1, int y1, int x2, int y2) => _fallback.MouseClickAndMove(x1, y1, x2, y2);
    public Task AdjustMapZoomLevel(double zoomLevel, double targetZoomLevel) => _fallback.AdjustMapZoomLevel(zoomLevel, targetZoomLevel);
    public Point2f GetPositionFromBigMap(string mapName) => _fallback.GetPositionFromBigMap(mapName);
    public Point2f? GetPositionFromBigMapNullable(string mapName) => _fallback.GetPositionFromBigMapNullable(mapName);
    public Rect GetBigMapRect(string mapName) => _fallback.GetBigMapRect(mapName);
    public Point2f GetBigMapCenterPoint(string mapName) => _fallback.GetBigMapCenterPoint(mapName);
    public List<GiTpPosition> GetNearestNTpPoints(double x, double y, string mapName, int n = 1) => _fallback.GetNearestNTpPoints(x, y, mapName, n);
    public Task<bool> SwitchRecentlyCountryMap(double x, double y, string? forceCountry = null) => _fallback.SwitchRecentlyCountryMap(x, y, forceCountry);
    public Task SwitchArea(string areaName) => _fallback.SwitchArea(areaName);
    public double GetBigMapZoomLevel(ImageRegion region) => _fallback.GetBigMapZoomLevel(region);
}
