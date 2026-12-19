using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace BetterGenshinImpact.GameTask.Model.GameUI;

/// <summary>
/// 网格翻页的画面签名：保存整张 ROI 灰度图，用 OpenCV 向量化（AbsDiff）比较两帧是否相同。
/// 用于停稳判定；行带签名 RowBands 另用于翻页后的重叠行计算。
/// </summary>
internal sealed class GridPageSignature : IDisposable
{
    /// <summary>判定相同时允许的平均绝对差上限。</summary>
    private const double MeanTolerance = 1.5;

    /// <summary>离群像素的绝对差阈值：超过该值的像素计入离群像素。</summary>
    /// <remarks>按离群像素占比判定同一画面；阈值待实机标定。</remarks>
    private const int OutlierDiffThreshold = 6;

    /// <summary>判定相同时允许的离群像素占总像素的比例上限（待实机标定）。</summary>
    private const double OutlierPixelFraction = 0.001;

    /// <summary>整页灰度图（CV_8UC1，与 ROI 同尺寸），由本对象持有。</summary>
    private readonly Mat _gray;

    /// <summary>行带签名的缩小宽度。</summary>
    private const int RowWidth = 96;

    /// <summary>行带签名的缩小高度。</summary>
    private const int RowHeight = 12;

    /// <summary>行带签名判定为相同时的平均绝对差上限。</summary>
    private const double RowMeanTolerance = 8;

    /// <summary>包装一张已转好的整页灰度图。</summary>
    private GridPageSignature(Mat gray)
    {
        _gray = gray;
    }

    /// <summary>
    /// 从 ROI 图像生成整页灰度签名（整张灰度图，供 Cv2.Absdiff 比较）。
    /// </summary>
    /// <param name="roi">网格 ROI 图像。</param>
    /// <returns>持有的签名对象，用完须 Dispose。</returns>
    public static GridPageSignature From(Mat roi)
    {
        Mat gray = new();
        try
        {
            Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);
            return new GridPageSignature(gray);
        }
        catch
        {
            gray.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 比较两个整页签名是否相同：平均绝对差 ≤1.5，且超过阈值的离群像素占比 ≤0.1%。
    /// </summary>
    /// <param name="other">另一个签名。</param>
    /// <returns>相同时返回 true。</returns>
    public bool Same(GridPageSignature other)
    {
        if (other == null || ReferenceEquals(this, other))
        {
            return ReferenceEquals(this, other);
        }
        if (_gray.Rows != other._gray.Rows || _gray.Cols != other._gray.Cols || _gray.Empty() || other._gray.Empty())
        {
            return false;
        }

        using Mat diff = new();
        Cv2.Absdiff(_gray, other._gray, diff);

        if (Cv2.Mean(diff).Val0 > MeanTolerance)
        {
            return false;
        }

        using Mat outlierMask = new();
        Cv2.Threshold(diff, outlierMask, OutlierDiffThreshold, 1, ThresholdTypes.Binary);
        int outlierCount = Cv2.CountNonZero(outlierMask);
        return outlierCount <= _gray.Total() * OutlierPixelFraction;
    }

    /// <summary>释放本对象持有的灰度图。</summary>
    public void Dispose()
    {
        _gray.Dispose();
    }

    /// <summary>
    /// 按 <see cref="GridCell.RowNum"/> 为每一行生成行带签名。
    /// </summary>
    /// <param name="roi">网格 ROI 图像。</param>
    /// <param name="cells">已聚类的网格格子。</param>
    /// <returns>按行号顺序排列的行带签名。</returns>
    public static byte[][] RowBands(Mat roi, IEnumerable<GridCell> cells)
    {
        var result = new List<byte[]>();
        foreach (var row in cells.GroupBy(c => c.RowNum).OrderBy(g => g.Key))
        {
            int top = Math.Clamp(row.Min(c => c.Rect.Y), 0, roi.Height - 1);
            int bottom = Math.Clamp(row.Max(c => c.Rect.Bottom), top + 1, roi.Height);
            using Mat band = new(roi, new Rect(0, top, roi.Width, bottom - top));
            using Mat gray = band.CvtColor(ColorConversionCodes.BGR2GRAY);
            using Mat small = new();
            Cv2.Resize(gray, small, new Size(RowWidth, RowHeight), 0, 0, InterpolationFlags.Area);
            var signature = new byte[small.Rows * small.Cols];
            Marshal.Copy(small.Data, signature, 0, signature.Length);
            result.Add(signature);
        }
        return result.ToArray();
    }

    /// <summary>
    /// 找上一屏行带与下一屏行带的最长“上屏后缀 = 下屏前缀”重叠行数。
    /// </summary>
    /// <param name="previous">上一屏的行带签名。</param>
    /// <param name="next">下一屏的行带签名。</param>
    /// <returns>重叠行数；无重叠返回 0。</returns>
    public static int FindOverlap(IReadOnlyList<byte[]> previous, IReadOnlyList<byte[]> next)
    {
        if (previous == null || next == null || previous.Count == 0 || next.Count == 0)
        {
            return 0;
        }

        for (int k = Math.Min(previous.Count, next.Count); k > 0; k--)
        {
            bool matches = true;
            for (int i = 0; i < k; i++)
            {
                if (!RowSame(previous[previous.Count - k + i], next[i]))
                {
                    matches = false;
                    break;
                }
            }
            if (matches)
            {
                return k;
            }
        }
        return 0;
    }

    /// <summary>比较两条行带签名是否相同。</summary>
    private static bool RowSame(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            return false;
        }

        long sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            sum += Math.Abs(a[i] - b[i]);
        }
        return sum <= a.Length * RowMeanTolerance;
    }
}
