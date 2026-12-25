using System.Windows;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 视频人物相对玩家的方向和距离
/// </summary>
/// <param name="Bearing">方向（度），向右为 0，顺时针为正</param>
/// <param name="Distance">距离（游戏单位）</param>
/// <param name="IsDistanceKnown">距离是否准确。小地图比例未知时只能粗略估计，不显示数字</param>
public readonly record struct PointerTarget(double Bearing, double Distance, bool IsDistanceKnown = true)
{
    /// <summary>
    /// 由位移生成
    /// </summary>
    /// <param name="offset">视频人物相对玩家的位移（游戏单位），y 轴向下</param>
    /// <param name="isDistanceKnown">距离是否准确</param>
    public static PointerTarget Create(Vector offset, bool isDistanceKnown = true) =>
        new(PointerMath.GetBearing(offset), offset.Length, isDistanceKnown);
}

/// <summary>
/// 决定目标是否显示：偶尔识别失败时保留上一个结果，离得很近时隐藏。不依赖界面和线程
/// </summary>
public sealed class PointerTargetTracker
{
    /// <summary>识别失败后保留上一个结果多少毫秒</summary>
    private const long HoldMs = 2000;

    /// <summary>距离多少以内隐藏（游戏单位）。太近时方向会乱跳，小地图上也已经能看到人</summary>
    private const double HideDistance = 10;

    /// <summary>隐藏后，距离超过多少才重新出现，避免在边界反复闪烁</summary>
    private const double ShowDistance = 15;

    /// <summary>最近一次识别到的目标</summary>
    private PointerTarget? _last;

    /// <summary>最近一次识别到的时刻（毫秒）</summary>
    private long _lastAt;

    /// <summary>是否因为离得近而隐藏</summary>
    private bool _isNear;

    /// <summary>
    /// 清空，下次识别到之前不显示
    /// </summary>
    public void Reset()
    {
        _last = null;
        _isNear = false;
    }

    /// <summary>
    /// 更新目标，返回要显示的内容，不应显示时返回 null
    /// </summary>
    /// <param name="target">本次识别到的目标，识别失败时为 null</param>
    /// <param name="now">当前时刻（毫秒）</param>
    public PointerTarget? Update(PointerTarget? target, long now)
    {
        if (target != null)
        {
            _last = target;
            _lastAt = now;
        }
        else if (now - _lastAt > HoldMs)
        {
            _last = null;
        }

        if (_last is not { } current)
        {
            _isNear = false;
            return null;
        }

        _isNear = current.Distance <= (_isNear ? ShowDistance : HideDistance);
        return _isNear ? null : current;
    }
}
