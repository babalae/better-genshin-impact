using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;

/// <summary>
/// 基于 256×256 稀疏 LZ4 瓦片压缩的单通道灰度底图存储（移植自 Rust 版 <c>sparse_tile.rs</c>）。
/// 对全为填充字节的空白瓦片不占用内存，对非空瓦片进行标准 LZ4 块压缩并存入连续字节池。
/// </summary>
public sealed class SparseTileGrayMap
{
    /// <summary>瓦片边长（像素）。</summary>
    public const int TileSize = 256;

    /// <summary>默认 LRU 缓存瓦片数量（16 × 64 KiB ≈ 1 MiB）。</summary>
    public const int DefaultTileCacheCapacity = 16;

    private const int Lz4MinMatch = 4;
    private const int Lz4MfLimit = 12;
    private const int Lz4LastLiterals = 5;
    private const int Lz4MaxOffset = 65535;
    private const int Lz4HashLog = 12;
    private const int Lz4HashSize = 1 << Lz4HashLog;

    private readonly int _tilesX;
    private readonly int _tilesY;
    private readonly byte[] _arena;
    private readonly TileEntry[] _tiles;

    /// <summary>图像宽度（像素）。</summary>
    public int Width { get; }

    /// <summary>图像高度（像素）。</summary>
    public int Height { get; }

    /// <summary>空白瓦片的填充字节值。</summary>
    public byte FillByte { get; }

    /// <summary>压缩后字节池大小。</summary>
    public int CompressedBytes => _arena.Length;

    /// <summary>未压缩原始图像字节数。</summary>
    public long UncompressedBytes => (long)Width * Height;

    /// <summary>非空瓦片数量。</summary>
    public int NonEmptyTileCount { get; }

    /// <summary>总瓦片数量。</summary>
    public int TotalTileCount => _tiles.Length;

    private SparseTileGrayMap(int width, int height, byte fillByte, int tilesX, int tilesY, byte[] arena, TileEntry[] tiles, int nonEmptyCount)
    {
        Width = width;
        Height = height;
        FillByte = fillByte;
        _tilesX = tilesX;
        _tilesY = tilesY;
        _arena = arena;
        _tiles = tiles;
        NonEmptyTileCount = nonEmptyCount;
    }

    /// <summary>
    /// 将 <c>CV_8UC1</c> 灰度图按 256×256 分块并压缩为稀疏瓦片地图。
    /// </summary>
    /// <param name="gray">非空单通道 8 位灰度图。</param>
    /// <param name="fillByte">空白瓦片填充值（通常为 0）。</param>
    public static SparseTileGrayMap FromGrayMat(Mat gray, byte fillByte = 0)
    {
        if (gray.Empty() || gray.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException("SparseTileGrayMap 输入必须为非空 CV_8UC1", nameof(gray));
        }

        int width = gray.Cols;
        int height = gray.Rows;
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException("SparseTileGrayMap 尺寸无效", nameof(gray));
        }

        int tilesX = (width + TileSize - 1) / TileSize;
        int tilesY = (height + TileSize - 1) / TileSize;
        var tiles = new TileEntry[tilesX * tilesY];
        var arena = new List<byte>();
        var rawBuf = new byte[TileSize * TileSize];
        var hashTable = new int[Lz4HashSize];
        var rowBuf = new byte[TileSize];
        int nonEmptyCount = 0;

        for (int ty = 0; ty < tilesY; ty++)
        {
            int y0 = ty * TileSize;
            int th = Math.Min(height - y0, TileSize);

            for (int tx = 0; tx < tilesX; tx++)
            {
                int x0 = tx * TileSize;
                int tw = Math.Min(width - x0, TileSize);
                int rawLen = tw * th;
                bool allFill = true;

                // 逐行拷入瓦片缓冲，同时判定是否为全填充空白瓦片
                for (int dy = 0; dy < th; dy++)
                {
                    IntPtr rowPtr = gray.Ptr(y0 + dy) + x0;
                    Marshal.Copy(rowPtr, rowBuf, 0, tw);
                    if (allFill)
                    {
                        for (int dx = 0; dx < tw; dx++)
                        {
                            if (rowBuf[dx] != fillByte)
                            {
                                allFill = false;
                                break;
                            }
                        }
                    }

                    Buffer.BlockCopy(rowBuf, 0, rawBuf, dy * tw, tw);
                }

                int tileIdx = ty * tilesX + tx;
                if (allFill)
                {
                    tiles[tileIdx] = TileEntry.Empty;
                }
                else
                {
                    int start = arena.Count;
                    Lz4CompressBlockInto(rawBuf.AsSpan(0, rawLen), arena, hashTable);
                    tiles[tileIdx] = new TileEntry(start, arena.Count - start, rawLen);
                    nonEmptyCount++;
                }
            }
        }

        return new SparseTileGrayMap(width, height, fillByte, tilesX, tilesY, arena.ToArray(), tiles, nonEmptyCount);
    }

    /// <summary>
    /// 从稀疏瓦片地图重建指定 ROI 到单通道连续 <c>CV_8UC1</c> 目标矩阵。
    /// 调用方须保证同一 <paramref name="cache"/> 实例不会被并发访问。
    /// </summary>
    /// <param name="layerKey">图层缓存键（避免不同图层瓦片索引冲突）。</param>
    /// <param name="roi">待提取区域，必须在地图尺寸范围内。</param>
    /// <param name="dst">输出矩阵，尺寸或类型不匹配时将自动重建。</param>
    /// <param name="cache">解压瓦片 LRU 缓存。</param>
    public void ExtractRoiInto(object layerKey, Rect roi, Mat dst, TileCache cache)
    {
        if (roi.X < 0 || roi.Y < 0 || roi.Width <= 0 || roi.Height <= 0 ||
            roi.X + roi.Width > Width || roi.Y + roi.Height > Height)
        {
            throw new ArgumentOutOfRangeException(nameof(roi),
                $"SparseTileGrayMap ROI ({roi.X},{roi.Y},{roi.Width}x{roi.Height}) 超出范围 ({Width}x{Height})");
        }

        if (dst.Rows != roi.Height || dst.Cols != roi.Width || dst.Type() != MatType.CV_8UC1 || !dst.IsContinuous())
        {
            dst.Create(roi.Height, roi.Width, MatType.CV_8UC1);
        }

        dst.SetTo(Scalar.All(FillByte));

        int roiW = roi.Width;
        int tx0 = roi.X / TileSize;
        int tx1 = (roi.X + roi.Width - 1) / TileSize;
        int ty0 = roi.Y / TileSize;
        int ty1 = (roi.Y + roi.Height - 1) / TileSize;

        for (int ty = ty0; ty <= ty1; ty++)
        {
            int tileY0 = ty * TileSize;
            int th = Math.Min(Height - tileY0, TileSize);
            int iy0 = Math.Max(roi.Y, tileY0);
            int iy1 = Math.Min(roi.Y + roi.Height, tileY0 + th);

            for (int tx = tx0; tx <= tx1; tx++)
            {
                int tileIdx = ty * _tilesX + tx;
                TileEntry entry = _tiles[tileIdx];
                if (entry.IsEmpty)
                {
                    continue;
                }

                int tileX0 = tx * TileSize;
                int tw = Math.Min(Width - tileX0, TileSize);
                int ix0 = Math.Max(roi.X, tileX0);
                int ix1 = Math.Min(roi.X + roi.Width, tileX0 + tw);
                int copyW = ix1 - ix0;

                byte[] tileData = cache.GetOrDecompress(layerKey, tileIdx, _arena, entry.Offset, entry.Length, entry.RawLength);
                int sx = ix0 - tileX0;
                int dx = ix0 - roi.X;

                for (int y = iy0; y < iy1; y++)
                {
                    int sy = y - tileY0;
                    int dy = y - roi.Y;
                    int srcOffset = sy * tw + sx;
                    IntPtr dstPtr = dst.Data + dy * roiW + dx;
                    Marshal.Copy(tileData, srcOffset, dstPtr, copyW);
                }
            }
        }
    }

    /// <summary>
    /// 标准 LZ4 块压缩（无外部依赖、零 unsafe）。
    /// </summary>
    /// <param name="input">原始字节序列。</param>
    public static byte[] Lz4CompressBlock(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
        {
            return [];
        }

        var dst = new List<byte>(input.Length / 2 + 16);
        var hashTable = new int[Lz4HashSize];
        Lz4CompressBlockInto(input, dst, hashTable);
        return dst.ToArray();
    }

    /// <summary>
    /// 标准 LZ4 块解压（无外部依赖、零 unsafe）。
    /// </summary>
    /// <param name="src">压缩字节数组。</param>
    /// <param name="srcOffset">压缩数据起始偏移。</param>
    /// <param name="srcLength">压缩数据长度。</param>
    /// <param name="expectedLength">预期解压后的字节长度。</param>
    public static byte[] Lz4DecompressBlock(byte[] src, int srcOffset, int srcLength, int expectedLength)
    {
        if (expectedLength == 0)
        {
            if (srcLength == 0)
            {
                return [];
            }

            throw new InvalidOperationException($"LZ4 期望空输出，但输入有 {srcLength} 字节");
        }

        var dst = new byte[expectedLength];
        int ip = srcOffset;
        int srcEnd = srcOffset + srcLength;
        int op = 0;

        while (ip < srcEnd)
        {
            byte token = src[ip++];

            int litLen = token >> 4;
            if (litLen == 15)
            {
                while (true)
                {
                    if (ip >= srcEnd)
                    {
                        throw new InvalidOperationException("LZ4 字面量长度截断");
                    }

                    byte add = src[ip++];
                    litLen = checked(litLen + add);
                    if (add != 255)
                    {
                        break;
                    }
                }
            }

            if (litLen > srcEnd - ip)
            {
                throw new InvalidOperationException("LZ4 字面量数据截断");
            }

            if (litLen > expectedLength - op)
            {
                throw new InvalidOperationException("LZ4 字面量超出预期输出长度");
            }

            Buffer.BlockCopy(src, ip, dst, op, litLen);
            ip += litLen;
            op += litLen;

            if (ip == srcEnd)
            {
                break;
            }

            if (ip + 2 > srcEnd)
            {
                throw new InvalidOperationException("LZ4 匹配偏移截断");
            }

            int offset = src[ip] | (src[ip + 1] << 8);
            ip += 2;
            if (offset == 0 || offset > op)
            {
                throw new InvalidOperationException($"LZ4 非法匹配偏移: {offset} (op={op})");
            }

            int matchLen = (token & 0x0f) + Lz4MinMatch;
            if ((token & 0x0f) == 15)
            {
                while (true)
                {
                    if (ip >= srcEnd)
                    {
                        throw new InvalidOperationException("LZ4 匹配长度截断");
                    }

                    byte add = src[ip++];
                    matchLen = checked(matchLen + add);
                    if (add != 255)
                    {
                        break;
                    }
                }
            }

            if (matchLen > expectedLength - op)
            {
                throw new InvalidOperationException("LZ4 匹配超出预期输出长度");
            }

            // 支持重叠拷贝（如 RLE 模式 offset < matchLen），逐字节按序复制
            int matchPos = op - offset;
            for (int i = 0; i < matchLen; i++)
            {
                dst[op++] = dst[matchPos + i];
            }
        }

        if (op != expectedLength)
        {
            throw new InvalidOperationException($"LZ4 解压长度不匹配: 期望 {expectedLength}, 实际 {op}");
        }

        return dst;
    }

    private static void Lz4CompressBlockInto(ReadOnlySpan<byte> input, List<byte> dst, int[] hashTable)
    {
        if (input.IsEmpty)
        {
            return;
        }

        if (input.Length < Lz4MfLimit)
        {
            EmitLiterals(dst, input);
            return;
        }

        Array.Clear(hashTable);
        int limit = input.Length - Lz4MfLimit;
        int matchLimit = input.Length - Lz4LastLiterals;

        int anchor = 0;
        int ip = 0;
        uint stepAcc = 1u << 6;

        while (ip <= limit)
        {
            uint cur = ReadU32Le(input, ip);
            int h = Lz4Hash(cur);
            int prevPlus1 = hashTable[h];
            hashTable[h] = ip + 1;

            if (prevPlus1 == 0)
            {
                ip += (int)(stepAcc >> 6);
                stepAcc++;
                continue;
            }

            int matchPos = prevPlus1 - 1;
            int offset = ip - matchPos;
            if (offset == 0 || offset > Lz4MaxOffset || ReadU32Le(input, matchPos) != cur)
            {
                ip += (int)(stepAcc >> 6);
                stepAcc++;
                continue;
            }

            int matchLen = Lz4MinMatch;
            while (ip + matchLen < matchLimit && input[matchPos + matchLen] == input[ip + matchLen])
            {
                matchLen++;
            }

            int litLen = ip - anchor;
            int mlCode = matchLen - Lz4MinMatch;
            byte token = (byte)((Math.Min(litLen, 15) << 4) | Math.Min(mlCode, 15));
            dst.Add(token);
            if (litLen >= 15)
            {
                WriteLz4Len(dst, litLen - 15);
            }

            for (int i = anchor; i < ip; i++)
            {
                dst.Add(input[i]);
            }

            dst.Add((byte)(offset & 0xFF));
            dst.Add((byte)((offset >> 8) & 0xFF));
            if (mlCode >= 15)
            {
                WriteLz4Len(dst, mlCode - 15);
            }

            ip += matchLen;
            anchor = ip;
            stepAcc = 1u << 6;

            if (ip <= limit)
            {
                int prevIdx = Math.Max(0, ip - 2);
                hashTable[Lz4Hash(ReadU32Le(input, prevIdx))] = prevIdx + 1;
            }
        }

        EmitLiterals(dst, input.Slice(anchor));
    }

    private static uint ReadU32Le(ReadOnlySpan<byte> src, int pos)
    {
        return (uint)(src[pos] | (src[pos + 1] << 8) | (src[pos + 2] << 16) | (src[pos + 3] << 24));
    }

    private static int Lz4Hash(uint val)
    {
        return (int)(unchecked(val * 2654435761u) >> (32 - Lz4HashLog));
    }

    private static void WriteLz4Len(List<byte> dst, int len)
    {
        while (len >= 255)
        {
            dst.Add(255);
            len -= 255;
        }

        dst.Add((byte)len);
    }

    private static void EmitLiterals(List<byte> dst, ReadOnlySpan<byte> literals)
    {
        int litLen = literals.Length;
        dst.Add((byte)(Math.Min(litLen, 15) << 4));
        if (litLen >= 15)
        {
            WriteLz4Len(dst, litLen - 15);
        }

        for (int i = 0; i < litLen; i++)
        {
            dst.Add(literals[i]);
        }
    }

    private readonly record struct TileEntry(int Offset, int Length, int RawLength)
    {
        public static readonly TileEntry Empty = new(0, 0, 0);
        public bool IsEmpty => Length == 0;
    }

    /// <summary>
    /// 已解压 256×256 灰度瓦片的 LRU 缓存。非线程安全，调用方需自行加锁或按线程隔离。
    /// </summary>
    public sealed class TileCache
    {
        private readonly LinkedList<CacheItem> _entries = [];
        private readonly int _capacity;

        /// <summary>创建指定容量的瓦片缓存。</summary>
        public TileCache(int capacity = DefaultTileCacheCapacity)
        {
            _capacity = Math.Max(1, capacity);
        }

        /// <summary>当前缓存的瓦片数量。</summary>
        public int Count => _entries.Count;

        /// <summary>清空缓存。</summary>
        public void Clear() => _entries.Clear();

        internal byte[] GetOrDecompress(object layerKey, int tileIdx, byte[] arena, int offset, int length, int rawLength)
        {
            var node = _entries.First;
            while (node != null)
            {
                if (ReferenceEquals(node.Value.LayerKey, layerKey) && node.Value.TileIdx == tileIdx)
                {
                    if (node != _entries.First)
                    {
                        _entries.Remove(node);
                        _entries.AddFirst(node);
                    }

                    return node.Value.Data;
                }

                node = node.Next;
            }

            var raw = Lz4DecompressBlock(arena, offset, length, rawLength);
            _entries.AddFirst(new CacheItem(layerKey, tileIdx, raw));
            if (_entries.Count > _capacity)
            {
                _entries.RemoveLast();
            }

            return raw;
        }

        private readonly record struct CacheItem(object LayerKey, int TileIdx, byte[] Data);
    }
}
