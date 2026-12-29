using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Model.Area;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BetterGI.Plugin.GeminiTeleport;

internal enum BottomRightAreaKind
{
    Unknown,
    MatchedKnownArea,
    OtherNonStandardArea,
}

internal sealed record BottomRightAreaResult(
    BottomRightAreaKind Kind,
    string? RawText = null,
    string? AreaName = null,
    string? MapName = null,
    string? Country = null,
    Point2f? PriorCenter = null,
    double PriorRadius = 0,
    double ElapsedMs = 0,
    string? OcrPath = null,
    string? MatchMode = null)
{
    internal static BottomRightAreaResult Unknown { get; } = new(BottomRightAreaKind.Unknown);
}

internal static class BigMapBottomRightAreaReader
{
    internal sealed record AreaEntry(string AreaName, string MapName, string? Country, Point2f? PriorCenter, double PriorRadius);

    internal sealed class AreaIndex(IReadOnlyDictionary<string, AreaEntry> byName)
    {
        internal IReadOnlyDictionary<string, AreaEntry> ByName { get; } = byName;

        internal IReadOnlyDictionary<string, AreaEntry[]> ByNormalizedName { get; } = byName.Values
            .GroupBy(entry => NormalizeText(entry.AreaName), StringComparer.Ordinal)
            .Where(group => group.Key.Length > 0)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
    }

    private static readonly Lazy<AreaIndex> Index = new(() => BuildIndex(MapLazyAssets.Get().ScenesDic));
    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(value =>
    {
        double c = value / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }).ToArray();
    private static readonly (double L, double A, double B) Cream = RgbToLab(236, 229, 218);
    private static readonly (double L, double A, double B) White = RgbToLab(255, 255, 255);
    private static readonly string[] GenericUiWords = ["探索度", "传送", "大地图", "设置"];

    internal static AreaIndex BuildIndex(IReadOnlyDictionary<string, GiWorldScene> scenes)
    {
        var pointsByArea = new Dictionary<string, List<(string MapName, GiTpPosition Point)>>(StringComparer.Ordinal);
        foreach (var (mapName, scene) in scenes)
        {
            foreach (var point in scene.Points)
            {
                if (point.Areas is not { Length: > 0 }
                    || string.IsNullOrWhiteSpace(point.Level1Area)
                    || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
                {
                    continue;
                }

                if (!pointsByArea.TryGetValue(point.Level1Area, out var points))
                {
                    pointsByArea.Add(point.Level1Area, points = []);
                }

                points.Add((mapName, point));
            }
        }

        var entries = new Dictionary<string, AreaEntry>(StringComparer.Ordinal);
        foreach (var (name, points) in pointsByArea)
        {
            double minX = points.Min(p => p.Point.X);
            double maxX = points.Max(p => p.Point.X);
            double minY = points.Min(p => p.Point.Y);
            double maxY = points.Max(p => p.Point.Y);
            var priorCenter = new Point2f((float)((minX + maxX) * 0.5), (float)((minY + maxY) * 0.5));
            double halfSpan = Math.Max(maxX - minX, maxY - minY) * 0.5;
            double priorRadius = Math.Clamp(halfSpan * 1.35 + 350.0, 600.0, 2000.0);
            string? country = points.Select(p => p.Point.Country).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
            entries.Add(name, new AreaEntry(name, points[0].MapName, country, priorCenter, priorRadius));
        }

        entries.TryAdd("提瓦特", new AreaEntry("提瓦特", MapTypes.Teyvat.ToString(), null, null, 0));
        entries.TryAdd("霜月", new AreaEntry("霜月", MapTypes.MoonCanon.ToString(), null, null, 0));
        return new AreaIndex(entries);
    }

    internal static bool IsSimplifiedChinese(CultureInfo? cultureInfo)
    {
        string? name = cultureInfo?.Name;
        return string.Equals(name, "zh-Hans", StringComparison.OrdinalIgnoreCase)
            || name?.StartsWith("zh-Hans-", StringComparison.OrdinalIgnoreCase) == true
            || string.Equals(name, "zh-CN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "zh-SG", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "zh", StringComparison.OrdinalIgnoreCase);
    }

    internal static BottomRightAreaResult TryRead(ImageRegion ra, CultureInfo? cultureInfo, ILogger logger)
    {
        if (!IsSimplifiedChinese(cultureInfo))
        {
            return BottomRightAreaResult.Unknown with { OcrPath = "SkipCulture", MatchMode = "Skip" };
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var inverted = Preprocess(ra.SrcMat, ra.Width, ra.Height);
            if (inverted is null)
            {
                return BottomRightAreaResult.Unknown with
                {
                    ElapsedMs = sw.Elapsed.TotalMilliseconds,
                    OcrPath = "EmptyCrop",
                    MatchMode = "Empty",
                };
            }

            var ocr = OcrFactory.Paddle;
            string ocrPath = "RecOnly";
            string? rawText = ocr.OcrWithoutDetector(inverted);
            if (string.IsNullOrWhiteSpace(rawText))
            {
                ocrPath = "DetFallback";
                rawText = ocr.OcrResult(inverted).Text;
            }

            return ResolveText(rawText, Index.Value) with
            {
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                OcrPath = ocrPath,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NormalEndException)
        {
            logger.LogDebug(ex, "[GeminiLocate] 大地图右下角地区识别失败");
            return BottomRightAreaResult.Unknown with
            {
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                OcrPath = "Error",
                MatchMode = "Error",
            };
        }
    }

    internal static Rect GetAreaRoi(int width, int height)
    {
        double scaleX = width / 1920.0;
        double scaleY = height / 1080.0;
        int left = Math.Clamp((int)Math.Round(1446 * scaleX), 0, width);
        int right = Math.Clamp((int)Math.Round((1446 + 349) * scaleX), left, width);
        int top = Math.Clamp((int)Math.Round(989 * scaleY), 0, height);
        int bottom = Math.Clamp((int)Math.Round((989 + 27) * scaleY), top, height);
        return new Rect(left, top, right - left, bottom - top);
    }

    // The caller owns the returned OCR input.
    internal static Mat? Preprocess(Mat frame, int width, int height)
    {
        Rect roi = GetAreaRoi(width, height) & new Rect(0, 0, frame.Cols, frame.Rows);
        if (roi.Width < 16 || roi.Height < 8)
        {
            return null;
        }

        using var crop = new Mat(frame, roi);
        using var converted = new Mat();
        Mat bgr = crop;
        switch (crop.Channels())
        {
            case 4:
                Cv2.CvtColor(crop, converted, ColorConversionCodes.BGRA2BGR);
                bgr = converted;
                break;
            case 1:
                Cv2.CvtColor(crop, converted, ColorConversionCodes.GRAY2BGR);
                bgr = converted;
                break;
            case 3:
                break;
            default:
                return null;
        }

        using var gray = new Mat(roi.Height, roi.Width, MatType.CV_8UC3, Scalar.All(0));
        var columns = new byte[roi.Width];
        for (int y = 0; y < roi.Height; y++)
        {
            for (int x = 0; x < roi.Width; x++)
            {
                var pixel = bgr.At<Vec3b>(y, x);
                byte r = pixel.Item2, g = pixel.Item1, b = pixel.Item0;
                if (Math.Max(r, Math.Max(g, b)) < 166)
                {
                    continue;
                }

                var lab = RgbToLab(r, g, b);
                double distance = Math.Min(Distance(lab, Cream), Distance(lab, White));
                byte ink = (byte)Math.Round(Math.Max(0.0, 1.0 - distance / 80.0) * 255.0);
                if (ink > 160 && columns[x] < byte.MaxValue)
                {
                    columns[x]++;
                }

                gray.Set(y, x, new Vec3b(ink, ink, ink));
            }
        }

        if (ProjectText(columns) is not { } bounds)
        {
            return null;
        }

        using var text = new Mat(gray, new Rect(bounds.Left, 0, bounds.Right - bounds.Left, roi.Height));
        return PadAndInvert(text);
    }

    // The caller owns the returned OCR input.
    internal static Mat? PreprocessOptionRowText(Mat frame, Rect rowRect)
    {
        Rect roi = rowRect & new Rect(0, 0, frame.Cols, frame.Rows);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return null;
        }

        using var crop = new Mat(frame, roi);
        using var converted = new Mat();
        if (GetOptionBgr(crop, converted) is not { } bgr)
        {
            return null;
        }

        using var ink = new Mat(roi.Height, roi.Width, MatType.CV_8UC3);
        var columns = new byte[roi.Width];
        WriteOptionInk(bgr, ink, minBrightness: 166, maxDistance: 80.0, columns);
        if (ProjectTextLeftToRight(columns) is not { } bounds)
        {
            return null;
        }

        using var text = new Mat(ink, new Rect(bounds.Left, 0, bounds.Right - bounds.Left, roi.Height));
        return PadAndInvert(text);
    }

    private static Mat PadAndInvert(Mat text)
    {
        var padded = new Mat();
        try
        {
            Cv2.CopyMakeBorder(text, padded, 4, 4, 4, 4, BorderTypes.Isolated, Scalar.All(0));
            Cv2.BitwiseNot(padded, padded);
            return padded;
        }
        catch
        {
            padded.Dispose();
            throw;
        }
    }

    // Keep the crop geometry so OCR boxes can be translated back to the capture.
    internal static Mat? PreprocessOptionColumnForOcr(Mat frame, Rect colRect)
    {
        Rect roi = colRect & new Rect(0, 0, frame.Cols, frame.Rows);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return null;
        }

        using var crop = new Mat(frame, roi);
        using var converted = new Mat();
        if (GetOptionBgr(crop, converted) is not { } bgr)
        {
            return null;
        }

        using var ink = new Mat(roi.Height, roi.Width, MatType.CV_8UC3);
        if (!WriteOptionInk(bgr, ink, minBrightness: 175, maxDistance: 50.0))
        {
            return null;
        }

        var inverted = new Mat();
        try
        {
            Cv2.BitwiseNot(ink, inverted);
            return inverted;
        }
        catch
        {
            inverted.Dispose();
            throw;
        }
    }

    internal static bool HasOptionRowVisualSignature(Mat frame, Rect iconRect, bool isHdrCapture)
    {
        double scale = Math.Max(0.5, frame.Width / 1920.0);
        int padding = (int)Math.Round(4 * scale);
        Rect strip = new Rect(
            iconRect.Right + padding,
            iconRect.Y - padding,
            (int)Math.Round(240 * scale),
            iconRect.Height + (int)Math.Round(8 * scale)) & new Rect(0, 0, frame.Cols, frame.Rows);
        if (strip.Width < 24 || strip.Height < 10)
        {
            return false;
        }

        using var crop = new Mat(frame, strip);
        using var converted = new Mat();
        if (GetOptionBgr(crop, converted) is not { } bgr)
        {
            return false;
        }

        var pixels = bgr.GetGenericIndexer<Vec3b>();
        var columns = new int[strip.Width];
        int textStartWidth = Math.Min(strip.Width, (int)Math.Round(96 * scale));
        int darkBgPixels = 0;
        int leftDarkBgPixels = 0;
        int inkPixels = 0;
        int leftInkPixels = 0;
        for (int y = 0; y < strip.Height; y++)
        {
            for (int x = 0; x < strip.Width; x++)
            {
                var pixel = pixels[y, x];
                int brightness = Math.Max(pixel.Item2, Math.Max(pixel.Item1, pixel.Item0));
                if (brightness <= 135)
                {
                    darkBgPixels++;
                    if (x < textStartWidth)
                    {
                        leftDarkBgPixels++;
                    }
                }
                else if (isHdrCapture)
                {
                    int minChannel = Math.Min(pixel.Item2, Math.Min(pixel.Item1, pixel.Item0));
                    if (brightness >= 155 && brightness - minChannel <= 65)
                    {
                        inkPixels++;
                        if (x < textStartWidth)
                        {
                            leftInkPixels++;
                        }
                        columns[x]++;
                    }
                }
                else if (brightness >= 166 && GetOptionInk(pixel, 75.0) > 160)
                {
                    inkPixels++;
                    if (x < textStartWidth)
                    {
                        leftInkPixels++;
                    }
                    columns[x]++;
                }
            }
        }

        double darkBgRatio = (double)darkBgPixels / (strip.Width * strip.Height);
        double leftDarkBgRatio = textStartWidth > 0 ? (double)leftDarkBgPixels / (textStartWidth * strip.Height) : 0.0;
        int inkColumns = columns.Count(n => n >= 2);
        int leftInkColumns = 0;
        for (int x = 0; x < textStartWidth; x++)
        {
            if (columns[x] >= 2)
            {
                leftInkColumns++;
            }
        }

        return isHdrCapture
            ? darkBgRatio >= 0.30
              && leftDarkBgRatio >= 0.30
              && inkPixels >= (int)Math.Round(160.0 * scale * scale)
              && inkColumns >= (int)Math.Round(18.0 * scale)
              && leftInkPixels >= (int)Math.Round(120.0 * scale * scale)
              && leftInkColumns >= (int)Math.Round(14.0 * scale)
            : darkBgRatio >= 0.40
              && leftDarkBgRatio >= 0.40
              && inkPixels >= (int)Math.Round(220.0 * scale * scale)
              && inkColumns >= (int)Math.Round(22.0 * scale)
              && leftInkPixels >= (int)Math.Round(160.0 * scale * scale)
              && leftInkColumns >= (int)Math.Round(16.0 * scale);
    }

    private static Mat? GetOptionBgr(Mat crop, Mat converted)
    {
        if (crop.Depth() != MatType.CV_8U)
        {
            return null;
        }

        switch (crop.Channels())
        {
            case 3:
                return crop;
            case 4:
                Cv2.CvtColor(crop, converted, ColorConversionCodes.BGRA2BGR);
                return converted;
            case 1:
                Cv2.CvtColor(crop, converted, ColorConversionCodes.GRAY2BGR);
                return converted;
            default:
                return null;
        }
    }

    private static bool WriteOptionInk(Mat bgr, Mat output, int minBrightness, double maxDistance, byte[]? columns = null)
    {
        var pixels = bgr.GetGenericIndexer<Vec3b>();
        var inkPixels = output.GetGenericIndexer<Vec3b>();
        int height = bgr.Rows;
        int width = bgr.Cols;
        bool hasInk = false;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var pixel = pixels[y, x];
                byte ink = Math.Max(pixel.Item2, Math.Max(pixel.Item1, pixel.Item0)) >= minBrightness
                    ? GetOptionInk(pixel, maxDistance)
                    : (byte)0;
                inkPixels[y, x] = new Vec3b(ink, ink, ink);
                if (ink > 160)
                {
                    hasInk = true;
                    if (columns is not null && columns[x] < byte.MaxValue)
                    {
                        columns[x]++;
                    }
                }
            }
        }

        return hasInk;
    }

    private static byte GetOptionInk(Vec3b pixel, double maxDistance)
    {
        var lab = RgbToLab(pixel.Item2, pixel.Item1, pixel.Item0);
        double distance = Math.Min(Distance(lab, Cream), Distance(lab, White));
        return (byte)Math.Round(Math.Max(0.0, 1.0 - distance / maxDistance) * 255.0);
    }

    private static (int Left, int Right)? ProjectTextLeftToRight(byte[] columns)
    {
        int width = columns.Length;
        int left = Array.FindIndex(columns, n => n >= 2);
        if (left < 0)
        {
            return null;
        }

        int maxGap = Math.Max(36, (int)Math.Round(48.0 * width / 280.0));
        int textMargin = Math.Max(4, (int)Math.Round(8.0 * width / 280.0));
        int right = left;
        for (int x = left + 1; x < width; x++)
        {
            if (columns[x] >= 2)
            {
                right = x;
            }
            else if (x - right > maxGap)
            {
                break;
            }
        }

        return (Math.Max(0, left - textMargin), Math.Min(width, right + 1 + textMargin));
    }

    internal static (int Left, int Right)? ProjectText(byte[] columns)
    {
        int width = columns.Length;
        int maxGap = Math.Max(15, (int)Math.Round(30.0 * width / 349.0));
        int textMargin = Math.Max(4, (int)Math.Round(8.0 * width / 349.0));
        int? left = null, right = null;
        for (int x = width - 1; x >= 0; x--)
        {
            if (columns[x] >= 2)
            {
                left = x;
                right ??= x;
            }
            else if (left.HasValue && left.Value - x > maxGap)
            {
                break;
            }
        }

        return left is int l && right is int r
            ? (Math.Max(0, l - textMargin), Math.Min(width, r + 1 + textMargin))
            : null;
    }

    internal static BottomRightAreaResult ResolveText(string? rawText, AreaIndex index)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return BottomRightAreaResult.Unknown with { RawText = rawText, MatchMode = "Empty" };
        }

        string trimmed = rawText.Trim();
        if (index.ByName.TryGetValue(trimmed, out var entry))
        {
            return Matched(entry, "Exact");
        }

        string normalized = NormalizeText(trimmed);
        if (index.ByNormalizedName.TryGetValue(normalized, out var exact) && exact.Length == 1)
        {
            return Matched(exact[0], "Normalized");
        }

        // 清琼岛与提瓦特的清籁岛相差一字，已知尘歌壶洞天与奇域名称应优先于模糊匹配。
        bool isKnownNonStandardRealm = normalized is "旋流屿" or "清琼岛" or "罗浮洞" or "翠黛峰" or "绘绮庭" or "妙香林" or "千星奇域";
        if (normalized.Length >= 3 && !isKnownNonStandardRealm)
        {
            int minDistance = 2;
            AreaEntry? best = null;
            foreach (var (key, entries) in index.ByNormalizedName)
            {
                // Only distances 0 and 1 can qualify.
                int distance = EditDistanceUpToOne(normalized, key);
                if (distance < minDistance)
                {
                    minDistance = distance;
                    best = entries.Length == 1 ? entries[0] : null;
                }
                else if (distance == minDistance)
                {
                    best = null;
                }
            }

            if (best is not null)
            {
                return Matched(best, "Fuzzy");
            }
        }

        return normalized.Length is >= 2 and <= 16
               && normalized.All(c => c is >= '\u4E00' and <= '\u9FFF')
               && !GenericUiWords.Any(word => normalized.Contains(word, StringComparison.Ordinal))
            ? new BottomRightAreaResult(
                BottomRightAreaKind.OtherNonStandardArea,
                rawText,
                normalized,
                MatchMode: isKnownNonStandardRealm ? "KnownRealm" : "NonStandardCn")
            : BottomRightAreaResult.Unknown with { RawText = rawText, MatchMode = "Miss" };

        BottomRightAreaResult Matched(AreaEntry match, string matchMode) =>
            new(BottomRightAreaKind.MatchedKnownArea, rawText, match.AreaName, match.MapName,
                match.Country, match.PriorCenter, match.PriorRadius, MatchMode: matchMode);
    }

    internal static string NormalizeText(string text)
    {
        const string punctuation = "·・•.-—_'’\",，。:：/\\";
        var normalized = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormKC))
        {
            if (!char.IsWhiteSpace(c) && !punctuation.Contains(c))
            {
                normalized.Append(c);
            }
        }

        return normalized.ToString();
    }

    // Return 2 for any Levenshtein distance greater than 1.
    private static int EditDistanceUpToOne(string first, string second)
    {
        if (first.Length > second.Length)
        {
            (first, second) = (second, first);
        }

        int lengthDifference = second.Length - first.Length;
        if (lengthDifference > 1)
        {
            return 2;
        }

        int i = 0;
        while (i < first.Length && first[i] == second[i])
        {
            i++;
        }

        if (i == first.Length)
        {
            return lengthDifference;
        }

        return first.AsSpan(i + 1 - lengthDifference).SequenceEqual(second.AsSpan(i + 1)) ? 1 : 2;
    }

    private static (double L, double A, double B) RgbToLab(byte red, byte green, byte blue)
    {
        double r = Linear[red], g = Linear[green], b = Linear[blue];
        double x = LabAxis((0.4124564 * r + 0.3575761 * g + 0.1804375 * b) / 0.95047);
        double y = LabAxis(0.2126729 * r + 0.7151522 * g + 0.0721750 * b);
        double z = LabAxis((0.0193339 * r + 0.1191920 * g + 0.9503041 * b) / 1.08883);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
    }

    private static double LabAxis(double value)
    {
        const double delta = 6.0 / 29.0;
        return value > delta * delta * delta ? Math.Cbrt(value) : value / (3 * delta * delta) + 4.0 / 29.0;
    }

    private static double Distance((double L, double A, double B) first, (double L, double A, double B) second)
    {
        double l = first.L - second.L, a = first.A - second.A, b = first.B - second.B;
        return Math.Sqrt(l * l + a * a + b * b);
    }
}
