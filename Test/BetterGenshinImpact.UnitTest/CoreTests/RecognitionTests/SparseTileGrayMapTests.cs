using System.Runtime.InteropServices;
using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests;

/// <summary>稀疏 LZ4 灰度瓦片地图单元测试。</summary>
public sealed class SparseTileGrayMapTests
{
    [Fact]
    public void Lz4Roundtrip_AllPatterns_AreBitExact()
    {
        static byte[] Roundtrip(byte[] data)
        {
            var compressed = SparseTileGrayMap.Lz4CompressBlock(data);
            var decompressed = SparseTileGrayMap.Lz4DecompressBlock(compressed, 0, compressed.Length, data.Length);
            Assert.Equal(data, decompressed);
            return compressed;
        }

        // 空输入和短输入
        Assert.Empty(Roundtrip([]));
        Roundtrip("abc"u8.ToArray());
        Roundtrip("hello world"u8.ToArray());

        // 全同数据应高比压缩
        var uniform = new byte[65536];
        Array.Fill(uniform, (byte)42);
        var cu = Roundtrip(uniform);
        Assert.True(cu.Length < uniform.Length / 20, $"uniform compress ratio too low: {cu.Length}/{uniform.Length}");

        // 周期数据
        var patterned = new byte[65536];
        for (int i = 0; i < patterned.Length; i++)
        {
            patterned[i] = (byte)((i % 13) * 19);
        }

        var cp = Roundtrip(patterned);
        Assert.True(cp.Length < patterned.Length / 5, $"patterned compress ratio too low: {cp.Length}/{patterned.Length}");

        // 伪随机数据
        var random = new byte[65536];
        ulong x = 0x1234_5678_9abc_def0UL;
        for (int i = 0; i < random.Length; i++)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            random[i] = (byte)x;
        }

        Roundtrip(random);
    }

    [Fact]
    public void ExtractRoiInto_CrossTileAndBoundaryRois_AreBitExact()
    {
        const int w = 700;
        const int h = 600;
        using var mat = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        var buf = new byte[w * h];

        // 跨 (0,0)(1,0)(0,1)(1,1) 四块瓦片的非空区域
        for (int y = 200; y < 320; y++)
        {
            for (int x = 180; x < 340; x++)
            {
                buf[y * w + x] = (byte)((x * 7 + y * 13) & 0xFF);
            }
        }

        // 右下边界非整瓦片区域
        for (int y = 580; y < 600; y++)
        {
            for (int x = 680; x < 700; x++)
            {
                buf[y * w + x] = (byte)((x ^ y) | 1);
            }
        }

        Marshal.Copy(buf, 0, mat.Data, buf.Length);

        var sparse = SparseTileGrayMap.FromGrayMat(mat, 0);
        Assert.True(sparse.NonEmptyTileCount < sparse.TotalTileCount);
        Assert.True(sparse.CompressedBytes * 5 < sparse.UncompressedBytes,
            $"expected >5x compression on sparse map: {sparse.CompressedBytes} vs {sparse.UncompressedBytes}");

        var cache = new SparseTileGrayMap.TileCache(4);
        using var dst = new Mat();
        Rect[] rois =
        [
            new(220, 220, 100, 80),
            new(100, 100, 300, 300),
            new(450, 50, 120, 120),
            new(512, 480, 188, 120),
            new(0, 0, w, h)
        ];

        foreach (var roi in rois)
        {
            sparse.ExtractRoiInto(sparse, roi, dst, cache);
            using var expected = new Mat(mat, roi).Clone();
            Assert.Equal(expected.Rows, dst.Rows);
            Assert.Equal(expected.Cols, dst.Cols);
            var actualBytes = new byte[roi.Width * roi.Height];
            var expectedBytes = new byte[roi.Width * roi.Height];
            Marshal.Copy(dst.Data, actualBytes, 0, actualBytes.Length);
            Marshal.Copy(expected.Data, expectedBytes, 0, expectedBytes.Length);
            Assert.Equal(expectedBytes, actualBytes);
        }
    }
}
