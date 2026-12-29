using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace BetterGI.Plugin.GeminiTeleport;

public readonly record struct OffScreenIndicator1080(
    double X, double Y, bool IsHorizontalRail, int GoldPx, double HalfSpanAlongRail1080);

public sealed record DynamicBigMapOcclusions(
    ImmutableArray<OffScreenIndicator1080> Indicators, bool HasJoinWorldBanner)
{
    public static DynamicBigMapOcclusions Empty { get; } = new([], false);
}

public static class BigMapDynamicOcclusionDetector
{
    public const int RailLeft1080 = 142;
    public const int RailRight1080 = 1776;
    public const int RailTop1080 = 121;
    public const int RailBottom1080 = 956;
    public const double ClickIndicatorRadius1080 = 66.0;
    public const double DragIndicatorRadius1080 = 76.0;
    public static readonly TeleportClickSafeZone.DangerRect JoinWorldBannerRect = new(670, 15, 585, 120);

    private static readonly ImmutableArray<(int X, int Y)> DarkRingSamples = CreateDarkRingSamples();

    public static DynamicBigMapOcclusions DetectAll(Mat? srcMat)
        => DetectFrame(srcMat) ?? DynamicBigMapOcclusions.Empty;

    // 运行时区分已检查且无遮挡（Empty）与无法检查（null）。
    internal static DynamicBigMapOcclusions? DetectFrame(Mat? srcMat)
    {
        if (srcMat is not { IsDisposed: false } || srcMat.Empty()
            || !TeleportClickSafeZone.IsStandard16By9(srcMat.Width, srcMat.Height))
        {
            return null;
        }

        var mat = srcMat;
        var type = mat.Type();
        double scaleX = mat.Width / TeleportClickSafeZone.ScreenWidth1080;
        double scaleY = mat.Height / TeleportClickSafeZone.ScreenHeight1080;
        if (type == MatType.CV_8UC3)
        {
            var pixels = mat.GetGenericIndexer<Vec3b>();
            return DetectPixels((y, x) => pixels[y, x], mat.AsSpan<byte>(), mat.Width, 3, scaleX, scaleY);
        }

        if (type != MatType.CV_8UC4)
        {
            return null;
        }

        var bgra = mat.GetGenericIndexer<Vec4b>();
        return DetectPixels((y, x) =>
        {
            var pixel = bgra[y, x];
            return new Vec3b(pixel.Item0, pixel.Item1, pixel.Item2);
        }, mat.AsSpan<byte>(), mat.Width, 4, scaleX, scaleY);
    }

    public static bool NeedsDynamicCheck1080(double x1080, double y1080, double marginPx = 8.0)
        => NeedsIndicatorCheck1080(x1080, y1080, ClickIndicatorRadius1080 + Math.Max(0, marginPx))
            || IsInBanner1080(x1080, y1080, marginPx);

    private static bool NeedsIndicatorCheck1080(double x, double y, double radius)
        => Math.Abs(x - RailLeft1080) <= radius || Math.Abs(x - RailRight1080) <= radius
            || Math.Abs(y - RailTop1080) <= radius || Math.Abs(y - RailBottom1080) <= radius;

    private static bool IsInBanner1080(double x, double y, double margin)
    {
        var rect = JoinWorldBannerRect;
        return x >= rect.X0 - margin && x <= rect.X0 + rect.W + margin
            && y >= rect.Y0 - margin && y <= rect.Y0 + rect.H + margin;
    }

    public static bool IsPointOccluded1080(
        double x1080, double y1080, DynamicBigMapOcclusions? occlusions,
        double indicatorRadius1080 = ClickIndicatorRadius1080, double bannerMargin1080 = 8.0)
    {
        if (occlusions is null)
        {
            return false;
        }

        if (occlusions.HasJoinWorldBanner && IsInBanner1080(x1080, y1080, bannerMargin1080))
        {
            return true;
        }

        if (occlusions.Indicators.IsDefaultOrEmpty || !NeedsIndicatorCheck1080(x1080, y1080, indicatorRadius1080))
        {
            return false;
        }

        foreach (var indicator in occlusions.Indicators)
        {
            double dx = x1080 - indicator.X;
            double dy = y1080 - indicator.Y;
            double across = (indicator.IsHorizontalRail ? dy : dx) / indicatorRadius1080;
            double along = (indicator.IsHorizontalRail ? dx : dy)
                / (indicatorRadius1080 + indicator.HalfSpanAlongRail1080);
            if (across * across + along * along <= 1.0)
            {
                return true;
            }
        }

        return false;
    }

    public static OffScreenIndicator1080? PredictOwnPlayerIndicator1080(
        Point2f playerWorldPos, Point2f mapCenterWorld, double mapScaleFactor, double zoomLevel, string? mapName)
    {
        if (!double.IsFinite(mapScaleFactor) || mapScaleFactor <= 0 || !double.IsFinite(zoomLevel) || zoomLevel <= 0)
        {
            return null;
        }

        var (x, y) = TeleportClickSafeZone.PredictScreenPoint1080(
            playerWorldPos.X, playerWorldPos.Y, mapCenterWorld.X, mapCenterWorld.Y, mapScaleFactor, zoomLevel, mapName);
        double dx = x - 960;
        double dy = y - 540;
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || (Math.Abs(dx) <= 830 && Math.Abs(dy) <= 430))
        {
            return null;
        }

        double tx = (dx < 0 ? 960 - RailLeft1080 : RailRight1080 - 960) / Math.Abs(dx);
        double ty = (dy < 0 ? 540 - RailTop1080 : RailBottom1080 - 540) / Math.Abs(dy);
        double t = Math.Min(tx, ty);
        return new OffScreenIndicator1080(960 + t * dx, 540 + t * dy, ty <= tx, 0, 0);
    }

    private static DynamicBigMapOcclusions DetectPixels(
        Func<int, int, Vec3b> readPixel, ReadOnlySpan<byte> pixels, int width, int channels, double scaleX, double scaleY)
    {
        var indicators = new List<OffScreenIndicator1080>();
        int rowBytes = width * channels;
        ScanRail(pixels, true, RailTop1080, 58, 116, 78, 1840);
        ScanRail(pixels, true, RailBottom1080, 960, 1018, 78, 1840);
        ScanRail(pixels, false, RailLeft1080, 78, 136, 58, 1018);
        ScanRail(pixels, false, RailRight1080, 1782, 1840, 58, 1018);

        int warmCount = 0;
        int sampleCount = 0;
        for (int y = 28; y <= 108; y += 4)
        {
            int srcY = (int)(y * scaleY);
            for (int x = 780; x <= 1210; x += 4)
            {
                var (b, g, r) = readPixel(srcY, (int)(x * scaleX));
                if ((r > 225 && g > 218 && b > 195 && r >= b && r - b <= 35)
                    || (r > 228 && g > 185 && b > 70 && b < 145))
                {
                    warmCount++;
                }

                sampleCount++;
            }
        }

        bool hasBanner = warmCount * 100 >= sampleCount * 45;
        return indicators.Count == 0 && !hasBanner
            ? DynamicBigMapOcclusions.Empty
            : new DynamicBigMapOcclusions([.. indicators], hasBanner);

        void ScanRail(ReadOnlySpan<byte> contiguousPixels, bool horizontal, int rail,
            int acrossStart, int acrossEnd, int alongStart, int alongEnd)
        {
            Span<GoldBucket> buckets = stackalloc GoldBucket[alongEnd / 10 + 1];
            buckets.Clear();
            int xStart = horizontal ? alongStart : acrossStart;
            int xEnd = horizontal ? alongEnd : acrossEnd;
            int yStart = horizontal ? acrossStart : alongStart;
            int yEnd = horizontal ? acrossEnd : alongEnd;

            for (int y = yStart; y <= yEnd; y += 2)
            {
                int srcY = (int)(y * scaleY);
                // 连续帧的热扫描直接读行字节，带步幅的 ROI 回退到 OpenCV 索引器。
                var row = contiguousPixels.IsEmpty ? default : contiguousPixels.Slice(srcY * rowBytes, rowBytes);
                for (int x = xStart; x <= xEnd; x += 2)
                {
                    int srcX = (int)(x * scaleX);
                    int index = srcX * channels;
                    var (b, g, r) = row.IsEmpty ? readPixel(srcY, srcX) : new Vec3b(row[index], row[index + 1], row[index + 2]);
                    if (r > 210 && g > 180 && b < 110 && r - b > 130 && r - g is >= 10 and <= 55)
                    {
                        int along = horizontal ? x : y;
                        buckets[along / 10].Add(along);
                    }
                }
            }

            int lastBucket = -3;
            GoldBucket cluster = default;
            for (int i = alongStart / 10; i < buckets.Length; i++)
            {
                var bucket = buckets[i];
                if (bucket.Count == 0)
                {
                    continue;
                }

                if (i - lastBucket > 3)
                {
                    VerifyCluster(cluster, horizontal, rail);
                    cluster = default;
                }

                cluster.Merge(bucket);
                lastBucket = i;
            }

            VerifyCluster(cluster, horizontal, rail);
        }

        void VerifyCluster(GoldBucket cluster, bool horizontal, int rail)
        {
            if (cluster.Count < 14)
            {
                return;
            }

            double seed = (double)cluster.Sum / cluster.Count;
            int min = horizontal ? RailLeft1080 : RailTop1080;
            int max = horizontal ? RailRight1080 : RailBottom1080;
            double bestCoord = seed;
            double bestScore = double.NegativeInfinity;
            double previousCoord = double.NegativeInfinity;
            for (int offset = -42; offset <= 42; offset += 6)
            {
                double coord = Math.Clamp(seed + offset, min, max);
                if (coord == previousCoord)
                {
                    continue;
                }

                previousCoord = coord;
                double cx = horizontal ? coord : rail;
                double cy = horizontal ? rail : coord;
                int darkCount = 0;
                foreach (var (dx, dy) in DarkRingSamples)
                {
                    var (b, g, r) = readPixel((int)((cy + dy) * scaleY), (int)((cx + dx) * scaleX));
                    if (r < 95 && g < 105 && b < 115)
                    {
                        darkCount++;
                    }
                }

                double darkPct = darkCount * 100.0 / DarkRingSamples.Length;
                double score = darkPct - Math.Abs(coord - seed) * 0.25;
                if (darkPct >= 58 && score > bestScore)
                {
                    bestScore = score;
                    bestCoord = coord;
                }
            }

            if (double.IsNegativeInfinity(bestScore))
            {
                return;
            }

            double halfSpan = Math.Max(cluster.Count >= 55 ? 16.0 : 0.0, (cluster.Max - cluster.Min - 20) / 2.0);
            var hit = new OffScreenIndicator1080(horizontal ? bestCoord : rail, horizontal ? rail : bestCoord,
                horizontal, cluster.Count, halfSpan);
            for (int i = 0; i < indicators.Count; i++)
            {
                var existing = indicators[i];
                double dx = existing.X - hit.X;
                double dy = existing.Y - hit.Y;
                if (existing.IsHorizontalRail != hit.IsHorizontalRail && dx * dx + dy * dy <= 65 * 65)
                {
                    indicators[i] = (existing.GoldPx >= hit.GoldPx ? existing : hit) with
                    {
                        HalfSpanAlongRail1080 = Math.Max(existing.HalfSpanAlongRail1080, hit.HalfSpanAlongRail1080),
                    };
                    return;
                }
            }

            indicators.Add(hit);
        }
    }

    private static ImmutableArray<(int X, int Y)> CreateDarkRingSamples()
    {
        var samples = ImmutableArray.CreateBuilder<(int X, int Y)>();
        for (int y = -36; y <= 36; y += 4)
        {
            for (int x = -36; x <= 36; x += 4)
            {
                if (x * x + y * y is >= 22 * 22 and <= 36 * 36)
                {
                    samples.Add((x, y));
                }
            }
        }

        return samples.ToImmutable();
    }

    private struct GoldBucket
    {
        public int Count;
        public int Sum;
        public int Min;
        public int Max;

        public void Add(int coord)
        {
            if (Count == 0)
            {
                Min = coord;
                Max = coord;
            }
            else
            {
                Min = Math.Min(Min, coord);
                Max = Math.Max(Max, coord);
            }

            Count++;
            Sum += coord;
        }

        public void Merge(GoldBucket bucket)
        {
            if (Count == 0)
            {
                Min = bucket.Min;
            }

            Count += bucket.Count;
            Sum += bucket.Sum;
            Max = bucket.Max;
        }
    }
}
