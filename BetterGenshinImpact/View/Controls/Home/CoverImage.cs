using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Wpf.Ui.Appearance;

namespace BetterGenshinImpact.View.Controls.Home;

/// <summary>
/// 铺满自身范围的图片，多出的部分裁掉。用户可能换成任何图片，因此：
/// <list type="bullet">
/// <item>上下裁剪时多保留上方（<see cref="FocusY"/>），插画和截图里的人物通常在中间偏上，居中裁剪容易切掉头；</item>
/// <item>换图时新图淡入，不闪烁；</item>
/// <item><see cref="IsSoft"/> 为 true 时只显示图片的大致颜色，用来给周围的界面染色。</item>
/// </list>
/// 自身不要求大小，由外层决定
/// </summary>
public sealed class CoverImage : FrameworkElement
{
    /// <summary>
    /// 深色主题下大致颜色的不透明度。图片多半偏亮，直接衬在深色界面上会发灰
    /// </summary>
    private const double SoftOpacityInDark = 0.5;

    /// <summary>
    /// 换图时淡入的时间
    /// </summary>
    private static readonly Duration FadeDuration = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// 要显示的图片
    /// </summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(CoverImage), new PropertyMetadata(null, OnSourceChanged));

    /// <summary>
    /// 裁掉上下多出的部分时，上方裁掉的比例：0 为保留顶部，0.5 为居中
    /// </summary>
    public static readonly DependencyProperty FocusYProperty = DependencyProperty.Register(
        nameof(FocusY), typeof(double), typeof(CoverImage), new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 圆角
    /// </summary>
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(CoverImage), new FrameworkPropertyMetadata(default(CornerRadius), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 新图淡入的进度，0 到 1
    /// </summary>
    private static readonly DependencyProperty FadeProperty = DependencyProperty.Register(
        "Fade", typeof(double), typeof(CoverImage), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 正在显示的图片，以及淡入期间垫在下面的上一张
    /// </summary>
    private ImageSource? _current, _previous;

    /// <summary>
    /// 开始关注主题变化
    /// </summary>
    public CoverImage()
    {
        Loaded += (_, _) =>
        {
            ApplicationThemeManager.Changed += OnThemeChanged;
            InvalidateVisual();
        };
        Unloaded += (_, _) => ApplicationThemeManager.Changed -= OnThemeChanged;
    }

    /// <inheritdoc cref="SourceProperty" />
    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <inheritdoc cref="FocusYProperty" />
    public double FocusY
    {
        get => (double)GetValue(FocusYProperty);
        set => SetValue(FocusYProperty, value);
    }

    /// <inheritdoc cref="CornerRadiusProperty" />
    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>
    /// 是否只显示大致颜色。在 XAML 中写在 Source 之前，之后不再改变
    /// </summary>
    public bool IsSoft { get; set; }

    /// <summary>
    /// 切换浅色和深色主题后，按新的不透明度重新绘制
    /// </summary>
    private void OnThemeChanged(ApplicationTheme currentApplicationTheme, Color systemAccent) => InvalidateVisual();

    /// <summary>
    /// 换图
    /// </summary>
    private static async void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (CoverImage)d;
        var source = (ImageSource?)e.NewValue;
        if (!view.IsSoft)
        {
            view.Show(source);
            return;
        }

        ImageSource? soft = null;
        try
        {
            soft = source is BitmapSource bitmap ? await SoftImage.GetAsync(bitmap) : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 用户的图片可能损坏或极其细长。这里只是装饰，算不出来就不显示
        }

        // 计算期间可能又换了一张
        if (ReferenceEquals(view.Source, source))
        {
            view.Show(soft);
        }
    }

    /// <summary>
    /// 显示一张图片。页面已经显示时淡入，否则直接显示
    /// </summary>
    private void Show(ImageSource? image)
    {
        _previous = _current;
        _current = image;
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation)
        {
            _previous = null;
            InvalidateVisual();
            return;
        }

        var animation = new DoubleAnimation(0, 1, FadeDuration);
        animation.Completed += (_, _) =>
        {
            if (ReferenceEquals(_current, image))
            {
                _previous = null;
            }
        };
        BeginAnimation(FadeProperty, animation);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.PushClip(CreateRoundedRectangle(RenderSize, CornerRadius));
        drawingContext.PushOpacity(IsSoft && ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark ? SoftOpacityInDark : 1);
        Draw(drawingContext, _previous);
        drawingContext.PushOpacity((double)GetValue(FadeProperty));
        Draw(drawingContext, _current);
        drawingContext.Pop();
        drawingContext.Pop();
        drawingContext.Pop();
    }

    /// <summary>
    /// 按比例放大到铺满，左右居中，上下按 <see cref="FocusY"/> 裁剪
    /// </summary>
    private void Draw(DrawingContext drawingContext, ImageSource? image)
    {
        if (image is not { Width: > 0, Height: > 0 })
        {
            return;
        }

        var scale = Math.Max(ActualWidth / image.Width, ActualHeight / image.Height);
        var size = new Size(image.Width * scale, image.Height * scale);
        drawingContext.DrawImage(image, new Rect(new Point((ActualWidth - size.Width) / 2, (ActualHeight - size.Height) * FocusY), size));
    }

    /// <summary>
    /// 四个角可以不同的圆角矩形
    /// </summary>
    private static StreamGeometry CreateRoundedRectangle(Size size, CornerRadius radius)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            // 从左上角的右侧开始，顺时针
            context.BeginFigure(new Point(radius.TopLeft, 0), true, true);
            context.LineTo(new Point(size.Width - radius.TopRight, 0), true, false);
            Corner(new Point(size.Width, radius.TopRight), radius.TopRight);
            context.LineTo(new Point(size.Width, size.Height - radius.BottomRight), true, false);
            Corner(new Point(size.Width - radius.BottomRight, size.Height), radius.BottomRight);
            context.LineTo(new Point(radius.BottomLeft, size.Height), true, false);
            Corner(new Point(0, size.Height - radius.BottomLeft), radius.BottomLeft);
            context.LineTo(new Point(0, radius.TopLeft), true, false);
            Corner(new Point(radius.TopLeft, 0), radius.TopLeft);

            void Corner(Point end, double r) => context.ArcTo(end, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }

        geometry.Freeze();
        return geometry;
    }
}
