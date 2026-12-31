using System.Collections.Generic;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 走过的轨迹，脱困时用来原路退回
/// </summary>
public class MovementTrail
{
    /// <summary>相邻两个轨迹点的最小间距</summary>
    private const double MinSpacing = 1;

    /// <summary>最多保留的轨迹点数量</summary>
    private const int MaxCount = 60;

    /// <summary>按行走顺序排列的轨迹点</summary>
    private readonly List<Point2f> _points = [];

    /// <summary>加入当前坐标，离上一个点太近时忽略</summary>
    /// <param name="position">当前坐标</param>
    public void Add(Point2f position)
    {
        if (_points.Count > 0 && _points[^1].DistanceTo(position) < MinSpacing)
        {
            return;
        }

        _points.Add(position);
        if (_points.Count > MaxCount)
        {
            _points.RemoveAt(0);
        }
    }

    /// <summary>清空轨迹，传送后调用</summary>
    public void Clear() => _points.Clear();

    /// <summary>取得从指定位置原路退回时依次经过的点，由近到远。轨迹不够长时退到最早的点</summary>
    /// <param name="from">开始退回的位置</param>
    public IReadOnlyList<Point2f> GetRetreatPoints(Point2f from)
    {
        var result = new List<Point2f>();
        for (var i = _points.Count - 1; i >= 0; i--)
        {
            // 每隔一段距离取一个点，直到离开始位置足够远
            var required = UnstuckOptions.RetreatStep * (result.Count + 1);
            if (_points[i].DistanceTo(from) < required)
            {
                continue;
            }

            result.Add(_points[i]);
            if (required >= UnstuckOptions.RetreatDistance)
            {
                break;
            }
        }

        return result;
    }
}
