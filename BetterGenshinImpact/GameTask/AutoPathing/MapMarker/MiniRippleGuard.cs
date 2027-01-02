using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 小地图只把已确认的波纹交给导航。
internal sealed class MiniRippleGuard
{
    private readonly List<(string Kind, Ripple Wave, long Time, bool Confirmed)> _recent = [];

    // 切换界面后丢弃旧观测。
    public void Reset() => _recent.Clear();

    // 判断亮弧是否分布在多个方向。
    public static double Spread(int count, double cos, double sin, double cos2, double sin2)
    {
        // 一阶矩抑制单侧弧，二阶矩抑制相对的两段弧。均匀分散的方向得分高。
        if (count == 0) return 0;
        return Math.Clamp(1 - Math.Sqrt(Math.Max(cos * cos + sin * sin, cos2 * cos2 + sin2 * sin2)) / count, 0, 1);
    }

    // 验证同一圆心的半径变化。
    public bool Confirm(string kind, Ripple wave, long time, double scale, bool requireExpansion = false)
    {
        _recent.RemoveAll(p => time - p.Time > 320);
        bool near = wave.Distance <= 30;
        // 边缘波纹会被裁切，降低分布要求，但仍须证实外扩。近身完整强环可在单帧确认。
        bool clipped = wave.Distance + wave.Radius / scale > 106;
        if (wave.Spread < (clipped ? .20 : .45)) return false;
        bool accepted = !requireExpansion && near && wave.Coverage >= .83 && wave.Spread >= .68;
        foreach (var previous in _recent)
        {
            if (previous.Kind != kind || time - previous.Time < 80) continue;
            var dx = wave.X - previous.Wave.X;
            var dy = wave.Y - previous.Wave.Y;
            if (dx * dx + dy * dy > 9 * scale * scale) continue;
            double growth = (wave.Radius - previous.Wave.Radius) / scale;
            if (growth is >= 4 and <= 12 || (previous.Confirmed && growth is >= 1 and <= 12))
            {
                accepted = true;
                break;
            }
        }
        _recent.Add((kind, wave, time, accepted));
        return accepted;
    }
}
