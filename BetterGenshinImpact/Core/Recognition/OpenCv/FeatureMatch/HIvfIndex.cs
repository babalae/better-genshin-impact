using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

/// <summary>
/// 二级分层 IVF（H-IVF）RootSIFT <c>u7</c> + 正北方向角预过滤检索核（移植自 Rust 版 <c>hivf.rs</c>）。
/// 用于替代高内存、高重建成本的 OpenCV <c>FlannBasedMatcher</c>，零外部依赖。
/// </summary>
internal sealed class HIvfIndex
{
    /// <summary>SIFT 描述子维度。</summary>
    public const int SiftDim = 128;

    /// <summary>默认环状方向角容差（22 ≈ ±30.9°，256 对应 360°）。</summary>
    public const byte DefaultAngleTolU8 = 22;

    /// <summary>Lowe's Ratio 阈值 0.75 的平方分子。</summary>
    public const ulong RatioSqNum = 9;

    /// <summary>Lowe's Ratio 阈值 0.75 的平方分母。</summary>
    public const ulong RatioSqDen = 16;

    /// <summary>局部块启用 H-IVF 的点数门槛，低于此值直接走 u7 精确暴力匹配。</summary>
    public const int BlockHivfThreshold = 1024;

    /// <summary>sqrt(v / 255) * 127 的 RootSIFT u7 量化查表。</summary>
    private static readonly byte[] U7Lut = CreateU7Lut();

    private readonly int _k1;
    private readonly int _k2;
    private readonly byte[] _coarse;
    private readonly uint[] _coarseNorms;
    private readonly byte[] _fine;
    private readonly uint[] _fineNorms;
    private readonly int[] _offsets;
    private readonly Point2f[] _permPts;
    private readonly byte[] _permAng;
    private readonly byte[] _permDesc;
    private readonly uint[] _permNorms;

    /// <summary>索引内特征点总数。</summary>
    public int Count => _permPts.Length;

    private HIvfIndex(
        int k1,
        int k2,
        byte[] coarse,
        uint[] coarseNorms,
        byte[] fine,
        uint[] fineNorms,
        int[] offsets,
        Point2f[] permPts,
        byte[] permAng,
        byte[] permDesc,
        uint[] permNorms)
    {
        _k1 = k1;
        _k2 = k2;
        _coarse = coarse;
        _coarseNorms = coarseNorms;
        _fine = fine;
        _fineNorms = fineNorms;
        _offsets = offsets;
        _permPts = permPts;
        _permAng = permAng;
        _permDesc = permDesc;
        _permNorms = permNorms;
    }

    /// <summary>将角度（度）量化为 <c>u8</c>（256 == 360°）。</summary>
    public static byte AngleDegToU8(float angleDeg)
    {
        if (!float.IsFinite(angleDeg) || angleDeg < 0f)
        {
            return 0;
        }

        float norm = angleDeg % 360f;
        if (norm < 0f)
        {
            norm += 360f;
        }

        int bin = (int)MathF.Round(norm * (256f / 360f));
        return (byte)(bin & 0xFF);
    }

    /// <summary>计算两个量化方向角的环状距离。</summary>
    public static byte CircDistU8(byte a, byte b)
    {
        byte d = unchecked((byte)(a - b));
        byte neg = unchecked((byte)(0 - d));
        return d < neg ? d : neg;
    }

    /// <summary>获取全局大地图/整图的推荐 H-IVF 参数。</summary>
    public static (int K1, int K2, int Nprobe1, int Nprobe2) GetGlobalParams(int count)
    {
        if (count >= 40_000)
        {
            return (32, 16, 3, 12);
        }

        if (count >= 2_000)
        {
            return (16, 16, 2, 8);
        }

        if (count >= 256)
        {
            return (8, 8, 2, 8);
        }

        return (1, 1, 1, 1);
    }

    /// <summary>获取局部块的推荐 H-IVF 参数。</summary>
    public static (int K1, int K2, int Nprobe1, int Nprobe2) GetBlockParams(int count)
    {
        return count >= 8_192 ? (16, 8, 3, 12) : (8, 8, 3, 12);
    }

    /// <summary>
    /// 从 OpenCV 描述子矩阵（<c>CV_8UC1</c> 或 <c>CV_32FC1</c>）提取 RootSIFT <c>u7</c> 数组与平方模长。
    /// </summary>
    public static void QuantizeDescriptorsToU7(Mat descriptors, out byte[] u7, out uint[] norms)
    {
        int n = descriptors.Rows;
        if (n <= 0 || descriptors.Cols != SiftDim || descriptors.Channels() != 1)
        {
            u7 = [];
            norms = [];
            return;
        }

        Mat src = descriptors;
        Mat? temp = null;
        try
        {
            if (!descriptors.IsContinuous())
            {
                temp = descriptors.Clone();
                src = temp;
            }

            u7 = new byte[n * SiftDim];
            norms = new uint[n];

            if (src.Type() == MatType.CV_8UC1)
            {
                var raw = new byte[n * SiftDim];
                Marshal.Copy(src.Data, raw, 0, raw.Length);
                QuantizeU8RowsInto(raw, u7, norms);
            }
            else if (src.Type() == MatType.CV_32FC1)
            {
                var raw = new float[n * SiftDim];
                Marshal.Copy(src.Data, raw, 0, raw.Length);
                QuantizeF32RowsInto(raw, u7, norms);
            }
            else
            {
                using var u8Mat = new Mat();
                src.ConvertTo(u8Mat, MatType.CV_8UC1);
                var raw = new byte[n * SiftDim];
                Marshal.Copy(u8Mat.Data, raw, 0, raw.Length);
                QuantizeU8RowsInto(raw, u7, norms);
            }
        }
        finally
        {
            temp?.Dispose();
        }
    }

    /// <summary>
    /// 提取特征点坐标、量化方向角及 RootSIFT <c>u7</c> 描述子，可选执行 64×64 网格 Top-K 抽稀（用于超大图）。
    /// </summary>
    public static void ExtractFeaturesToU7(
        KeyPoint[] keyPoints,
        Mat descriptors,
        bool thinGridTopK,
        out Point2f[] pts,
        out byte[] angles,
        out byte[] u7,
        out uint[] norms,
        float cellPx = 64f,
        int capPerCell = 20)
    {
        int n = keyPoints.Length;
        if (n == 0 || descriptors.Rows != n || descriptors.Cols != SiftDim)
        {
            pts = [];
            angles = [];
            u7 = [];
            norms = [];
            return;
        }

        if (!thinGridTopK || capPerCell <= 0)
        {
            pts = new Point2f[n];
            angles = new byte[n];
            for (int i = 0; i < n; i++)
            {
                pts[i] = keyPoints[i].Pt;
                angles[i] = AngleDegToU8(keyPoints[i].Angle);
            }

            QuantizeDescriptorsToU7(descriptors, out u7, out norms);
            return;
        }

        // 计算特征点覆盖范围并按网格分桶，每格保留 response 最高的 capPerCell 个特征点
        float maxX = 1f;
        float maxY = 1f;
        for (int i = 0; i < n; i++)
        {
            if (keyPoints[i].Pt.X > maxX) maxX = keyPoints[i].Pt.X;
            if (keyPoints[i].Pt.Y > maxY) maxY = keyPoints[i].Pt.Y;
        }

        int cols = Math.Max(1, (int)MathF.Ceiling((maxX + 1f) / cellPx));
        int rows = Math.Max(1, (int)MathF.Ceiling((maxY + 1f) / cellPx));
        var buckets = new List<(float Response, int Index)>?[rows * cols];

        for (int i = 0; i < n; i++)
        {
            int c = Math.Clamp((int)(keyPoints[i].Pt.X / cellPx), 0, cols - 1);
            int r = Math.Clamp((int)(keyPoints[i].Pt.Y / cellPx), 0, rows - 1);
            int bi = r * cols + c;
            var list = buckets[bi] ??= [];
            list.Add((keyPoints[i].Response, i));
        }

        var keep = new List<int>(n);
        for (int bi = 0; bi < buckets.Length; bi++)
        {
            var list = buckets[bi];
            if (list == null)
            {
                continue;
            }

            if (list.Count > capPerCell)
            {
                list.Sort(static (a, b) => b.Response.CompareTo(a.Response));
                for (int k = 0; k < capPerCell; k++)
                {
                    keep.Add(list[k].Index);
                }
            }
            else
            {
                for (int k = 0; k < list.Count; k++)
                {
                    keep.Add(list[k].Index);
                }
            }
        }

        keep.Sort();
        int m = keep.Count;
        pts = new Point2f[m];
        angles = new byte[m];
        u7 = new byte[m * SiftDim];
        norms = new uint[m];

        Mat src = descriptors;
        Mat? temp = null;
        try
        {
            if (!descriptors.IsContinuous())
            {
                temp = descriptors.Clone();
                src = temp;
            }

            var lut = U7Lut;
            if (src.Type() == MatType.CV_8UC1)
            {
                var rowBuf = new byte[SiftDim];
                for (int oi = 0; oi < m; oi++)
                {
                    int si = keep[oi];
                    pts[oi] = keyPoints[si].Pt;
                    angles[oi] = AngleDegToU8(keyPoints[si].Angle);
                    Marshal.Copy(src.Data + si * SiftDim, rowBuf, 0, SiftDim);
                    int dstOff = oi * SiftDim;
                    uint s = 0;
                    for (int j = 0; j < SiftDim; j++)
                    {
                        byte v = lut[rowBuf[j]];
                        u7[dstOff + j] = v;
                        s += (uint)v * v;
                    }

                    norms[oi] = s;
                }
            }
            else
            {
                using var u8Mat = src.Type() == MatType.CV_32FC1 ? null : new Mat();
                Mat useMat = src;
                if (u8Mat != null)
                {
                    src.ConvertTo(u8Mat, MatType.CV_8UC1);
                    useMat = u8Mat;
                }

                if (useMat.Type() == MatType.CV_32FC1)
                {
                    var rowBuf = new float[SiftDim];
                    for (int oi = 0; oi < m; oi++)
                    {
                        int si = keep[oi];
                        pts[oi] = keyPoints[si].Pt;
                        angles[oi] = AngleDegToU8(keyPoints[si].Angle);
                        Marshal.Copy(useMat.Data + si * SiftDim * sizeof(float), rowBuf, 0, SiftDim);
                        int dstOff = oi * SiftDim;
                        uint s = 0;
                        for (int j = 0; j < SiftDim; j++)
                        {
                            int clamped = (int)MathF.Round(Math.Clamp(rowBuf[j], 0f, 255f));
                            byte v = lut[clamped];
                            u7[dstOff + j] = v;
                            s += (uint)v * v;
                        }

                        norms[oi] = s;
                    }
                }
                else
                {
                    var rowBuf = new byte[SiftDim];
                    for (int oi = 0; oi < m; oi++)
                    {
                        int si = keep[oi];
                        pts[oi] = keyPoints[si].Pt;
                        angles[oi] = AngleDegToU8(keyPoints[si].Angle);
                        Marshal.Copy(useMat.Data + si * SiftDim, rowBuf, 0, SiftDim);
                        int dstOff = oi * SiftDim;
                        uint s = 0;
                        for (int j = 0; j < SiftDim; j++)
                        {
                            byte v = lut[rowBuf[j]];
                            u7[dstOff + j] = v;
                            s += (uint)v * v;
                        }

                        norms[oi] = s;
                    }
                }
            }
        }
        finally
        {
            temp?.Dispose();
        }
    }

    /// <summary>
    /// 从已量化的 RootSIFT <c>u7</c> 特征构建二级分层 IVF 索引。
    /// </summary>
    public static HIvfIndex BuildFromU7(Point2f[] pts, byte[] angles, byte[] desc, uint[] norms, int k1, int k2)
    {
        int n = pts.Length;
        if (angles.Length != n || norms.Length != n || desc.Length != n * SiftDim)
        {
            throw new ArgumentException("HIvfIndex 输入数组长度不一致");
        }

        if (n == 0)
        {
            return new HIvfIndex(0, 0, [], [], [], [], [0], [], [], [], []);
        }

        k1 = Math.Clamp(k1, 1, n);
        k2 = Math.Max(1, k2);
        int threads = Math.Clamp(Environment.ProcessorCount, 1, 4);

        // 1. 粗聚类 K1（最多 8192 均匀采样点，6 轮迭代）
        int s1N = Math.Min(8192, n);
        int step1 = Math.Max(1, n / s1N);
        var s1 = new byte[s1N * SiftDim];
        var s1Norms = new uint[s1N];
        for (int i = 0; i < s1N; i++)
        {
            int srcIdx = (i * step1) % n;
            Buffer.BlockCopy(desc, srcIdx * SiftDim, s1, i * SiftDim, SiftDim);
            s1Norms[i] = norms[srcIdx];
        }

        KMeansSmall(s1, s1Norms, s1N, k1, 6, out var coarse, out var coarseNorms);

        // 2. 并行分配全部特征到 K1 粗桶
        var c1Labels = new ushort[n];
        int chunk = (n + threads - 1) / threads;
        Parallel.For(0, threads, t =>
        {
            int start = t * chunk;
            int end = Math.Min(n, start + chunk);
            for (int i = start; i < end; i++)
            {
                uint vn = norms[i];
                int vOff = i * SiftDim;
                uint bestD = uint.MaxValue;
                int bestC = 0;
                for (int c = 0; c < k1; c++)
                {
                    uint d = SquaredDist(vn, coarseNorms[c], desc, vOff, coarse, c * SiftDim);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestC = c;
                    }
                }

                c1Labels[i] = (ushort)bestC;
            }
        });

        var c1Buckets = new List<int>[k1];
        for (int c = 0; c < k1; c++)
        {
            c1Buckets[c] = [];
        }

        for (int i = 0; i < n; i++)
        {
            c1Buckets[c1Labels[i]].Add(i);
        }

        // 3. 每个粗桶内部并行训练 K2 细聚类并分配
        int totalFine = k1 * k2;
        var fine = new byte[totalFine * SiftDim];
        var fineNorms = new uint[totalFine];
        var fineLabels = new ushort[n];

        Parallel.For(0, k1, new ParallelOptions { MaxDegreeOfParallelism = threads }, c1 =>
        {
            var list = c1Buckets[c1];
            if (list.Count == 0)
            {
                return;
            }

            int sn = Math.Min(k2 * 16, list.Count);
            int st = Math.Max(1, list.Count / sn);
            var sm = new byte[sn * SiftDim];
            var smNorms = new uint[sn];
            for (int i = 0; i < sn; i++)
            {
                int gi = list[(i * st) % list.Count];
                Buffer.BlockCopy(desc, gi * SiftDim, sm, i * SiftDim, SiftDim);
                smNorms[i] = norms[gi];
            }

            KMeansSmall(sm, smNorms, sn, k2, 5, out var fc, out var fcn);
            int fBase = c1 * k2;
            Buffer.BlockCopy(fc, 0, fine, fBase * SiftDim, fc.Length);
            Array.Copy(fcn, 0, fineNorms, fBase, fcn.Length);

            for (int li = 0; li < list.Count; li++)
            {
                int gi = list[li];
                uint vn = norms[gi];
                int vOff = gi * SiftDim;
                uint bestD = uint.MaxValue;
                int bestC = 0;
                for (int c2 = 0; c2 < k2; c2++)
                {
                    uint d = SquaredDist(vn, fcn[c2], desc, vOff, fc, c2 * SiftDim);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestC = c2;
                    }
                }

                fineLabels[gi] = (ushort)(fBase + bestC);
            }
        });

        // 4. 按细桶重排为连续数组，桶内按量化方向角升序排列以便二分裁剪
        var offsets = new int[totalFine + 1];
        for (int i = 0; i < n; i++)
        {
            offsets[fineLabels[i] + 1]++;
        }

        for (int c = 0; c < totalFine; c++)
        {
            offsets[c + 1] += offsets[c];
        }

        var cursor = (int[])offsets.Clone();
        var order = new int[n];
        for (int i = 0; i < n; i++)
        {
            int c = fineLabels[i];
            order[cursor[c]++] = i;
        }

        for (int c = 0; c < totalFine; c++)
        {
            int s = offsets[c];
            int len = offsets[c + 1] - s;
            if (len > 1)
            {
                Array.Sort(order, s, len, new AngleIndexComparer(angles));
            }
        }

        var permPts = new Point2f[n];
        var permAng = new byte[n];
        var permDesc = new byte[n * SiftDim];
        var permNorms = new uint[n];
        for (int dst = 0; dst < n; dst++)
        {
            int srcIdx = order[dst];
            permPts[dst] = pts[srcIdx];
            permAng[dst] = angles[srcIdx];
            permNorms[dst] = norms[srcIdx];
            Buffer.BlockCopy(desc, srcIdx * SiftDim, permDesc, dst * SiftDim, SiftDim);
        }

        return new HIvfIndex(k1, k2, coarse, coarseNorms, fine, fineNorms, offsets, permPts, permAng, permDesc, permNorms);
    }

    /// <summary>
    /// 批量执行带正北方向角预过滤的 2-NN 比值检验，返回通过的匹配点对。
    /// </summary>
    public void MatchRatio(
        Point2f[] queryPts,
        byte[] queryAngles,
        byte[] queryU7,
        uint[] queryNorms,
        int nprobe1,
        int nprobe2,
        byte maxAngleDiffU8,
        ulong ratioSqNum,
        ulong ratioSqDen,
        List<Point2d> outSrc,
        List<Point2d> outDst)
    {
        outSrc.Clear();
        outDst.Clear();
        if (_k1 == 0 || _k2 == 0 || queryU7.Length == 0)
        {
            return;
        }

        var c1Buf = new List<(uint Dist, int Idx)>(_k1);
        var c2Buf = new List<(uint Dist, int Idx)>(Math.Min(nprobe1, _k1) * _k2);

        for (int i = 0; i < queryPts.Length; i++)
        {
            var top2 = SearchOne(queryU7, i * SiftDim, queryNorms[i], queryAngles[i], nprobe1, nprobe2, maxAngleDiffU8, c1Buf, c2Buf);
            if (top2.D1 < uint.MaxValue && (ulong)top2.D0 * ratioSqDen < (ulong)top2.D1 * ratioSqNum)
            {
                var qp = queryPts[i];
                var tp = _permPts[top2.Idx0];
                outSrc.Add(new Point2d(qp.X, qp.Y));
                outDst.Add(new Point2d(tp.X, tp.Y));
            }
        }
    }

    /// <summary>
    /// 小型局部块（&lt; 1024 点）直接执行 <c>u7</c> 精确 2-NN 比值检验，避免 k-means 建库开销。
    /// </summary>
    public static void MatchRatioBruteU7(
        Point2f[] trainPts,
        byte[] trainAngles,
        byte[] trainU7,
        uint[] trainNorms,
        Point2f[] queryPts,
        byte[] queryAngles,
        byte[] queryU7,
        uint[] queryNorms,
        byte maxAngleDiffU8,
        ulong ratioSqNum,
        ulong ratioSqDen,
        List<Point2d> outSrc,
        List<Point2d> outDst)
    {
        outSrc.Clear();
        outDst.Clear();
        bool useAngle = maxAngleDiffU8 < 128;

        for (int i = 0; i < queryPts.Length; i++)
        {
            int qOff = i * SiftDim;
            uint qn = queryNorms[i];
            byte qAng = queryAngles[i];
            var top2 = Top2.Empty;

            for (int t = 0; t < trainPts.Length; t++)
            {
                if (useAngle && CircDistU8(qAng, trainAngles[t]) > maxAngleDiffU8)
                {
                    continue;
                }

                uint d = SquaredDist(qn, trainNorms[t], queryU7, qOff, trainU7, t * SiftDim);
                top2.Push(d, t);
            }

            if (top2.D1 < uint.MaxValue && (ulong)top2.D0 * ratioSqDen < (ulong)top2.D1 * ratioSqNum)
            {
                var qp = queryPts[i];
                var tp = trainPts[top2.Idx0];
                outSrc.Add(new Point2d(qp.X, qp.Y));
                outDst.Add(new Point2d(tp.X, tp.Y));
            }
        }
    }

    private Top2 SearchOne(
        byte[] queryU7,
        int qOff,
        uint qn,
        byte qAng,
        int nprobe1,
        int nprobe2,
        byte maxAngleDiffU8,
        List<(uint Dist, int Idx)> c1Buf,
        List<(uint Dist, int Idx)> c2Buf)
    {
        int np1 = Math.Min(nprobe1, _k1);
        c1Buf.Clear();
        for (int c1 = 0; c1 < _k1; c1++)
        {
            uint d = SquaredDist(qn, _coarseNorms[c1], queryU7, qOff, _coarse, c1 * SiftDim);
            c1Buf.Add((d, c1));
        }

        if (np1 < c1Buf.Count)
        {
            c1Buf.Sort(static (a, b) => a.Dist.CompareTo(b.Dist));
        }

        c2Buf.Clear();
        for (int i = 0; i < np1; i++)
        {
            int fBase = c1Buf[i].Idx * _k2;
            for (int c2 = 0; c2 < _k2; c2++)
            {
                int fc = fBase + c2;
                if (_offsets[fc] == _offsets[fc + 1])
                {
                    continue;
                }

                uint d = SquaredDist(qn, _fineNorms[fc], queryU7, qOff, _fine, fc * SiftDim);
                c2Buf.Add((d, fc));
            }
        }

        int np2 = Math.Min(nprobe2, c2Buf.Count);
        if (np2 < c2Buf.Count)
        {
            c2Buf.Sort(static (a, b) => a.Dist.CompareTo(b.Dist));
        }

        bool useAngle = maxAngleDiffU8 < 128;
        byte lo = unchecked((byte)(qAng - maxAngleDiffU8));
        byte hi = unchecked((byte)(qAng + maxAngleDiffU8));
        var top2 = Top2.Empty;

        for (int i = 0; i < np2; i++)
        {
            int fc = c2Buf[i].Idx;
            int s = _offsets[fc];
            int e = _offsets[fc + 1];
            int len = e - s;

            if (!useAngle)
            {
                ScanRangeNoAngle(queryU7, qOff, qn, s, e, ref top2);
            }
            else if (len < 16)
            {
                for (int idx = s; idx < e; idx++)
                {
                    if (CircDistU8(qAng, _permAng[idx]) > maxAngleDiffU8)
                    {
                        continue;
                    }

                    uint d = SquaredDist(qn, _permNorms[idx], queryU7, qOff, _permDesc, idx * SiftDim);
                    top2.Push(d, idx);
                }
            }
            else if (lo <= hi)
            {
                int r0 = LowerBound(_permAng, s, e, lo);
                int r1 = UpperBound(_permAng, r0, e, hi);
                if (r0 < r1)
                {
                    ScanRangeNoAngle(queryU7, qOff, qn, r0, r1, ref top2);
                }
            }
            else
            {
                // 角度环绕区间：[0..hi] 和 [lo..255]
                int rHi = UpperBound(_permAng, s, e, hi);
                if (rHi > s)
                {
                    ScanRangeNoAngle(queryU7, qOff, qn, s, rHi, ref top2);
                }

                int rLo = LowerBound(_permAng, rHi, e, lo);
                if (rLo < e)
                {
                    ScanRangeNoAngle(queryU7, qOff, qn, rLo, e, ref top2);
                }
            }
        }

        return top2;
    }

    private void ScanRangeNoAngle(byte[] queryU7, int qOff, uint qn, int start, int end, ref Top2 top2)
    {
        for (int idx = start; idx < end; idx++)
        {
            uint d = SquaredDist(qn, _permNorms[idx], queryU7, qOff, _permDesc, idx * SiftDim);
            top2.Push(d, idx);
        }
    }

    private static int LowerBound(byte[] arr, int start, int end, byte value)
    {
        int lo = start;
        int hi = end;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (arr[mid] < value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static int UpperBound(byte[] arr, int start, int end, byte value)
    {
        int lo = start;
        int hi = end;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (arr[mid] <= value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static uint SquaredDist(uint normA, uint normB, byte[] a, int aOff, byte[] b, int bOff)
    {
        uint sum = normA + normB;
        uint twoDot = Dot128U32(a, aOff, b, bOff) << 1;
        return sum > twoDot ? sum - twoDot : 0u;
    }

    /// <summary>128 维 u7 点积核：8 路独立累加器减少循环内数据依赖。</summary>
    private static uint Dot128U32(byte[] a, int aOff, byte[] b, int bOff)
    {
        uint acc0 = 0, acc1 = 0, acc2 = 0, acc3 = 0;
        uint acc4 = 0, acc5 = 0, acc6 = 0, acc7 = 0;
        for (int j = 0; j < SiftDim; j += 8)
        {
            int ai = aOff + j;
            int bi = bOff + j;
            acc0 += (uint)a[ai] * b[bi];
            acc1 += (uint)a[ai + 1] * b[bi + 1];
            acc2 += (uint)a[ai + 2] * b[bi + 2];
            acc3 += (uint)a[ai + 3] * b[bi + 3];
            acc4 += (uint)a[ai + 4] * b[bi + 4];
            acc5 += (uint)a[ai + 5] * b[bi + 5];
            acc6 += (uint)a[ai + 6] * b[bi + 6];
            acc7 += (uint)a[ai + 7] * b[bi + 7];
        }

        return ((acc0 + acc1) + (acc2 + acc3)) + ((acc4 + acc5) + (acc6 + acc7));
    }

    private static void KMeansSmall(byte[] samples, uint[] sampleNorms, int sampleCount, int k, int iters, out byte[] cents, out uint[] cnorms)
    {
        cents = new byte[k * SiftDim];
        cnorms = new uint[k];
        if (sampleCount == 0 || k == 0)
        {
            return;
        }

        for (int c = 0; c < k; c++)
        {
            int idx = Math.Min((c * sampleCount) / k, sampleCount - 1);
            Buffer.BlockCopy(samples, idx * SiftDim, cents, c * SiftDim, SiftDim);
            cnorms[c] = sampleNorms[idx];
        }

        var sums = new uint[k * SiftDim];
        var counts = new uint[k];

        for (int iter = 0; iter < iters; iter++)
        {
            Array.Clear(sums);
            Array.Clear(counts);

            for (int si = 0; si < sampleCount; si++)
            {
                uint sn = sampleNorms[si];
                int sOff = si * SiftDim;
                uint bestD = uint.MaxValue;
                int bestC = 0;
                for (int c = 0; c < k; c++)
                {
                    uint d = SquaredDist(sn, cnorms[c], samples, sOff, cents, c * SiftDim);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestC = c;
                    }
                }

                counts[bestC]++;
                int sumOff = bestC * SiftDim;
                for (int j = 0; j < SiftDim; j++)
                {
                    sums[sumOff + j] += samples[sOff + j];
                }
            }

            for (int c = 0; c < k; c++)
            {
                uint cnt = counts[c];
                if (cnt == 0)
                {
                    continue;
                }

                uint ns = 0;
                int off = c * SiftDim;
                uint half = cnt / 2;
                for (int j = 0; j < SiftDim; j++)
                {
                    byte v = (byte)Math.Min((sums[off + j] + half) / cnt, 127u);
                    cents[off + j] = v;
                    ns += (uint)v * v;
                }

                cnorms[c] = ns;
            }
        }
    }

    private static void QuantizeU8RowsInto(byte[] raw, byte[] u7, uint[] norms)
    {
        var lut = U7Lut;
        for (int r = 0; r < norms.Length; r++)
        {
            int off = r * SiftDim;
            uint s = 0;
            for (int j = 0; j < SiftDim; j++)
            {
                byte v = lut[raw[off + j]];
                u7[off + j] = v;
                s += (uint)v * v;
            }

            norms[r] = s;
        }
    }

    private static void QuantizeF32RowsInto(float[] raw, byte[] u7, uint[] norms)
    {
        var lut = U7Lut;
        for (int r = 0; r < norms.Length; r++)
        {
            int off = r * SiftDim;
            uint s = 0;
            for (int j = 0; j < SiftDim; j++)
            {
                int clamped = (int)MathF.Round(Math.Clamp(raw[off + j], 0f, 255f));
                byte v = lut[clamped];
                u7[off + j] = v;
                s += (uint)v * v;
            }

            norms[r] = s;
        }
    }

    private static byte[] CreateU7Lut()
    {
        var lut = new byte[256];
        for (int v = 0; v < 256; v++)
        {
            lut[v] = (byte)MathF.Round(MathF.Sqrt(v / 255f) * 127f);
        }

        return lut;
    }

    private struct Top2
    {
        public uint D0;
        public int Idx0;
        public uint D1;

        public static Top2 Empty => new() { D0 = uint.MaxValue, Idx0 = 0, D1 = uint.MaxValue };

        public void Push(uint dist, int idx)
        {
            if (dist < D0)
            {
                D1 = D0;
                D0 = dist;
                Idx0 = idx;
            }
            else if (dist < D1)
            {
                D1 = dist;
            }
        }
    }

    private sealed class AngleIndexComparer(byte[] angles) : IComparer<int>
    {
        public int Compare(int x, int y) => angles[x].CompareTo(angles[y]);
    }
}
