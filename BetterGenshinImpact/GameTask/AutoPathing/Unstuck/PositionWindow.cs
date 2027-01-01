using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 最近一段时间内的坐标，用于判断是否几乎没动
/// </summary>
/// <param name="seconds">保留的时长</param>
public class PositionWindow(double seconds)
{
    /// <summary>按时间排列的坐标，首个坐标不晚于窗口起点</summary>
    private readonly List<(double Time, Point2f Position)> _items = [];

    /// <summary>加入一个坐标，并移除窗口之外的旧坐标</summary>
    /// <param name="time">秒，不能小于上一次的值</param>
    /// <param name="position">坐标</param>
    public void Add(double time, Point2f position)
    {
        _items.Add((time, position));
        // 保留一个不晚于窗口起点的坐标，这样才能确认窗口已经覆盖完整时长
        while (_items.Count > 1 && _items[1].Time <= time - seconds)
        {
            _items.RemoveAt(0);
        }
    }

    /// <summary>窗口已覆盖完整时长，且活动范围小于指定值。比较最大跨度而不是首尾两点，避免绕一圈回到原处时误判</summary>
    /// <param name="range">活动范围</param>
    public bool IsBlocked(double range)
    {
        if (_items.Count < 2 || _items[^1].Time - _items[0].Time < seconds)
        {
            return false;
        }

        var spanX = _items.Max(i => i.Position.X) - _items.Min(i => i.Position.X);
        var spanY = _items.Max(i => i.Position.Y) - _items.Min(i => i.Position.Y);
        return Math.Max(spanX, spanY) < range;
    }

    /// <summary>清空历史</summary>
    public void Clear() => _items.Clear();

    /// <summary>输出窗口内的坐标，用于调试日志</summary>
    public override string ToString() =>
        string.Join(" ", _items.Select(i => $"{i.Time:F1}s({i.Position.X:F1},{i.Position.Y:F1})"));
}
