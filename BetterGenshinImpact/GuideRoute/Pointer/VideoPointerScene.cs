using System.Windows.Media;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 屏幕指引要画的内容，不可变
/// </summary>
/// <param name="Turn">目标相对镜头的转角（度）：0 为正前方，正数在右边</param>
/// <param name="Distance">距离（游戏单位）。只知道方向时为 null，显示“附近”</param>
/// <param name="Avatar">视频 UP 主的头像，读不到时为 null，改用圆点</param>
public sealed record VideoPointerScene(double Turn, int? Distance, ImageSource? Avatar)
{
    /// <summary>
    /// 是否显示
    /// </summary>
    public bool IsVisible { get; private init; } = true;

    /// <summary>
    /// 不显示
    /// </summary>
    public static VideoPointerScene Hidden { get; } = new(0, null, null) { IsVisible = false };
}
