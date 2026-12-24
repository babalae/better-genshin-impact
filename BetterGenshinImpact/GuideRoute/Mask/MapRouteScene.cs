using System.Collections.Generic;
using System.Windows.Media;
using BetterGenshinImpact.GuideRoute.Routes;

namespace BetterGenshinImpact.GuideRoute.Mask;

/// <summary>
/// 遮罩上要画的路线，不可变
/// </summary>
/// <param name="Segments">全部路段，底图坐标</param>
/// <param name="Progress">玩家走到了哪里（视频秒数），小地图只画它前后的一段。还没就位时为播放位置</param>
/// <param name="Walked">玩家走过的路线到哪里为止（视频秒数），之前的部分画成灰色</param>
/// <param name="VideoPosition">视频中的人物现在的位置</param>
/// <param name="Target">需要前往的位置，正在沿路线走时为 null</param>
public sealed record MapRouteScene(
    IReadOnlyList<RouteSegment> Segments,
    double Progress,
    double Walked,
    RoutePosition? VideoPosition,
    RoutePosition? Target)
{
    /// <summary>
    /// 还不足以形成路线的位置，用头像标出
    /// </summary>
    public IReadOnlyList<RouteSpot> Spots { get; init; } = [];

    /// <summary>
    /// 视频 UP 主的头像，读不到时为 null，改用圆点
    /// </summary>
    public ImageSource? Avatar { get; init; }

    /// <summary>
    /// 不画任何内容
    /// </summary>
    public static MapRouteScene Empty { get; } = new([], 0, 0, null, null);
}
