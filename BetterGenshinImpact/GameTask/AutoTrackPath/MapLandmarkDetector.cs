using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using static BetterGenshinImpact.GameTask.AutoTrackPath.LandmarkKind;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

// 参与大地图定位的图标类型。
internal enum LandmarkKind { Waypoint, Statue }

// 单个地标的类型和中心坐标，X、Y 的单位为原截图像素。
internal readonly record struct MapLandmark(LandmarkKind Kind, double X, double Y);

// 通过灰度模板识别大地图上的传送锚点和七天神像。
internal static class MapLandmarkDetector
{
    // 将较小的截图放大到模板基准宽度，识别后还原到原截图坐标系。
    public static List<MapLandmark> Detect(Mat gray)
    {
        var hits = new List<MapLandmark>();
        double scale = Math.Min(gray.Width / 1920d, 1);
        using var resized = new Mat();
        if (scale != 1)
            Cv2.Resize(gray, resized, new Size(1920, (int)Math.Round(gray.Height / scale)));
        var image = scale == 1 ? gray : resized;

        // 匹配范围止于图标中心上方，避开右下角的层级标识。偏移从裁片左上角量起，保留亚像素精度至拟合结束。
        Search("AutoTrackPath", "MapStatueCore", Statue, .91, new Rect(0, 0, 23, 26), centerX: 11, centerY: 26);
        Search("QuickTeleport", "StatueOfTheSeven", Statue, .88, new Rect(0, 0, 18, 22), centerX: 11.5, centerY: 22);
        Search("AutoTrackPath", "MapWaypointCore", Waypoint, .77, new Rect(2, 3, 21, 15), centerX: 10, centerY: 15.15);
        return hits;

        // 按模板裁片的校准偏移换算中心，并合并相邻的同类命中。
        void Search(string folder, string name, LandmarkKind kind, double threshold, Rect upper, double centerX, double centerY)
        {
            using var source = GameTaskManager.LoadAssetImage(folder, name + ".png", 1920, 1080, ImreadModes.Grayscale);
            using var template = new Mat(source, upper);
            using var scores = new Mat();
            Cv2.MatchTemplate(image, template, scores, TemplateMatchModes.CCoeffNormed);
            // 每个阈值连通域只取最高点，保留同类的多个目标。
            using var peaks = new Mat();
            Cv2.InRange(scores, new Scalar(threshold), new Scalar(1.001), peaks);
            Cv2.FindContours(peaks, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var contour in contours)
            {
                var bounds = Cv2.BoundingRect(contour);
                using var local = new Mat(scores, bounds);
                Cv2.MinMaxLoc(local, out _, out _, out _, out var peak);
                double px = (bounds.X + peak.X + centerX) * scale;
                double py = (bounds.Y + peak.Y + centerY) * scale;
                if (hits.Any(t => t.Kind == kind && Math.Abs(t.X - px) < 10 * scale && Math.Abs(t.Y - py) < 10 * scale))
                    continue;
                hits.Add(new MapLandmark(kind, px, py));
            }
        }
    }
}
