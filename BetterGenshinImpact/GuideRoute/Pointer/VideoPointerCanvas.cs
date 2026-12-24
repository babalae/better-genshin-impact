using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BetterGenshinImpact.Service.I18n;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 屏幕指引图层：头像、箭头和距离，沿画面四周的椭圆移动，不接收鼠标。
/// 移动时只改变换，内容变化时才重画，避免每次都重绘整个窗口大小的图层
/// </summary>
public sealed class VideoPointerCanvas : FrameworkElement
{
    /// <summary>要画的内容</summary>
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
        nameof(Scene), typeof(VideoPointerScene), typeof(VideoPointerCanvas),
        new PropertyMetadata(VideoPointerScene.Hidden, (d, e) =>
            ((VideoPointerCanvas)d).OnSceneChanged((VideoPointerScene)e.OldValue, (VideoPointerScene)e.NewValue)));

    /// <summary>当前显示的转角，向新的转角过渡时由动画修改。为了走较短的方向，可能超出 ±180°</summary>
    private static readonly DependencyProperty DisplayTurnProperty = DependencyProperty.Register(
        "DisplayTurn", typeof(double), typeof(VideoPointerCanvas),
        new PropertyMetadata(0d, (d, _) => ((VideoPointerCanvas)d).UpdatePosition()));

    /// <summary>过渡到新位置的时间，比识别间隔稍长，转动镜头时不会一格一格跳</summary>
    private static readonly Duration MoveDuration = TimeSpan.FromMilliseconds(80);

    /// <summary>过渡时的刷新频率上限，与遮罩绘制层一致</summary>
    private const int MoveFrameRate = 30;

    /// <summary>头像半径。以下尺寸都以 1080P 画面为准，按画面高度缩放</summary>
    private const double AvatarRadius = 22;

    /// <summary>头像外圈的宽度</summary>
    private const double RingWidth = 2.5;

    /// <summary>箭头底边离头像外圈的距离</summary>
    private const double ArrowGap = 3;

    /// <summary>箭头长度</summary>
    private const double ArrowLength = 16;

    /// <summary>箭头底边宽度的一半</summary>
    private const double ArrowHalfWidth = 12;

    /// <summary>距离文字的中心离头像中心多远</summary>
    private const double LabelOffset = 40;

    /// <summary>距离文字的字号</summary>
    private const double LabelFontSize = 15;

    /// <summary>转角超过多少度时，箭头朝下，距离文字改放到头像上方</summary>
    private const double LabelAboveTurn = 120;

    /// <summary>视频人物的颜色，与小地图上的圆点一致</summary>
    private static readonly Brush VideoBrush = CreateBrush(Color.FromRgb(0xFF, 0xB0, 0x20));

    /// <summary>深色描边和文字底色，在任何画面上都看得清</summary>
    private static readonly Brush DarkBrush = CreateBrush(Color.FromArgb(0xB0, 0x10, 0x18, 0x20));

    /// <summary>文字字体</summary>
    private static readonly Typeface TextTypeface = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    /// <summary>整个标识，原点为头像中心</summary>
    private readonly ContainerVisual _marker = new();

    /// <summary>箭头，绕头像中心旋转</summary>
    private readonly DrawingVisual _arrow = new();

    /// <summary>头像</summary>
    private readonly DrawingVisual _avatar = new();

    /// <summary>距离文字</summary>
    private readonly DrawingVisual _label = new();

    /// <summary>标识的位置</summary>
    private readonly TranslateTransform _markerPosition = new();

    /// <summary>箭头的方向</summary>
    private readonly RotateTransform _arrowRotation = new();

    /// <summary>距离文字在头像下方或上方</summary>
    private readonly TranslateTransform _labelPosition = new();

    /// <summary>
    /// 组装标识的各部分
    /// </summary>
    public VideoPointerCanvas()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(_avatar, BitmapScalingMode.HighQuality);
        _marker.Transform = _markerPosition;
        _marker.Opacity = 0;
        _arrow.Transform = _arrowRotation;
        _label.Transform = _labelPosition;
        _marker.Children.Add(_arrow);
        _marker.Children.Add(_avatar);
        _marker.Children.Add(_label);
        AddVisualChild(_marker);
    }

    /// <summary>
    /// 要画的内容
    /// </summary>
    public VideoPointerScene Scene
    {
        get => (VideoPointerScene)GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    /// <summary>
    /// 尺寸按画面高度相对 1080P 缩放
    /// </summary>
    private double Scale => RenderSize.Height / 1080;

    /// <inheritdoc />
    protected override int VisualChildrenCount => 1;

    /// <inheritdoc />
    protected override Visual GetVisualChild(int index) => _marker;

    /// <inheritdoc />
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        DrawContent();
        UpdatePosition();
    }

    /// <inheritdoc />
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        DrawContent();
    }

    /// <summary>
    /// 内容变化：按需重画，并移动到新位置
    /// </summary>
    private void OnSceneChanged(VideoPointerScene previous, VideoPointerScene current)
    {
        _marker.Opacity = current.IsVisible ? 1 : 0;
        if (!current.IsVisible)
        {
            // 停止过渡，不可见时不再刷新
            BeginAnimation(DisplayTurnProperty, null);
            return;
        }

        if (!previous.IsVisible || previous.Distance != current.Distance || previous.Avatar != current.Avatar)
        {
            DrawContent();
        }

        MoveTo(current.Turn, previous.IsVisible);
    }

    /// <summary>
    /// 移动到新的转角
    /// </summary>
    /// <param name="turn">转角（度）</param>
    /// <param name="isSmooth">是否沿较短的方向平滑过渡。刚出现时直接放到位</param>
    private void MoveTo(double turn, bool isSmooth)
    {
        if (!isSmooth)
        {
            BeginAnimation(DisplayTurnProperty, null);
            SetValue(DisplayTurnProperty, turn);
            UpdatePosition();
            return;
        }

        var current = (double)GetValue(DisplayTurnProperty);
        var animation = new DoubleAnimation(current, current + PointerMath.Normalize(turn - current), MoveDuration);
        Timeline.SetDesiredFrameRate(animation, MoveFrameRate);
        BeginAnimation(DisplayTurnProperty, animation);
    }

    /// <summary>
    /// 按当前转角更新标识位置、箭头方向和文字位置
    /// </summary>
    private void UpdatePosition()
    {
        if (RenderSize.Width <= 0 || RenderSize.Height <= 0)
        {
            return;
        }

        var turn = PointerMath.Normalize((double)GetValue(DisplayTurnProperty));
        var position = PointerMath.GetPosition(RenderSize, turn);
        _markerPosition.X = position.X;
        _markerPosition.Y = position.Y;
        _arrowRotation.Angle = turn;
        _labelPosition.Y = (Math.Abs(turn) > LabelAboveTurn ? -LabelOffset : LabelOffset) * Scale;
    }

    /// <summary>
    /// 重画箭头、头像和距离
    /// </summary>
    private void DrawContent()
    {
        if (!Scene.IsVisible || Scale <= 0)
        {
            return;
        }

        using (var dc = _arrow.RenderOpen())
        {
            DrawArrow(dc);
        }

        using (var dc = _avatar.RenderOpen())
        {
            DrawAvatar(dc);
        }

        using (var dc = _label.RenderOpen())
        {
            DrawLabel(dc);
        }
    }

    /// <summary>
    /// 画出朝上的箭头，尾部有凹口，方向由旋转变换决定
    /// </summary>
    private void DrawArrow(DrawingContext dc)
    {
        var bottom = -(AvatarRadius + RingWidth + ArrowGap) * Scale;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(0, bottom - ArrowLength * Scale), true, true);
            context.LineTo(new Point(ArrowHalfWidth * Scale, bottom), true, true);
            context.LineTo(new Point(0, bottom - ArrowLength * 0.25 * Scale), true, true);
            context.LineTo(new Point(-ArrowHalfWidth * Scale, bottom), true, true);
        }

        geometry.Freeze();
        dc.DrawGeometry(VideoBrush, new Pen(DarkBrush, 1.5 * Scale) { LineJoin = PenLineJoin.Round }, geometry);
    }

    /// <summary>
    /// 画出带白色外圈的圆形头像，读不到头像时用橙色圆点
    /// </summary>
    private void DrawAvatar(DrawingContext dc)
    {
        var radius = AvatarRadius * Scale;
        var ring = radius + RingWidth * Scale;
        dc.DrawEllipse(Brushes.White, new Pen(DarkBrush, 1.5 * Scale), default, ring, ring);
        if (Scene.Avatar is not { } avatar)
        {
            dc.DrawEllipse(VideoBrush, null, default, radius, radius);
            return;
        }

        dc.PushClip(new EllipseGeometry(default, radius, radius));
        dc.DrawImage(avatar, new Rect(-radius, -radius, radius * 2, radius * 2));
        dc.Pop();
    }

    /// <summary>
    /// 画出深色底的距离文字，只知道方向时写“附近”
    /// </summary>
    private void DrawLabel(DrawingContext dc)
    {
        var content = Scene.Distance?.ToString(CultureInfo.InvariantCulture) ?? I18nService.Instance.Translate("附近");
        var text = new FormattedText(content, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, TextTypeface,
            LabelFontSize * Scale, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var (width, height) = (text.Width + 14 * Scale, text.Height + 2 * Scale);
        dc.DrawRoundedRectangle(DarkBrush, null, new Rect(-width / 2, -height / 2, width, height), height / 2, height / 2);
        dc.DrawText(text, new Point(-text.Width / 2, -text.Height / 2));
    }

    /// <summary>
    /// 创建冻结的画刷
    /// </summary>
    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
