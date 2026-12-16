using BetterGenshinImpact.Core.Recognition.OpenCv;
using OpenCvSharp;
using System;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

/// <summary>仅用于识别影蚀的遗伤与其左上方的分层锚点。</summary>
internal static class NovokitezhgradMapIcons
{
    /// <summary>命中的目标图标中心及模板匹配分数。单图标回退时，缺失的参照图标分数为空。</summary>
    internal readonly record struct IconHit(double X, double Y, double? DomainScore, double? WaypointScore);

    /// <summary>秘境共用图标，只在目标坐标附近搜索。匹配不唯一或偏移过大时放弃直点。</summary>
    internal static (double X, double Y, double Score)? FindOverviewDomain(
        Mat frame, Mat template, double x, double y, double radius)
    {
        var margin = (int)Math.Ceiling(radius);
        var left = (int)Math.Round(x - template.Width / 2d) - margin;
        var top = (int)Math.Round(y - template.Height / 2d) - margin;
        var bounds = new Rect(left, top, template.Width + 2 * margin, template.Height + 2 * margin).ClampTo(frame);
        using var region = new Mat(frame, bounds);
        var matches = MatchTemplateHelper.FindMatches(region, template, TemplateMatchModes.CCoeffNormed, null, 0.80, 2);
        if (matches.Count != 1)
        {
            return null;
        }

        var match = matches[0];
        var centerX = bounds.X + match.Location.X + template.Width / 2d;
        var centerY = bounds.Y + match.Location.Y + template.Height / 2d;
        return double.Hypot(centerX - x, centerY - y) <= radius ? (centerX, centerY, match.Score) : null;
    }

    /// <summary>优先搜索唯一符合方向和间距的组合。指定单图标半径时，允许参照图标被遮挡。</summary>
    internal static IconHit? FindTarget(Mat frame, Mat domain, Mat waypoint, Point2d predicted,
        Point2d offset, bool targetIsDomain, double radius, double? singleRadius)
    {
        // 根据两点的相对位置，把搜索限制在对应图标附近，避免匹配到同类图标。
        var domainCenter = targetIsDomain ? predicted : predicted + offset;
        var waypointCenter = domainCenter - offset;
        var tolerance = Math.Max(4, radius / 6);
        var margin = (int)Math.Ceiling(radius + tolerance + Math.Max(waypoint.Height, domain.Height));
        var left = Math.Max(0, (int)waypointCenter.X - margin);
        var top = Math.Max(0, (int)waypointCenter.Y - margin);
        var right = Math.Min(frame.Width, (int)domainCenter.X + margin);
        var bottom = Math.Min(frame.Height, (int)domainCenter.Y + margin);
        if (right <= left || bottom <= top)
        {
            return null;
        }

        using var region = new Mat(frame, new Rect(left, top, right - left, bottom - top));
        // 分层徽标覆盖锚点右下角，只比较原模板中部，仍按完整模板换算点击中心。
        var core = new Rect(waypoint.Width / 5, waypoint.Height / 7, waypoint.Width * 3 / 5, waypoint.Height * 20 / 43);
        using var waypointCore = new Mat(waypoint, core);
        var domains = MatchTemplateHelper.FindMatches(region, domain, TemplateMatchModes.CCoeffNormed, null, 0.78, 8);
        var waypoints = MatchTemplateHelper.FindMatches(region, waypointCore, TemplateMatchModes.CCoeffNormed, null, 0.80, 8);
        // 角色停在相邻点时，玩家箭头可能盖住参照图标。只在参照缺失时回退，配对冲突仍拒绝点击。
        var targets = targetIsDomain ? domains : waypoints;
        var references = targetIsDomain ? waypoints : domains;
        if (singleRadius.HasValue && references.Count == 0 && targets.Count == 1 && targets[0].Score >= 0.80)
        {
            var match = targets[0];
            var x = left + match.Location.X + (targetIsDomain ? domain.Width / 2d : waypoint.Width / 2d - core.X);
            var y = top + match.Location.Y + (targetIsDomain ? domain.Height / 2d : waypoint.Height / 2d - core.Y);
            if (double.Hypot(x - predicted.X, y - predicted.Y) <= singleRadius.Value)
            {
                return targetIsDomain ? new IconHit(x, y, match.Score, null) : new IconHit(x, y, null, match.Score);
            }
        }

        IconHit? result = null;
        foreach (var d in domains)
        {
            var dx = left + d.Location.X + domain.Width / 2d;
            var dy = top + d.Location.Y + domain.Height / 2d;
            foreach (var w in waypoints)
            {
                var wx = left + w.Location.X - core.X + waypoint.Width / 2d;
                var wy = top + w.Location.Y - core.Y + waypoint.Height / 2d;
                var x = targetIsDomain ? dx : wx;
                var y = targetIsDomain ? dy : wy;
                if (double.Hypot(x - predicted.X, y - predicted.Y) > radius
                    || double.Hypot(dx - wx - offset.X, dy - wy - offset.Y) > tolerance)
                {
                    continue;
                }

                // 同一范围出现第二组可行解时不自动选择。
                if (result != null)
                {
                    return null;
                }

                result = new IconHit(x, y, d.Score, w.Score);
            }
        }

        return result;
    }
}
