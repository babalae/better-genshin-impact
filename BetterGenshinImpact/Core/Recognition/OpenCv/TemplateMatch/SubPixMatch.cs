using System;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;

public static class SubPixMatch
{
    //读取最值点周围3x3区域进行二次拟合

    public static Point2f Fit(Mat src, Point loc)
    {
        // 参数校验
        if (src.Empty())
            throw new Exception("输入矩阵为空");
        if (src.Width < 3 || src.Height < 3)
            throw new Exception("输入矩阵过小");
        if (loc.X < 0 || loc.Y < 0 || loc.X >= src.Width || loc.Y >= src.Height)
            throw new Exception("输入点位超出范围");

        // 边界约束：确保3x3邻域有效
        var clampedX = Math.Clamp(loc.X, 1, src.Width - 2);
        var clampedY = Math.Clamp(loc.Y, 1, src.Height - 2);
        // 提取并预处理3x3邻域；匹配结果通常已经是单通道浮点图。
        using var roi = src.Type() == MatType.CV_32FC1 ? null : new Mat(src, new Rect(clampedX - 1, clampedY - 1, 3, 3));
        using var converted = roi == null ? null : new Mat();
        roi?.ConvertTo(converted!, MatType.CV_64FC1);
        var (a, b, c, d, e) = converted == null ? FitCoefficients(src, clampedX, clampedY) : FitCoefficients(converted, 1, 1);

        // 计算二次方程判别式
        var discriminant = c * c - 4 * a * b;
        const double epsilon = 1e-20;
        if (!double.IsFinite(discriminant) || Math.Abs(discriminant) < epsilon)
        {
            return loc;
        }
        // 计算偏移量并约束范围
        var offsetX = (2 * b * d - c * e) / discriminant;
        var offsetY = (2 * a * e - c * d) / discriminant;
        offsetX = Math.Clamp(offsetX, -1.0, 1.0);
        offsetY = Math.Clamp(offsetY, -1.0, 1.0);
        return new Point2f((float)(offsetX + clampedX), (float)(offsetY + clampedY));
    }

    /// <summary>从有效的 3×3 邻域最小二乘拟合 a*x² + b*y² + c*x*y + d*x + e*y + f。</summary>
    internal static (double A, double B, double C, double D, double E) FitCoefficients(Mat scores, int x, int y)
    {
        bool single = scores.Type() == MatType.CV_32FC1;
        double At(int row, int col) => single ? scores.At<float>(row, col) : scores.At<double>(row, col);

        double tl = At(y - 1, x - 1), tc = At(y - 1, x), tr = At(y - 1, x + 1);
        double ml = At(y, x - 1), mc = At(y, x), mr = At(y, x + 1);
        double bl = At(y + 1, x - 1), bc = At(y + 1, x), br = At(y + 1, x + 1);
        double left = tl + ml + bl, right = tr + mr + br;
        double top = tl + tc + tr, bottom = bl + bc + br;
        return ((left + right - 2 * (tc + mc + bc)) / 6, (top + bottom - 2 * (ml + mc + mr)) / 6,
            (tl - tr - bl + br) / 4, (right - left) / 6, (bottom - top) / 6);
    }
}
