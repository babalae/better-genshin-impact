using System;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

/// <summary>一次特征匹配得到的查询图到训练图的变换，取查询图中心附近的值。</summary>
/// <param name="Center">查询图中心在训练图中的位置。</param>
/// <param name="AxisX">查询图向右 1 像素对应的训练图位移。</param>
/// <param name="AxisY">查询图向下 1 像素对应的训练图位移。</param>
/// <param name="InlierCount">RANSAC 内点数。</param>
internal readonly record struct FeatureTransform(Point2f Center, Point2f AxisX, Point2f AxisY, int InlierCount)
{
    /// <summary>查询图每像素对应的训练图像素数，取两个方向的平均值。</summary>
    public float Scale => (AxisX.X + AxisY.Y) / 2;

    /// <summary>是否只有平移和等比缩放：方向为正、没有旋转、横纵缩放一致。</summary>
    /// <param name="tolerance">允许的偏差，相对缩放的比例。</param>
    public bool IsUniformScale(float tolerance)
    {
        var limit = Scale * tolerance;
        return float.IsFinite(Center.X) && float.IsFinite(Center.Y) && limit > 0 &&
               Math.Abs(AxisX.X - AxisY.Y) <= limit &&
               Math.Abs(AxisX.Y) <= limit &&
               Math.Abs(AxisY.X) <= limit;
    }
}
