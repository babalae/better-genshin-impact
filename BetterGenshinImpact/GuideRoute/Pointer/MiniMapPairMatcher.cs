using System;
using System.Linq;
using OpenCvSharp;
using OpenCvSharp.Features2D;
using Vector = System.Windows.Vector;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 两张小地图直接匹配，求出一方相对另一方的位移，不需要地图数据。规则和适用距离见 Docs/design/guide-pointer.md 6.2 节。
/// 两张图的比例必须相同，一方在城区、另一方在野外时匹配不上
/// </summary>
public sealed class MiniMapPairMatcher : IDisposable
{
    /// <summary>小地图边长（像素），与 1080P 游戏中的大小一致</summary>
    public const int Size = 212;

    /// <summary>只使用离圆心多远以外的特征，去掉中间的玩家箭头</summary>
    private const int InnerRadius = 20;

    /// <summary>只使用离圆心多远以内的特征，去掉所有小地图都相同的圆边</summary>
    private const int OuterRadius = 85;

    /// <summary>位移接近 0 时使用更小的范围。视频作者常在圆边加文字，会被当作“位移为 0”的匹配</summary>
    private const int FixedOuterRadius = 75;

    /// <summary>多少像素以内算位移为 0</summary>
    private const double FixedShift = 2.5;

    /// <summary>两个位移相差多少像素以内算相同</summary>
    private const float ShiftTolerance = 3;

    /// <summary>最少内点数</summary>
    private const int MinInliers = 8;

    /// <summary>最近邻与次近邻的距离比，与地图匹配一致</summary>
    private const float MatchRatio = 0.75f;

    /// <summary>特征提取</summary>
    private readonly SIFT _sift = SIFT.Create();

    /// <summary>特征匹配</summary>
    private readonly BFMatcher _matcher = new(NormTypes.L2);

    /// <summary>参与匹配的圆环</summary>
    private readonly Mat _mask = CreateMask();

    /// <summary>
    /// 求视频人物相对玩家的位移（小地图像素，y 轴向下），匹配不上时返回 null
    /// </summary>
    /// <param name="player">玩家的小地图，灰度图</param>
    /// <param name="video">视频的小地图，灰度图</param>
    public Vector? Match(Mat player, Mat video)
    {
        using var playerDescriptors = new Mat();
        using var videoDescriptors = new Mat();
        _sift.DetectAndCompute(player, _mask, out var playerPoints, playerDescriptors);
        _sift.DetectAndCompute(video, _mask, out var videoPoints, videoDescriptors);
        if (playerPoints.Length < MinInliers || videoPoints.Length < MinInliers)
        {
            return null;
        }

        // 同一处地形在两张图中的坐标差，就是视频人物相对玩家的位移
        var shifts = _matcher.KnnMatch(videoDescriptors, playerDescriptors, 2)
            .Where(match => match.Length == 2 && match[0].Distance < MatchRatio * match[1].Distance)
            .Select(match => (From: videoPoints[match[0].QueryIdx].Pt, To: playerPoints[match[0].TrainIdx].Pt))
            .Where(pair => !IsFixed(pair.From, pair.To))
            .Select(pair => pair.To - pair.From)
            .ToList();

        // 两张图方向和比例都相同，只差一个位移：取支持最多的位移
        var best = shifts
            .Select(shift => shifts.Where(other => Math.Abs(other.X - shift.X) <= ShiftTolerance
                                                   && Math.Abs(other.Y - shift.Y) <= ShiftTolerance).ToList())
            .MaxBy(inliers => inliers.Count);
        return best?.Count >= MinInliers
            ? new Vector(best.Average(shift => shift.X), best.Average(shift => shift.Y))
            : null;
    }

    /// <summary>
    /// 是否为界面上固定不动的内容：位置没有变化，且靠近圆边
    /// </summary>
    private static bool IsFixed(Point2f from, Point2f to) =>
        from.DistanceTo(to) <= FixedShift && Math.Max(GetRadius(from), GetRadius(to)) >= FixedOuterRadius;

    /// <summary>
    /// 离小地图圆心的距离
    /// </summary>
    private static double GetRadius(Point2f point) => point.DistanceTo(new Point2f(Size / 2f, Size / 2f));

    /// <summary>
    /// 去掉中心箭头和圆边后的圆环
    /// </summary>
    private static Mat CreateMask()
    {
        var mask = new Mat(Size, Size, MatType.CV_8UC1, Scalar.Black);
        var center = new Point(Size / 2, Size / 2);
        Cv2.Circle(mask, center, OuterRadius, Scalar.White, -1);
        Cv2.Circle(mask, center, InnerRadius, Scalar.Black, -1);
        return mask;
    }

    /// <summary>
    /// 释放特征提取和匹配器
    /// </summary>
    public void Dispose()
    {
        _sift.Dispose();
        _matcher.Dispose();
        _mask.Dispose();
    }
}
