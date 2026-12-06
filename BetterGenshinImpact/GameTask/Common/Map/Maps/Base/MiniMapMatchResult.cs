using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

/// <summary>同一次成功的小地图定位结果。</summary>
/// <param name="ImagePosition">定位中心在场景原生图像上的坐标。</param>
/// <param name="LayerScale">每游戏单位对应的层图像素数。没有层比例的匹配返回 null。</param>
internal sealed record MiniMapMatchResult(Point2f ImagePosition, float? LayerScale);
