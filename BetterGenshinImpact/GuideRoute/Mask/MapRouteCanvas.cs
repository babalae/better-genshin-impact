using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GuideRoute.Routes;

namespace BetterGenshinImpact.GuideRoute.Mask;

/// <summary>
/// 路线图层，大、小地图遮罩共用。只在路线或视口变化时重绘，不接收鼠标
/// </summary>
public sealed class MapRouteCanvas : FrameworkElement
{
    /// <summary>路线</summary>
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
        nameof(Scene), typeof(MapRouteScene), typeof(MapRouteCanvas),
        new FrameworkPropertyMetadata(MapRouteScene.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>可见范围及所属地图</summary>
    public static readonly DependencyProperty ViewportProperty = DependencyProperty.Register(
        nameof(Viewport), typeof(MaskMapViewport), typeof(MapRouteCanvas),
        new FrameworkPropertyMetadata(default(MaskMapViewport), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>是否为小地图</summary>
    public static readonly DependencyProperty IsMiniMapProperty = DependencyProperty.Register(
        nameof(IsMiniMap), typeof(bool), typeof(MapRouteCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>小地图上画出接下来多少秒的路线。只画一段，避免折返的路线叠在一起</summary>
    private const double AheadSeconds = 60;

    /// <summary>头像和传送标记走过多少秒后从小地图上去掉。走过的路线不受此限制</summary>
    private const double PassedSeconds = 5;

    /// <summary>方向箭头的间隔（DIP）</summary>
    private const double ArrowSpacing = 42;

    /// <summary>路线短于一个箭头间隔时，至少多长（DIP）才画一个箭头</summary>
    private const double MinArrowLength = 8;

    /// <summary>头像半径（DIP）</summary>
    private const double AvatarRadius = 12;

    /// <summary>接下来的路线</summary>
    private static readonly Color AheadColor = Color.FromRgb(0x35, 0xD0, 0xFF);

    /// <summary>走过的路线</summary>
    private static readonly Color PassedColor = Color.FromRgb(0x8E, 0x9A, 0xA6);

    /// <summary>视频中的人物</summary>
    private static readonly Brush VideoBrush = CreateBrush(Color.FromRgb(0xFF, 0xB0, 0x20));

    /// <summary>接下来路线的填充色</summary>
    private static readonly Brush AheadBrush = CreateBrush(AheadColor);

    /// <summary>描边，保证在任何底图上都看得清</summary>
    private static readonly Pen OutlinePen = CreatePen(Color.FromArgb(0xB0, 0x10, 0x18, 0x20), 5.5, false);

    /// <summary>接下来的路线，实线</summary>
    private static readonly Pen AheadPen = CreatePen(AheadColor, 3, false);

    /// <summary>接下来的路线中没识别到的部分，虚线</summary>
    private static readonly Pen AheadDashPen = CreatePen(AheadColor, 3, true);

    /// <summary>走过的路线</summary>
    private static readonly Pen PassedPen = CreatePen(PassedColor, 3, false);

    /// <summary>两段之间的传送</summary>
    private static readonly Pen TeleportPen = CreatePen(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF), 1.5, true);

    /// <summary>标记的白色描边</summary>
    private static readonly Pen MarkerPen = CreatePen(Colors.White, 1.5, false);

    /// <summary>头像外圈的深色描边，在浅色地图上也看得清</summary>
    private static readonly Pen AvatarPen = CreatePen(Color.FromArgb(0xB0, 0x10, 0x18, 0x20), 1.5, false);

    /// <summary>文字字体</summary>
    private static readonly Typeface TextTypeface = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    /// <summary>
    /// 不接收鼠标，不影响点位和游戏操作
    /// </summary>
    public MapRouteCanvas()
    {
        IsHitTestVisible = false;
        // 头像缩小显示，用高质量缩放
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    /// <summary>
    /// 路线
    /// </summary>
    public MapRouteScene Scene
    {
        get => (MapRouteScene)GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    /// <summary>
    /// 可见范围及所属地图。没有范围时不画
    /// </summary>
    public MaskMapViewport Viewport
    {
        get => (MaskMapViewport)GetValue(ViewportProperty);
        set => SetValue(ViewportProperty, value);
    }

    /// <summary>
    /// 是否为小地图：裁成圆形，只画附近一段时间，目标在圆外时在边缘画箭头
    /// </summary>
    public bool IsMiniMap
    {
        get => (bool)GetValue(IsMiniMapProperty);
        set => SetValue(IsMiniMapProperty, value);
    }

    /// <summary>
    /// 小地图圆心
    /// </summary>
    private Point Center => new(ActualWidth / 2, ActualHeight / 2);

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        if (!Viewport.HasArea || ActualWidth <= 0 || ActualHeight <= 0
            || Scene.Segments.Count == 0 && Scene.Spots.Count == 0)
        {
            return;
        }

        dc.PushClip(IsMiniMap
            ? new EllipseGeometry(Center, ActualWidth / 2, ActualHeight / 2)
            : new RectangleGeometry(new Rect(RenderSize)));
        if (IsMiniMap)
        {
            DrawMiniMap(dc);
        }
        else
        {
            DrawBigMap(dc);
        }

        dc.Pop();
    }

    /// <summary>
    /// 小地图：走过的路线、接下来的一分钟、终点标记、视频人物、方向指示
    /// </summary>
    private void DrawMiniMap(DrawingContext dc)
    {
        // 走过的全部画出，小地图范围外的由圆形裁剪去掉。最先画，折返时不盖住接下来的路线
        var segments = Scene.Segments.Where(segment => segment.MapType == Viewport.MapType).ToList();
        foreach (var segment in segments)
        {
            DrawPath(dc, segment, double.NegativeInfinity, Scene.Walked, true);
        }

        var from = Scene.Progress - PassedSeconds;
        var to = Scene.Progress + AheadSeconds;
        foreach (var segment in segments.Where(segment => segment.EndTime >= from && segment.StartTime <= to))
        {
            DrawPath(dc, segment, Math.Max(from, Scene.Walked), to, false);

            // 走完这一段需要传送到下一段。停在原地的路段由头像标出
            if (!segment.IsStanding && segment.EndTime <= to && segment != Scene.Segments[^1])
            {
                DrawTeleportMarker(dc, ToScreen(segment.Points[^1].Position));
            }
        }

        DrawAvatars(dc, from, to);
        if (Scene.Target is { } target && target.MapType == Viewport.MapType)
        {
            DrawDirection(dc, target.Point);
        }
    }

    /// <summary>
    /// 大地图：全部路段，标出各段起点的顺序和段间传送
    /// </summary>
    private void DrawBigMap(DrawingContext dc)
    {
        for (var i = 1; i < Scene.Segments.Count; i++)
        {
            var (previous, next) = (Scene.Segments[i - 1], Scene.Segments[i]);
            if (previous.MapType == Viewport.MapType && next.MapType == Viewport.MapType)
            {
                dc.DrawLine(TeleportPen, ToScreen(previous.Points[^1].Position), ToScreen(next.Points[0].Position));
            }
        }

        foreach (var segment in Scene.Segments.Where(segment => segment.MapType == Viewport.MapType))
        {
            DrawPath(dc, segment, double.NegativeInfinity, Scene.Walked, true);
            DrawPath(dc, segment, Scene.Walked, double.PositiveInfinity, false);
        }

        DrawAvatars(dc, double.NegativeInfinity, double.PositiveInfinity);

        // 序号最后画，不被路线盖住
        for (var i = 0; i < Scene.Segments.Count; i++)
        {
            if (Scene.Segments[i].MapType == Viewport.MapType)
            {
                DrawNumber(dc, ToScreen(Scene.Segments[i].Points[0].Position), i + 1, Scene.Segments[i].EndTime < Scene.Walked);
            }
        }
    }

    /// <summary>
    /// 画出一段时间内没有线可画的位置（还不足以形成路线、停在原地），以及视频人物现在的位置
    /// </summary>
    private void DrawAvatars(DrawingContext dc, double from, double to)
    {
        var points = Scene.Spots
            .Select(spot => (spot.Time, spot.EndTime, spot.Position))
            .Concat(Scene.Segments.Where(segment => segment.IsStanding)
                .Select(segment => (Time: segment.StartTime, segment.EndTime, Position: new RoutePosition(segment.MapType, segment.Points[0].Position))))
            .Where(point => point.Position.MapType == Viewport.MapType && point.EndTime >= from && point.Time <= to)
            .ToList();
        foreach (var point in points)
        {
            DrawAvatar(dc, ToScreen(point.Position.Point), point.EndTime < Scene.Walked);
        }

        // 人物就在头像的位置时，不再重复画圆点
        if (points.All(point => point.Position != Scene.VideoPosition))
        {
            DrawVideoPosition(dc);
        }
    }

    /// <summary>
    /// 画出路段在一段时间内的部分
    /// </summary>
    private void DrawPath(DrawingContext dc, RouteSegment segment, double from, double to, bool isPassed)
    {
        from = Math.Max(from, segment.StartTime);
        to = Math.Min(to, segment.EndTime);
        if (from >= to)
        {
            return;
        }

        // 起止位置落在两点之间时插值，路线随进度平滑推进
        var points = new List<(Point Position, bool IsGap)> { (ToScreen(RouteMath.PointAt(segment, from)), false) };
        points.AddRange(segment.Points.Where(point => point.Time > from && point.Time < to)
            .Select(point => (ToScreen(point.Position), point.IsGap)));
        var next = segment.Points.FirstOrDefault(point => point.Time >= to);
        points.Add((ToScreen(RouteMath.PointAt(segment, to)), next?.IsGap ?? false));

        // 没识别到的部分只画虚线，不描边
        DrawLines(dc, points, false, OutlinePen);
        DrawLines(dc, points, false, isPassed ? PassedPen : AheadPen);
        DrawLines(dc, points, true, isPassed ? PassedPen : AheadDashPen);
        if (!isPassed)
        {
            DrawArrows(dc, points);
        }
    }

    /// <summary>
    /// 用一种画笔画出连线，实线部分与没识别到的部分分开画
    /// </summary>
    private static void DrawLines(DrawingContext dc, List<(Point Position, bool IsGap)> points, bool isGap, Pen pen)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var isDrawing = false;
            for (var i = 1; i < points.Count; i++)
            {
                if (points[i].IsGap != isGap)
                {
                    isDrawing = false;
                    continue;
                }

                if (!isDrawing)
                {
                    context.BeginFigure(points[i - 1].Position, false, false);
                    isDrawing = true;
                }

                context.LineTo(points[i].Position, true, true);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>
    /// 沿路线每隔一段画一个前进方向的箭头
    /// </summary>
    private static void DrawArrows(DrawingContext dc, List<(Point Position, bool IsGap)> points)
    {
        // 路线较短时在中间画一个，保证看得出方向
        var total = points.Skip(1).Select((point, i) => (point.Position - points[i].Position).Length).Sum();
        if (total < MinArrowLength)
        {
            return;
        }

        var remaining = Math.Min(ArrowSpacing, total) / 2;
        for (var i = 1; i < points.Count; i++)
        {
            var edge = points[i].Position - points[i - 1].Position;
            var length = edge.Length;
            while (length > 0 && remaining <= length)
            {
                DrawArrow(dc, points[i - 1].Position + edge * (remaining / length), edge, 6, Brushes.White, null);
                remaining += ArrowSpacing;
            }

            remaining -= length;
        }
    }

    /// <summary>
    /// 画一个指向 <paramref name="direction"/> 的箭头，尾部有凹口，朝向一眼可辨
    /// </summary>
    private static void DrawArrow(DrawingContext dc, Point position, Vector direction, double size, Brush brush, Pen? pen)
    {
        direction.Normalize();
        var side = new Vector(-direction.Y, direction.X);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(position + direction * size, true, true);
            context.LineTo(position - direction * size * 0.8 + side * size * 0.7, true, true);
            context.LineTo(position - direction * size * 0.35, true, true);
            context.LineTo(position - direction * size * 0.8 - side * size * 0.7, true, true);
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, pen, geometry);
    }

    /// <summary>
    /// 视频中人物的位置
    /// </summary>
    private void DrawVideoPosition(DrawingContext dc)
    {
        if (Scene.VideoPosition is { } position && position.MapType == Viewport.MapType)
        {
            dc.DrawEllipse(VideoBrush, MarkerPen, ToScreen(position.Point), 5, 5);
        }
    }

    /// <summary>
    /// 用头像标出一个位置。画成图钉，尖角指向实际位置，不挡住地图和玩家自己的箭头
    /// </summary>
    private void DrawAvatar(DrawingContext dc, Point position, bool isPassed)
    {
        var center = position - new Vector(0, AvatarRadius + 7);
        var tip = new StreamGeometry();
        using (var context = tip.Open())
        {
            context.BeginFigure(position, true, true);
            context.LineTo(center + new Vector(-7, AvatarRadius - 3), true, true);
            context.LineTo(center + new Vector(7, AvatarRadius - 3), true, true);
        }

        tip.Freeze();
        dc.PushOpacity(isPassed ? 0.45 : 1);
        dc.DrawGeometry(Brushes.White, AvatarPen, tip);
        dc.DrawEllipse(Brushes.White, AvatarPen, center, AvatarRadius + 1.5, AvatarRadius + 1.5);
        dc.DrawGeometry(Brushes.White, null, tip);
        if (Scene.Avatar is { } avatar)
        {
            dc.PushClip(new EllipseGeometry(center, AvatarRadius, AvatarRadius));
            dc.DrawImage(avatar, new Rect(center.X - AvatarRadius, center.Y - AvatarRadius, AvatarRadius * 2, AvatarRadius * 2));
            dc.Pop();
        }
        else
        {
            dc.DrawEllipse(VideoBrush, null, center, AvatarRadius, AvatarRadius);
        }

        dc.Pop();
    }

    /// <summary>
    /// 路段终点的传送标记
    /// </summary>
    private static void DrawTeleportMarker(DrawingContext dc, Point position)
    {
        dc.DrawEllipse(AheadBrush, MarkerPen, position, 8, 8);
        DrawArrow(dc, position + new Vector(0, 0.5), new Vector(0, -1), 6, Brushes.White, null);
    }

    /// <summary>
    /// 路段序号，放在起点左上方，不压住较短的路线
    /// </summary>
    private void DrawNumber(DrawingContext dc, Point start, int number, bool isPassed)
    {
        var position = start + new Vector(-11, -11);
        dc.DrawEllipse(isPassed ? PassedPen.Brush : AheadBrush, MarkerPen, position, 9, 9);
        var text = CreateText(number.ToString(CultureInfo.InvariantCulture), 11);
        dc.DrawText(text, new Point(position.X - text.Width / 2, position.Y - text.Height / 2));
    }

    /// <summary>
    /// 目标在圆外时，在边缘画箭头并标出距离；在圆内且还没有标记时画圆圈
    /// </summary>
    private void DrawDirection(DrawingContext dc, Point target)
    {
        var offset = ToScreen(target) - Center;
        var radius = ActualWidth / 2 - 14;
        if (offset.Length <= radius)
        {
            // 目标就是视频人物的位置时，已经有圆点或头像
            if (Scene.Target != Scene.VideoPosition)
            {
                dc.DrawEllipse(null, AheadPen, Center + offset, 9, 9);
            }

            return;
        }

        var distance = RouteMath.Distance(Viewport.MapType, ToMap(Center), target);
        offset.Normalize();
        DrawArrow(dc, Center + offset * radius, offset, 12, AheadBrush, MarkerPen);
        var text = CreateText(distance.ToString("F0", CultureInfo.InvariantCulture), 12);
        var position = Center + offset * (radius - 22);
        dc.DrawRoundedRectangle(OutlinePen.Brush, null,
            new Rect(position.X - text.Width / 2 - 4, position.Y - text.Height / 2 - 1, text.Width + 8, text.Height + 2), 4, 4);
        dc.DrawText(text, new Point(position.X - text.Width / 2, position.Y - text.Height / 2));
    }

    /// <summary>
    /// 底图坐标换算为控件坐标
    /// </summary>
    private Point ToScreen(Point point) => new(
        (point.X - Viewport.Rect.X) * ActualWidth / Viewport.Rect.Width,
        (point.Y - Viewport.Rect.Y) * ActualHeight / Viewport.Rect.Height);

    /// <summary>
    /// 控件坐标换算为底图坐标
    /// </summary>
    private Point ToMap(Point point) => new(
        Viewport.Rect.X + point.X * Viewport.Rect.Width / ActualWidth,
        Viewport.Rect.Y + point.Y * Viewport.Rect.Height / ActualHeight);

    /// <summary>
    /// 白色文字
    /// </summary>
    private FormattedText CreateText(string text, double size) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        TextTypeface, size, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>
    /// 创建冻结的画刷
    /// </summary>
    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 创建冻结的圆头画笔
    /// </summary>
    private static Pen CreatePen(Color color, double thickness, bool isDashed)
    {
        var pen = new Pen(CreateBrush(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
            DashCap = PenLineCap.Round,
        };
        if (isDashed)
        {
            pen.DashStyle = new DashStyle([1, 2.5], 0);
        }

        pen.Freeze();
        return pen;
    }
}
