using System;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 按置信度取舍镜头朝向，短暂识别失败时沿用上一次的结果。门槛的依据见 Docs/design/guide-pointer.md 3.1 节
/// </summary>
public sealed class CameraAngleFilter
{
    /// <summary>置信度达到多少时直接采用</summary>
    private const float ReliableConfidence = 0.5f;

    /// <summary>置信度达到多少时，与上一次接近才采用</summary>
    private const float UsableConfidence = 0.4f;

    /// <summary>置信度一般时，与上一次最多相差多少度</summary>
    private const double MaxUsableDifference = 20;

    /// <summary>识别失败后沿用上一次的结果多少毫秒</summary>
    private const long HoldMs = 1000;

    /// <summary>上一次采用的朝向</summary>
    private float? _last;

    /// <summary>上一次采用的时刻（毫秒）</summary>
    private long _lastAt;

    /// <summary>
    /// 清空，离开主界面时调用
    /// </summary>
    public void Reset() => _last = null;

    /// <summary>
    /// 更新一次识别结果，返回可用的朝向，识别不出时返回 null
    /// </summary>
    /// <param name="angle">识别出的朝向（度）</param>
    /// <param name="confidence">置信度</param>
    /// <param name="now">当前时刻（毫秒）</param>
    public float? Update(float angle, float confidence, long now)
    {
        if (now - _lastAt > HoldMs)
        {
            _last = null;
        }

        var isUsable = confidence >= ReliableConfidence
                       || confidence >= UsableConfidence && _last is { } last
                                                         && Math.Abs(PointerMath.Normalize(angle - last)) <= MaxUsableDifference;
        if (isUsable)
        {
            _last = angle;
            _lastAt = now;
        }

        return _last;
    }
}
