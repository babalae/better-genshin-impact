using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BetterGenshinImpact.View.Controls.Home;

/// <summary>
/// 启动页上方各部分的名称，见 <see cref="HomeStage"/>
/// </summary>
public enum HomeStagePart
{
    /// <summary>背景图片的大致颜色，铺在最下面，一直显示</summary>
    Glow,

    /// <summary>背景图片，没有游戏画面时显示</summary>
    Banner,

    /// <summary>画面、控制栏和日志共用的卡片底色</summary>
    Card,

    /// <summary>游戏画面</summary>
    Picture,

    /// <summary>控制栏：状态和按钮，一直显示</summary>
    Bar,

    /// <summary>日志</summary>
    Log
}

/// <summary>
/// 启动页的上方，同一块区域有两种样子，用动画过渡：
/// <list type="bullet">
/// <item>没有游戏画面：背景图片铺满页面顶部，控制栏压在图片下沿；</item>
/// <item>有游戏画面：背景图片淡出，控制栏滑到画面下方，与画面、日志合成一张卡片。</item>
/// </list>
/// 画面、控制栏和日志加起来不超过页面的可见高度，不用滚动就能看全；窗口很宽时日志放到画面右侧，画面可以更大。
/// <para>
/// 画面和日志从动画一开始就按最终大小排好，动画期间只移动控制栏、逐渐露出内容，
/// 这样日志不会反复换行，也不会反复改变桌面分身画面（独立的系统窗口）的大小。
/// </para>
/// </summary>
public sealed class HomeStage : Panel
{
    /// <summary>
    /// 游戏画面的宽高比
    /// </summary>
    private const double PictureRatio = 16d / 9d;

    /// <summary>
    /// 页面的可见高度小于这个值时不再继续压缩，改为滚动查看
    /// </summary>
    private const double MinViewport = 420;

    /// <summary>
    /// 卡片下方与页面可见范围底边的距离
    /// </summary>
    private const double BottomGap = 14;

    /// <summary>
    /// 没有游戏画面时，控制栏上方露出多高的背景图片：占可见高度的比例，以及上下限
    /// </summary>
    private const double BannerShare = 0.37, MinBanner = 140, MaxBanner = 380;

    /// <summary>
    /// 日志在画面下方时至少多高，约 4 行；没有游戏画面时的高度，约 8 行
    /// </summary>
    private const double MinLogHeight = 96, LogHeightWithoutPicture = 172;

    /// <summary>
    /// 日志在画面右侧时的最小和最大宽度。画面不小于日志在下方时的这个比例就放右侧，这样日志能显示的内容多得多
    /// </summary>
    private const double MinLogWidth = 300, MaxLogWidth = 460, BesideShare = 0.9;

    /// <summary>
    /// 卡片的圆角
    /// </summary>
    private const double Radius = 10;

    /// <summary>
    /// 两种样子之间过渡的时间
    /// </summary>
    private static readonly Duration TransitionDuration = TimeSpan.FromMilliseconds(420);

    /// <summary>
    /// 子元素是哪一部分
    /// </summary>
    public static readonly DependencyProperty PartProperty = DependencyProperty.RegisterAttached(
        "Part", typeof(HomeStagePart), typeof(HomeStage), new PropertyMetadata(HomeStagePart.Glow));

    /// <summary>
    /// 页面的可见高度
    /// </summary>
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(HomeStage), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>
    /// 背景超出自身的范围。上、左、右与页面的边距相同，背景便能铺到页面边缘；下方用来淡出
    /// </summary>
    public static readonly DependencyProperty BleedProperty = DependencyProperty.Register(
        nameof(Bleed), typeof(Thickness), typeof(HomeStage), new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>
    /// 是否有游戏画面
    /// </summary>
    public static readonly DependencyProperty IsPictureShownProperty = DependencyProperty.Register(
        nameof(IsPictureShown), typeof(bool), typeof(HomeStage), new PropertyMetadata(false, OnContentChanged));

    /// <summary>
    /// 是否显示日志
    /// </summary>
    public static readonly DependencyProperty IsLogShownProperty = DependencyProperty.Register(
        nameof(IsLogShown), typeof(bool), typeof(HomeStage), new PropertyMetadata(false, OnContentChanged));

    /// <summary>
    /// 游戏画面是否已经完全露出。桌面分身的画面盖在所有内容之上，要等到这时才能显示
    /// </summary>
    private static readonly DependencyPropertyKey IsPictureSettledPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsPictureSettled), typeof(bool), typeof(HomeStage), new PropertyMetadata(false));

    /// <inheritdoc cref="IsPictureSettledPropertyKey" />
    public static readonly DependencyProperty IsPictureSettledProperty = IsPictureSettledPropertyKey.DependencyProperty;

    /// <summary>
    /// 游戏画面的圆角：只有与卡片的角重合的才是圆的，日志在右侧时右上角属于日志
    /// </summary>
    private static readonly DependencyPropertyKey PictureCornerRadiusPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(PictureCornerRadius), typeof(CornerRadius), typeof(HomeStage), new PropertyMetadata(new CornerRadius(Radius, Radius, 0, 0)));

    /// <inheritdoc cref="PictureCornerRadiusPropertyKey" />
    public static readonly DependencyProperty PictureCornerRadiusProperty = PictureCornerRadiusPropertyKey.DependencyProperty;

    /// <summary>
    /// 过渡的进度，0 到 1
    /// </summary>
    private static readonly DependencyProperty TransitionProperty = DependencyProperty.Register(
        "Transition", typeof(double), typeof(HomeStage), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>
    /// 现在的位置
    /// </summary>
    private StageLayout _current;

    /// <summary>
    /// 铺到页面边缘的背景图片。大小与是否有游戏画面无关，淡出时不会缩放
    /// </summary>
    private Rect _banner;

    /// <summary>
    /// 过渡开始时的位置；没有在过渡时为 null
    /// </summary>
    private StageLayout? _from;

    /// <summary>
    /// 第几次过渡，用于忽略被新的过渡取代的那一次
    /// </summary>
    private int _transitionId;

    /// <inheritdoc cref="ViewportHeightProperty" />
    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    /// <inheritdoc cref="BleedProperty" />
    public Thickness Bleed
    {
        get => (Thickness)GetValue(BleedProperty);
        set => SetValue(BleedProperty, value);
    }

    /// <inheritdoc cref="IsPictureShownProperty" />
    public bool IsPictureShown
    {
        get => (bool)GetValue(IsPictureShownProperty);
        set => SetValue(IsPictureShownProperty, value);
    }

    /// <inheritdoc cref="IsLogShownProperty" />
    public bool IsLogShown
    {
        get => (bool)GetValue(IsLogShownProperty);
        set => SetValue(IsLogShownProperty, value);
    }

    /// <inheritdoc cref="IsPictureSettledPropertyKey" />
    public bool IsPictureSettled => (bool)GetValue(IsPictureSettledProperty);

    /// <inheritdoc cref="PictureCornerRadiusPropertyKey" />
    public CornerRadius PictureCornerRadius => (CornerRadius)GetValue(PictureCornerRadiusProperty);

    /// <summary>
    /// 读取子元素是哪一部分
    /// </summary>
    public static HomeStagePart GetPart(DependencyObject element) => (HomeStagePart)element.GetValue(PartProperty);

    /// <summary>
    /// 设置子元素是哪一部分
    /// </summary>
    public static void SetPart(DependencyObject element, HomeStagePart value) => element.SetValue(PartProperty, value);

    /// <summary>
    /// 子元素已经加入，隐藏不需要的部分
    /// </summary>
    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Settle();
    }

    /// <summary>
    /// 画面或日志出现、消失：从现在的位置过渡到新的位置
    /// </summary>
    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var stage = (HomeStage)d;
        if (e.Property == IsPictureShownProperty)
        {
            stage.SetValue(IsPictureSettledPropertyKey, false);
        }

        var id = ++stage._transitionId;
        if (!stage.IsLoaded || !stage.IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            stage.Settle();
            return;
        }

        // 过渡期间新旧两种样子的内容都要看得见
        stage._from = stage._current;
        stage.UpdateVisibility();
        var animation = new DoubleAnimation(0, 1, TransitionDuration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        animation.Completed += (_, _) =>
        {
            if (id == stage._transitionId)
            {
                stage.Settle();
            }
        };
        stage.BeginAnimation(TransitionProperty, animation);
    }

    /// <summary>
    /// 结束过渡，停在最终位置
    /// </summary>
    private void Settle()
    {
        _from = null;
        BeginAnimation(TransitionProperty, null);
        UpdateVisibility();
        SetValue(IsPictureSettledPropertyKey, IsPictureShown);
        InvalidateMeasure();
    }

    /// <summary>
    /// 隐藏现在看不到的部分，使它们不能点击、不能获得焦点，也不占用绘制
    /// </summary>
    private void UpdateVisibility()
    {
        var isMoving = _from is not null;
        foreach (UIElement child in InternalChildren)
        {
            var isShown = GetPart(child) switch
            {
                HomeStagePart.Banner => isMoving || !IsPictureShown,
                HomeStagePart.Picture => IsPictureShown || isMoving && _from!.Value.Opened > 0,
                HomeStagePart.Log => IsLogShown || isMoving,
                _ => true
            };
            child.Visibility = isShown ? Visibility.Visible : Visibility.Hidden;
        }
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size constraint)
    {
        var width = double.IsFinite(constraint.Width) ? constraint.Width : 0;
        var target = CreateLayout(width, MeasureBar(width));
        if (target.Bar.Width < width)
        {
            // 控制栏变窄后文字可能换行
            target = CreateLayout(width, MeasureBar(target.Bar.Width));
        }

        if (IsPictureShown)
        {
            SetValue(PictureCornerRadiusPropertyKey, new CornerRadius(Radius, target.IsLogBeside ? 0 : Radius, 0, 0));
        }

        _banner = ExpandToPage(width, GetBannerBarTop(GetViewport()) + target.Bar.Height);
        _current = _from is { } from ? Interpolate(from, target, (double)GetValue(TransitionProperty)) : target;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(GetBounds(child).Size);
        }

        return new Size(width, _current.Card.Bottom);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        // 停稳后各部分正好在卡片以内，不用裁剪：画面每秒更新几十次，多一次裁剪就多一份开销
        var isMoving = _from is not null;
        foreach (UIElement child in InternalChildren)
        {
            var bounds = GetBounds(child);
            child.Arrange(bounds);
            switch (GetPart(child))
            {
                case HomeStagePart.Banner:
                    child.Opacity = 1 - _current.Opened;
                    break;
                case HomeStagePart.Picture:
                    child.Clip = isMoving ? CreateClip(bounds, true) : null;
                    break;
                case HomeStagePart.Bar:
                    // 控制栏在卡片最上面时，上沿的进度线不能超出圆角
                    child.Clip = isMoving || !IsPictureShown ? CreateClip(bounds, false) : null;
                    break;
                case HomeStagePart.Log:
                    child.Clip = isMoving ? CreateClip(bounds, _current.IsLogBeside) : null;
                    break;
            }
        }

        return arrangeSize;
    }

    /// <summary>
    /// 控制栏在给定宽度下的高度
    /// </summary>
    private double MeasureBar(double width)
    {
        foreach (UIElement child in InternalChildren)
        {
            if (GetPart(child) == HomeStagePart.Bar)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
                return child.DesiredSize.Height;
            }
        }

        return 0;
    }

    /// <summary>
    /// 卡片可以使用的高度
    /// </summary>
    private double GetViewport() => Math.Max(ViewportHeight - Bleed.Top - BottomGap, MinViewport);

    /// <summary>
    /// 没有游戏画面时控制栏的位置
    /// </summary>
    private static double GetBannerBarTop(double viewport) => Math.Round(Math.Clamp(viewport * BannerShare, MinBanner, MaxBanner));

    /// <summary>
    /// 从页面顶部到给定位置，左右铺到页面边缘，下方留出淡出的部分
    /// </summary>
    private Rect ExpandToPage(double width, double bottom)
        => new(-Bleed.Left, -Bleed.Top, Bleed.Left + width + Bleed.Right, Bleed.Top + bottom + Bleed.Bottom);

    /// <summary>
    /// 计算各部分的最终位置
    /// </summary>
    /// <param name="width">可用的宽度</param>
    /// <param name="barHeight">控制栏的高度</param>
    private StageLayout CreateLayout(double width, double barHeight)
    {
        var viewport = GetViewport();
        if (!IsPictureShown)
        {
            var bar = new Rect(0, GetBannerBarTop(viewport), width, barHeight);
            // 没有显示的部分留在原来的位置，过渡时从那里收起
            var log = IsLogShown ? new Rect(0, bar.Bottom, width, LogHeightWithoutPicture) : _current.Log;
            return new StageLayout(IsLogShown ? Rect.Union(bar, log) : bar, _current.Picture, bar, log, !IsLogShown && _current.IsLogBeside, 0);
        }

        // 比较日志放在下方和右侧时画面各有多宽
        var pictureHeight = viewport - barHeight;
        var below = Math.Min(width, (pictureHeight - (IsLogShown ? MinLogHeight : 0)) * PictureRatio);
        var beside = IsLogShown ? Math.Min(width - MinLogWidth, pictureHeight * PictureRatio) : 0;
        if (beside > below * BesideShare)
        {
            var logWidth = Math.Min(width - beside, MaxLogWidth);
            var left = (width - beside - logWidth) / 2;
            var picture = new Rect(left, 0, beside, beside / PictureRatio);
            var log = new Rect(picture.Right, 0, logWidth, picture.Height);
            var bar = new Rect(left, picture.Bottom, beside + logWidth, barHeight);
            return new StageLayout(Rect.Union(picture, bar), picture, bar, log, true, 1);
        }
        else
        {
            var picture = new Rect((width - below) / 2, 0, below, below / PictureRatio);
            var bar = new Rect(picture.Left, picture.Bottom, below, barHeight);
            var log = IsLogShown ? new Rect(bar.Left, bar.Bottom, below, Math.Max(viewport - bar.Bottom, MinLogHeight)) : _current.Log;
            return new StageLayout(Rect.Union(picture, IsLogShown ? log : bar), picture, bar, log, !IsLogShown && _current.IsLogBeside, 1);
        }
    }

    /// <summary>
    /// 过渡途中的位置：只移动控制栏和卡片的边缘，画面停在最终位置，下方的日志跟着控制栏
    /// </summary>
    private static StageLayout Interpolate(StageLayout from, StageLayout to, double progress)
    {
        var bar = Interpolate(from.Bar, to.Bar, progress);
        var log = to.Log;
        if (!to.IsLogBeside)
        {
            log.Y = bar.Bottom;
        }

        return to with
        {
            Card = Interpolate(from.Card, to.Card, progress),
            Bar = bar,
            Log = log,
            Opened = from.Opened + (to.Opened - from.Opened) * progress
        };
    }

    /// <summary>
    /// 两个矩形之间的矩形
    /// </summary>
    private static Rect Interpolate(Rect from, Rect to, double progress)
    {
        return new Rect(Mix(from.X, to.X), Mix(from.Y, to.Y), Mix(from.Width, to.Width), Mix(from.Height, to.Height));

        double Mix(double a, double b) => a + (b - a) * progress;
    }

    /// <summary>
    /// 子元素现在的位置
    /// </summary>
    private Rect GetBounds(UIElement child) => GetPart(child) switch
    {
        HomeStagePart.Glow => _banner with { Height = Bleed.Top + _current.Card.Bottom + Bleed.Bottom },
        HomeStagePart.Banner => _banner,
        HomeStagePart.Card => _current.Card,
        HomeStagePart.Picture => _current.Picture,
        HomeStagePart.Bar => _current.Bar,
        _ => _current.Log
    };

    /// <summary>
    /// 只露出卡片以内的部分，四角与卡片一样是圆角
    /// </summary>
    /// <param name="bounds">子元素的位置</param>
    /// <param name="isAboveBar">是否只露出控制栏以上的部分</param>
    private Geometry CreateClip(Rect bounds, bool isAboveBar)
    {
        var card = _current.Card;
        var area = card;
        if (isAboveBar)
        {
            area.Height = Math.Max(_current.Bar.Top - card.Top, 0);
        }

        card.Offset(-bounds.X, -bounds.Y);
        area.Offset(-bounds.X, -bounds.Y);
        var clip = new CombinedGeometry(GeometryCombineMode.Intersect, new RectangleGeometry(card, Radius, Radius), new RectangleGeometry(area));
        clip.Freeze();
        return clip;
    }

    /// <summary>
    /// 各部分的位置，相对于自身的左上角
    /// </summary>
    /// <param name="Card">卡片，包住画面、控制栏和日志</param>
    /// <param name="Picture">游戏画面</param>
    /// <param name="Bar">控制栏</param>
    /// <param name="Log">日志</param>
    /// <param name="IsLogBeside">日志是否在画面右侧</param>
    /// <param name="Opened">画面露出的程度，0 为背景图片，1 为游戏画面</param>
    private readonly record struct StageLayout(Rect Card, Rect Picture, Rect Bar, Rect Log, bool IsLogBeside, double Opened);
}
