using System;
using System.Collections.Generic;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 特殊相邻传送点命中判定纯函数。
/// </summary>
public static class SpecialAdjacentTpPointDecisions
{
    public static (bool hit, double zoom) IsSpecialAdjacentPoint(
        IReadOnlyList<SpecialAdjacentTpPoint>? list,
        double x,
        double y,
        double tolerance,
        double defaultZoom)
    {
        if (list == null || list.Count == 0)
        {
            return (false, defaultZoom);
        }

        foreach (var entry in list)
        {
            if (entry == null)
            {
                continue;
            }

            double dx = x - entry.X;
            double dy = y - entry.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist <= tolerance)
            {
                double zoom = entry.Zoom ?? defaultZoom;
                return (true, zoom);
            }
        }

        return (false, defaultZoom);
    }
}
