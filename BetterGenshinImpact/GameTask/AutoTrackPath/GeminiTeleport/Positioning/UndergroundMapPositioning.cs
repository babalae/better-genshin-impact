using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGI.Plugin.GeminiTeleport;

internal static class UndergroundMapPositioning
{
    internal const double BrightenGain = 3.04;

    internal static string? EvaluateUndergroundPreGate(Mat? bgrFrame)
    {
        if (bgrFrame is not { IsDisposed: false } || bgrFrame.Empty()
            || (bgrFrame.Type() != MatType.CV_8UC3 && bgrFrame.Type() != MatType.CV_8UC4))
        {
            return "invalid_frame";
        }

        const int width = 240, height = 135;
        using var small = new Mat();
        Cv2.Resize(bgrFrame, small, new Size(width, height), interpolation: InterpolationFlags.Linear);
        int channels = small.Channels();
        var pixels = small.AsSpan<byte>();
        int total = 0, red = 0, darkEdges = 0, center = 0, centerFog = 0;
        for (int y = 1; y < height; y++)
        {
            int sy = y * 8 + 4;
            var row = pixels.Slice(y * width * channels, width * channels);
            var above = pixels.Slice((y - 1) * width * channels, width * channels);
            for (int x = 1; x < width; x++)
            {
                int sx = x * 8 + 4;
                // 缩略图上的固定控件掩码以 1920×1080 坐标表示。
                if ((sx < 390 && sy < 265) || (sx >= 950 && sy < 85)
                    || (sx < 88 && sy is >= 410 and < 666) || (sx >= 1690 && sy is >= 320 and < 822)
                    || (sx >= 1620 && sy >= 934) || (sx < 109 && sy >= 998)
                    || (sx is >= 690 and < 1160 && sy is >= 1000 and < 1070))
                {
                    continue;
                }

                int i = x * channels;
                int b = row[i], g = row[i + 1], r = row[i + 2];
                int gray = Gray(b, g, r);
                int edge = Math.Max(
                    Math.Abs(gray - Gray(row[i - channels], row[i - channels + 1], row[i - channels + 2])),
                    Math.Abs(gray - Gray(above[i], above[i + 1], above[i + 2])));
                bool isRed = r >= 52 && r - b >= 26 && r - g >= 22 && r * 100 >= 137 * b && r * 100 >= 137 * g;
                total++;
                if (isRed)
                {
                    red++;
                }
                else if (gray is >= 13 and <= 88 && edge >= 9)
                {
                    darkEdges++;
                }

                if (sx is >= 480 and < 1440 && sy is >= 270 and < 810)
                {
                    center++;
                    if (gray >= 46 && b >= r - 7 && g >= r - 7 && edge <= 7
                        && Math.Max(b, Math.Max(g, r)) - Math.Min(b, Math.Min(g, r)) < 48)
                    {
                        centerFog++;
                    }
                }
            }
        }

        if (red * 100 >= total * 30)
        {
            return "red_fog";
        }

        return centerFog * 2 >= center && darkEdges * 1000 < total * 35 ? "center_fog" : null;
    }

    private static int Gray(int b, int g, int r) => (29 * b + 150 * g + 77 * r + 128) >> 8;

    private static (int X, int Y) Location(Point2f pt) => ((int)Math.Round(pt.X * 2), (int)Math.Round(pt.Y * 2));

    private readonly record struct Vote(Point2f Query, Point2f Train, Point2d Center);

    private readonly record struct Fit(Point2d Center, double Scale, double XScale, double YScale);

    internal readonly record struct Match(Point2d Center, double Scale, int Votes, double ScaleErrorPct, string? Rejection)
    {
        internal static Match Rejected(string reason) => new(default, 0, 0, double.NaN, reason);
    }

    internal static Match SolveTranslation(
        DMatch[] matches, KeyPoint[] query, KeyPoint[] train, Size querySize, double scale, bool isOpeningFrame = false)
    {
        if (!(scale > 0) || !double.IsFinite(scale) || querySize.Width <= 0 || querySize.Height <= 0)
        {
            return Match.Rejected("invalid_geometry");
        }

        const int minVotes = 10;
        const double radius = 5;
        double initialRadius = isOpeningFrame ? 8 : radius;
        double minScaleError = isOpeningFrame ? -5 : -2;
        var queryCenter = new Point2d(querySize.Width / 2d, querySize.Height / 2d);
        var votes = new List<Vote>(matches.Length);
        var pairs = new HashSet<((int, int) Query, (int, int) Train)>();
        foreach (var match in matches)
        {
            if ((uint)match.QueryIdx >= (uint)query.Length || (uint)match.TrainIdx >= (uint)train.Length)
            {
                continue;
            }

            var q = query[match.QueryIdx].Pt;
            var t = train[match.TrainIdx].Pt;
            if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(t.X) || !float.IsFinite(t.Y))
            {
                continue;
            }

            var projected = ProjectCenter(q.X, q.Y, t.X, t.Y, queryCenter, scale);
            if (double.IsFinite(projected.X) && double.IsFinite(projected.Y) && pairs.Add((Location(q), Location(t))))
            {
                votes.Add(new(q, t, projected));
            }
        }

        if (votes.Count < minVotes)
        {
            return new(default, 0, votes.Count, double.NaN, "votes");
        }

        var counts = new int[votes.Count];
        int best = 0;
        for (int i = 0; i < votes.Count; i++)
        {
            for (int j = i; j < votes.Count; j++)
            {
                if (Near(votes[i].Center, votes[j].Center, initialRadius))
                {
                    counts[i]++;
                    if (i != j)
                    {
                        counts[j]++;
                    }
                }
            }

            if (counts[i] > counts[best])
            {
                best = i;
            }
        }

        var center = votes[best].Center;
        var group = votes.Where(v => Near(v.Center, center, initialRadius)).ToArray();
        for (int i = 0; i < 2; i++)
        {
            center = MedianCenter(group);
            group = votes.Where(v => Near(v.Center, center, initialRadius)).ToArray();
            if (group.Length == 0)
            {
                return Match.Rejected("unstable_cluster");
            }
        }

        var independent = IndependentVotes(group, center);
        if (independent.Count < minVotes)
        {
            return new(default, 0, independent.Count, double.NaN, "votes");
        }

        if (!TryFit(independent, queryCenter, out var fit))
        {
            return new(default, 0, independent.Count, double.NaN, "scale");
        }

        double scaleError = 100 * (fit.Scale / scale - 1);
        if (!(scaleError >= minScaleError && scaleError <= 2))
        {
            return new(default, 0, independent.Count, scaleError, "scale");
        }

        group = votes.Select(v => Reproject(v, queryCenter, fit.Scale))
            .Where(v => DistanceSquared(v.Center, fit.Center) <= radius * radius).ToArray();
        independent = IndependentVotes(group, fit.Center);
        int count = independent.Count;
        if (count < minVotes)
        {
            return new(default, 0, count, scaleError, "votes");
        }

        double spanX = (double)independent.Max(v => v.Query.X) - independent.Min(v => v.Query.X);
        double spanY = (double)independent.Max(v => v.Query.Y) - independent.Min(v => v.Query.Y);
        if (spanX < 0.18 * querySize.Width || spanY < 0.18 * querySize.Height)
        {
            return new(default, 0, count, scaleError, "coverage");
        }

        if (!TryFit(independent, queryCenter, out fit))
        {
            return new(default, 0, count, double.NaN, "scale");
        }

        scaleError = 100 * (fit.Scale / scale - 1);
        if (!(scaleError >= minScaleError && scaleError <= 2))
        {
            return new(default, 0, count, scaleError, "scale");
        }

        if (!(Math.Abs(fit.XScale / fit.Scale - 1) <= 0.035 && Math.Abs(fit.YScale / fit.Scale - 1) <= 0.035))
        {
            return new(default, 0, count, scaleError, "axis_scale");
        }

        double residual = Quantile(independent.Select(v =>
            Math.Sqrt(DistanceSquared(Reproject(v, queryCenter, fit.Scale).Center, fit.Center))).ToArray(), 0.9);
        if (!(residual <= 3.5))
        {
            return new(default, 0, count, scaleError, "residual");
        }

        var projectedVotes = votes.Select(v => Reproject(v, queryCenter, fit.Scale)).ToArray();
        // 竞争簇沿用 5 px 窗口，开图粗收半径只用于初次拟合。
        if (projectedVotes.Any(v => !Near(v.Center, fit.Center, 2 * radius)
            && projectedVotes.Count(other => Near(v.Center, other.Center, radius)) >= count * 0.67))
        {
            return new(default, 0, count, scaleError, "competing_cluster");
        }

        return new(fit.Center, fit.Scale, count, scaleError, null);
    }

    private static List<Vote> IndependentVotes(Vote[] group, Point2d center)
    {
        var usedQueries = new HashSet<(int, int)>();
        var usedTrains = new HashSet<(int, int)>();
        var independent = new List<Vote>(group.Length);
        foreach (var vote in group.OrderBy(v => DistanceSquared(v.Center, center)))
        {
            var q = Location(vote.Query);
            var t = Location(vote.Train);
            if (usedQueries.Contains(q) || usedTrains.Contains(t))
            {
                continue;
            }

            usedQueries.Add(q);
            usedTrains.Add(t);
            independent.Add(vote);
        }

        return independent;
    }

    private static bool TryFit(List<Vote> independent, Point2d queryCenter, out Fit fit)
    {
        double qx = independent.Average(v => (double)v.Query.X), qy = independent.Average(v => (double)v.Query.Y);
        double tx = independent.Average(v => (double)v.Train.X), ty = independent.Average(v => (double)v.Train.Y);
        double xx = 0, yy = 0, xy = 0, yx = 0;
        foreach (var vote in independent)
        {
            double x = vote.Query.X - qx, y = vote.Query.Y - qy;
            xx += x * x;
            yy += y * y;
            xy += x * (vote.Train.X - tx);
            yx += y * (vote.Train.Y - ty);
        }

        double fittedScale = (xy + yx) / (xx + yy);
        if (!(xx > 0 && yy > 0 && fittedScale > 0 && double.IsFinite(fittedScale)))
        {
            fit = default;
            return false;
        }

        var center = ProjectCenter(qx, qy, tx, ty, queryCenter, fittedScale);
        fit = new(center, fittedScale, xy / xx, yx / yy);
        return double.IsFinite(center.X) && double.IsFinite(center.Y);
    }

    private static Point2d ProjectCenter(double qx, double qy, double tx, double ty, Point2d queryCenter, double scale)
        => new(tx - scale * (qx - queryCenter.X), ty - scale * (qy - queryCenter.Y));

    private static Vote Reproject(Vote vote, Point2d queryCenter, double scale)
        => vote with { Center = ProjectCenter(vote.Query.X, vote.Query.Y, vote.Train.X, vote.Train.Y, queryCenter, scale) };

    private static Point2d MedianCenter(IEnumerable<Vote> votes) => new(
        Quantile(votes.Select(v => v.Center.X).ToArray(), 0.5),
        Quantile(votes.Select(v => v.Center.Y).ToArray(), 0.5));

    private static double Quantile(double[] values, double q)
    {
        Array.Sort(values);
        double index = (values.Length - 1) * q;
        int lower = (int)index;
        return values[lower] + (values[(int)Math.Ceiling(index)] - values[lower]) * (index - lower);
    }

    private static bool Near(Point2d a, Point2d b, double radius)
        => Math.Abs(a.X - b.X) <= radius && Math.Abs(a.Y - b.Y) <= radius;

    private static double DistanceSquared(Point2d a, Point2d b)
        => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
}
