using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using System;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 移动方式、精度和图层换算都以本段的目标节点为准。
internal readonly record struct MarkerMovement(string MoveMode, bool Precise, double WorldLength = 0, MapTypes Map = MapTypes.Teyvat,
    bool FacingOnly = false)
{
    internal bool IsPath { get; init; } // 非精确的 target 仍不使用普通途径点的 W 估速
    // 仅拖图时记录角色世界坐标，供后续净距和方位校正共用。
    internal OpenCvSharp.Point2d? PlayerOrigin { get; init; }
    internal double FacingCorrection { get; init; }
    internal const double FacingTolerance = 2;

    // 沿用地图追踪图像坐标下的到达阈值。
    public double ArrivalDistance => Precise ? 2 : 8;

    // 与 SceneBaseMap 的图块宽度 / 1024 一致。六张独立地图都使用 1024 图块。
    public double ImageScale => Map == MapTypes.Teyvat ? TeyvatMap.TeyvatMapImageBlockWidth / 1024d : 1d;

    // 从目标节点读取移动模式和所属地图。
    public static MarkerMovement FromWaypoint(WaypointForTrack point, bool precise, double worldLength)
    {
        if (!double.IsFinite(point.GameX) || !double.IsFinite(point.GameY))
            throw new ArgumentException("标记导航节点坐标无效。");
        var map = MapTypesExtensions.ParseFromName(point.MapName);
        if (!Enum.IsDefined(map))
            throw new ArgumentException($"标记导航不支持地图 {point.MapName}。");
        // 方位点严格复用原目标附近的牛头，忽略移动模式和虚构的段长。
        if (point.MarkerFacingOnly)
            return new MarkerMovement(MoveModeEnum.Walk.Code, true, 0, map, FacingOnly: true);
        var mode = string.IsNullOrWhiteSpace(point.MoveMode) ? MoveModeEnum.Walk.Code : point.MoveMode;
        if (mode != MoveModeEnum.Walk.Code && mode != MoveModeEnum.Run.Code && mode != MoveModeEnum.Dash.Code &&
            mode != MoveModeEnum.Jump.Code && mode != MoveModeEnum.Fly.Code && mode != MoveModeEnum.Swim.Code)
            throw new ArgumentException($"标记导航不支持移动模式 {mode}。");
        return new MarkerMovement(mode, precise, worldLength, map) { IsPath = point.Type == WaypointType.Path.Code };
    }
}
