using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace BetterGenshinImpact.Core.Recognition.OCR.Engine;

/// <summary>OCR 概率行的 SIMD 最大值查找，保持标量逐项比较的首索引及异常值语义。</summary>
internal static class OcrArgMax
{
    /// <summary>返回最大概率及最早索引；短行、NaN 和特殊极值使用原来的标量逻辑。</summary>
    internal static (float Value, int Index) Find(ReadOnlySpan<float> row)
    {
        var lanes = Vector<float>.Count;
        if (!Vector.IsHardwareAccelerated || row.Length < lanes * 2) return Scalar(row);
        var vectors = MemoryMarshal.Cast<float, Vector<float>>(row);
        var maximum = vectors[0];
        if (!Vector.EqualsAll(maximum, maximum)) return Scalar(row);
        for (var i = 1; i < vectors.Length; i++)
        {
            var current = vectors[i];
            if (!Vector.EqualsAll(current, current)) return Scalar(row);
            maximum = Vector.Max(maximum, current);
        }
        var value = maximum[0];
        for (var i = 1; i < lanes; i++) value = MathF.Max(value, maximum[i]);
        for (var i = vectors.Length * lanes; i < row.Length; i++)
        {
            if (float.IsNaN(row[i])) return Scalar(row);
            value = MathF.Max(value, row[i]);
        }
        if (!float.IsFinite(value) || value == float.MinValue) return Scalar(row);

        // 第二遍定位首个命中，从原数组返回值以保留正负零等位模式。
        var target = new Vector<float>(value);
        for (var i = 0; i < vectors.Length; i++)
        {
            if (!Vector.EqualsAny(vectors[i], target)) continue;
            for (var lane = 0; lane < lanes; lane++)
            {
                var index = i * lanes + lane;
                if (row[index] == value) return (row[index], index);
            }
        }
        for (var i = vectors.Length * lanes; i < row.Length; i++)
            if (row[i] == value) return (row[i], i);
        return Scalar(row);
    }

    /// <summary>保留原 Rec 实现的严格大于比较、默认索引及 float.MinValue 初值。</summary>
    private static (float Value, int Index) Scalar(ReadOnlySpan<float> row)
    {
        var value = float.MinValue;
        var index = 0;
        for (var i = 0; i < row.Length; i++)
        {
            if (row[i] <= value || float.IsNaN(row[i])) continue;
            value = row[i];
            index = i;
        }
        return (value, index);
    }
}
