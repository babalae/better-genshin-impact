using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using BetterGenshinImpact.Service.ChildSession;
using Vanara.PInvoke;

namespace BetterGenshinImpact.View.Controls.ChildSession;

/// <summary>
/// 在页面中显示桌面分身的画面：分身窗口收起时，把其中的 RDP 控件借到这里，画面由控件自己绘制，不需要截图。
/// 只能看，鼠标由控件下方的 WPF 元素接收。
/// <para>
/// RDP 控件是独立的系统窗口，总是盖在同一窗口的 WPF 内容之上，所以上面不能再叠加文字，页内的浮层也会被它挡住。
/// </para>
/// </summary>
public sealed class RdpPreview : Decorator
{
    /// <summary>
    /// 要显示的桌面分身；为 null 时不显示
    /// </summary>
    public static readonly DependencyProperty SessionProperty = DependencyProperty.Register(
        nameof(Session), typeof(ChildSessionService), typeof(RdpPreview),
        new PropertyMetadata(null, (preview, _) => ((RdpPreview)preview).UpdateRequest()));

    /// <summary>
    /// 圆角，与所在的卡片一致；只支持上方两个角。系统窗口不受 WPF 的裁剪影响，要自己设置
    /// </summary>
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(RdpPreview), new FrameworkPropertyMetadata(default(CornerRadius), FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>
    /// 放置 RDP 控件的容器，第一次显示时才创建
    /// </summary>
    private ReadOnlyFormsHost? _container;

    /// <summary>
    /// 已经向它请求显示的桌面分身
    /// </summary>
    private ChildSessionService? _requested;

    /// <summary>
    /// 所在的窗口，没有加载时为 null
    /// </summary>
    private Window? _window;

    /// <summary>
    /// 开始关注页面和窗口是否可见
    /// </summary>
    public RdpPreview()
    {
        IsVisibleChanged += (_, _) => UpdateRequest();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <inheritdoc cref="SessionProperty" />
    public ChildSessionService? Session
    {
        get => (ChildSessionService?)GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    /// <inheritdoc cref="CornerRadiusProperty" />
    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>
    /// 放入或取走 RDP 控件，由 <see cref="ChildSessionService"/> 决定
    /// </summary>
    /// <param name="rdpHost">RDP 控件；为 null 时取走</param>
    internal void SetRdpHost(RdpActiveXHost? rdpHost)
    {
        if (_container is null)
        {
            if (rdpHost is null)
            {
                return;
            }

            Child = _container = new ReadOnlyFormsHost(this);
        }

        _container.Child = rdpHost;
        // 取走时可能正在处理可见性变化，此时不能改动元素树，只隐藏容器
        _container.Visibility = rdpHost is null ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>
    /// 开始关注窗口最小化
    /// </summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.StateChanged += OnWindowStateChanged;
        }

        UpdateRequest();
    }

    /// <summary>
    /// 离开页面
    /// </summary>
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.StateChanged -= OnWindowStateChanged;
            _window = null;
        }

        UpdateRequest();
    }

    /// <summary>
    /// 窗口最小化或还原
    /// </summary>
    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateRequest();

    /// <summary>
    /// 看得见时请求显示，否则立即归还。
    /// 远程桌面所在的窗口最小化后，分身里的画面可能停止更新，任务会识别不到内容；放在隐藏的分身窗口里则不受影响
    /// </summary>
    private void UpdateRequest()
    {
        var session = IsVisible && _window is { WindowState: not WindowState.Minimized } ? Session : null;
        if (session == _requested)
        {
            return;
        }

        _requested?.DetachPreview(this);
        _requested = session;
        session?.AttachPreview(this);
    }

    /// <summary>
    /// 不接收输入、并随滚动区域裁剪的容器
    /// </summary>
    private sealed class ReadOnlyFormsHost : WindowsFormsHost
    {
        /// <summary>
        /// 所在的控件，圆角由它决定
        /// </summary>
        private readonly RdpPreview _owner;

        /// <summary>
        /// 已经设置的裁剪区域，相对于容器左上角的物理像素，以及当时的大小和圆角
        /// </summary>
        private (Int32Rect Clip, Size Size, CornerRadius Radius)? _applied;

        /// <summary>
        /// 创建容器，布局变化和滚动时重新裁剪
        /// </summary>
        /// <param name="owner">所在的控件</param>
        public ReadOnlyFormsHost(RdpPreview owner)
        {
            _owner = owner;
            Focusable = false;
            LayoutUpdated += (_, _) => UpdateClip();
        }

        /// <summary>
        /// 创建容器窗口并禁用它：键鼠不会进入桌面分身，鼠标消息交给所在的 WPF 窗口
        /// </summary>
        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            var window = base.BuildWindowCore(hwndParent);
            User32.EnableWindow(window.Handle, false);
            return window;
        }

        /// <summary>
        /// 系统窗口不会被 WPF 的滚动区域裁剪，滚动后会盖住标题栏等内容，需要自己设置显示区域
        /// </summary>
        private void UpdateClip()
        {
            if (Handle == 0 || !IsVisible || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target)
            {
                return;
            }

            var visible = new Rect(RenderSize);
            if (FindScrollArea() is { } scrollArea)
            {
                visible.Intersect(scrollArea.TransformToDescendant(this).TransformBounds(new Rect(scrollArea.RenderSize)));
            }

            var clip = default(Int32Rect);
            if (!visible.IsEmpty)
            {
                visible.Transform(target.TransformToDevice);
                clip.X = (int)Math.Floor(visible.X);
                clip.Y = (int)Math.Floor(visible.Y);
                clip.Width = (int)Math.Ceiling(visible.Right) - clip.X;
                clip.Height = (int)Math.Ceiling(visible.Bottom) - clip.Y;
            }

            var radius = _owner.CornerRadius;
            if (_applied == (clip, RenderSize, radius))
            {
                return;
            }

            _applied = (clip, RenderSize, radius);
            using var region = Gdi32.CreateRectRgn(clip.X, clip.Y, clip.X + clip.Width, clip.Y + clip.Height);
            if (radius.TopLeft > 0)
            {
                // 不需要圆角的一侧向外多出一截，圆角落在画面以外
                var size = target.TransformToDevice.Transform(new Point(ActualWidth, ActualHeight));
                var diameter = (int)Math.Round(radius.TopLeft * 2 * target.TransformToDevice.M11);
                using var rounded = Gdi32.CreateRoundRectRgn(0, 0, (int)Math.Ceiling(size.X) + (radius.TopRight > 0 ? 1 : diameter), (int)Math.Ceiling(size.Y) + diameter, diameter, diameter);
                Gdi32.CombineRgn(region, region, rounded, Gdi32.RGN_COMB.RGN_AND);
            }

            if (User32.SetWindowRgn(Handle, region, true) != 0)
            {
                // 设置成功后，区域由系统释放
                region.SetHandleAsInvalid();
            }
        }

        /// <summary>
        /// 所在的滚动区域；不在滚动区域中时为 null
        /// </summary>
        private ScrollContentPresenter? FindScrollArea()
        {
            DependencyObject? current = this;
            while (current is not null and not ScrollContentPresenter)
            {
                current = VisualTreeHelper.GetParent(current);
            }

            return (ScrollContentPresenter?)current;
        }
    }
}
