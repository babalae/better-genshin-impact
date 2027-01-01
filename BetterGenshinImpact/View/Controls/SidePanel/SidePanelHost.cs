using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Vanara.PInvoke;
using FormsScreen = System.Windows.Forms.Screen;
using Size = System.Windows.Size;

namespace BetterGenshinImpact.View.Controls.SidePanel;

/// <summary>
/// 窗口的内容区和右侧的侧栏，第一个子元素为内容，第二个为侧栏。打开侧栏时加宽窗口，内容的宽度不变；
/// 屏幕放不下，或窗口已最大化、贴边分屏时，由内容让出不足的部分。
/// </summary>
/// <remarks>
/// 动画期间内容的宽度固定，每一帧只移动窗口的边缘和侧栏，不重新排版，内容里的游戏画面也不会缩放。
/// 需要内容让出空间时只在动画开始前（打开）或结束后（收起）改变一次宽度。
/// 最大化期间收起侧栏时不改还原后的大小，还原后窗口仍是加宽过的样子，暂不处理。
/// </remarks>
public sealed class SidePanelHost : Panel
{
    /// <summary>侧栏的宽度。</summary>
    private const double SideWidth = 360;

    /// <summary>完整打开或收起的时长。</summary>
    private static readonly TimeSpan FullDuration = TimeSpan.FromMilliseconds(250);

    /// <summary>窗口的宽度相差不到这么多时视为用户没有调整过。</summary>
    private const double SizeTolerance = 1;

    /// <summary><see cref="IsOpen"/> 的依赖属性。</summary>
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(SidePanelHost),
        new PropertyMetadata(false, (sender, _) => ((SidePanelHost)sender).OnIsOpenChanged()));

    /// <summary><see cref="IsSideHidden"/> 的依赖属性。</summary>
    public static readonly DependencyProperty IsSideHiddenProperty = DependencyProperty.Register(nameof(IsSideHidden), typeof(bool), typeof(SidePanelHost),
        new PropertyMetadata(false, (sender, _) => ((SidePanelHost)sender).OnIsSideHiddenChanged()));

    /// <summary>打开的程度，0 为收起，1 为完全打开。</summary>
    private double _progress;

    /// <summary>动画期间内容固定的宽度；没有动画时为 null。</summary>
    private double? _contentWidth;

    /// <summary>侧栏收起时整个区域的宽度。</summary>
    private double _closedWidth;

    /// <summary>为侧栏加宽了多少，不受显示器缩放影响。</summary>
    private double _grow;

    /// <summary>为侧栏加宽和左移了多少屏幕像素。</summary>
    private SidePanelPlacement _placement;

    /// <summary>侧栏收起时窗口的位置和大小，动画的每一帧由它算出。</summary>
    private Rectangle _closedBounds;

    /// <summary>打开后窗口的左边缘和宽度，用来判断用户有没有移动和调整过窗口。</summary>
    private (int Left, double Width) _opened;

    /// <summary>正在进行的动画：起点、终点和时长；没有动画时为 null。</summary>
    private (double From, double To, TimeSpan Duration)? _animation;

    /// <summary>动画已经进行的时间，从第一帧开始计算；还没有画出第一帧时为 null。</summary>
    private Stopwatch? _clock;

    /// <summary>侧栏超出窗口的部分不显示。</summary>
    public SidePanelHost() => ClipToBounds = true;

    /// <summary>是否打开侧栏。</summary>
    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>暂时不显示侧栏，由内容占用它的位置，窗口大小不变。</summary>
    public bool IsSideHidden
    {
        get => (bool)GetValue(IsSideHiddenProperty);
        set => SetValue(IsSideHiddenProperty, value);
    }

    /// <summary>内容。</summary>
    private UIElement Content => InternalChildren[0];

    /// <summary>侧栏；收起时不参与布局，它的内容在第一次打开时才创建。</summary>
    private UIElement Side => InternalChildren[1];

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        UpdateSideVisibility();
        Content.Measure(new Size(GetContentWidth(availableSize.Width), availableSize.Height));
        Side.Measure(new Size(SideWidth, availableSize.Height));
        return availableSize;
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        Content.Arrange(new Rect(0, 0, GetContentWidth(finalSize.Width), finalSize.Height));
        // 窗口加宽的部分由窗口边缘的移动露出侧栏，内容让出的部分由侧栏滑入
        var left = _animation is null ? finalSize.Width - SideWidth : _closedWidth - (SideWidth - _grow) * _progress;
        Side.Arrange(new Rect(left, 0, SideWidth, finalSize.Height));
        return finalSize;
    }

    /// <summary>内容的宽度。</summary>
    /// <param name="totalWidth">整个区域的宽度。</param>
    private double GetContentWidth(double totalWidth) => _contentWidth ?? Math.Max(0, totalWidth - (Side.Visibility == Visibility.Visible ? SideWidth : 0));

    /// <summary>侧栏完全收起或暂时隐藏时不参与布局。</summary>
    private void UpdateSideVisibility()
        => Side.Visibility = !IsSideHidden && (_progress > 0 || _animation is not null) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>侧栏暂时隐藏或恢复；页面正在切换，不使用动画。</summary>
    private void OnIsSideHiddenChanged()
    {
        if (_animation is not null)
        {
            Finish();
        }

        UpdateSideVisibility();
        InvalidateMeasure();
    }

    /// <summary>打开或收起；动画途中改变主意时从当前位置折返。</summary>
    private void OnIsOpenChanged()
    {
        var window = Window.GetWindow(this);
        var target = IsOpen ? 1 : 0;
        if (_animation is null)
        {
            // 窗口没有显示时不改变它的大小，直接由内容让出空间
            if (!IsLoaded || window is not { IsVisible: true })
            {
                (_progress, _grow, _placement) = (target, 0, default);
                InvalidateMeasure();
                return;
            }

            Prepare(window);
        }

        // 1. 先建立侧栏的内容，避免它占用动画的第一帧
        _animation = (_progress, target, FullDuration * Math.Abs(target - _progress));
        _clock = null;
        InvalidateMeasure();
        UpdateLayout();

        // 2. 随画面刷新逐帧移动；系统关闭了动画时直接到终点
        CompositionTarget.Rendering -= OnRendering;
        if (SystemParameters.ClientAreaAnimation && !IsSideHidden)
        {
            CompositionTarget.Rendering += OnRendering;
        }
        else
        {
            Finish();
        }
    }

    /// <summary>决定这次窗口怎样变化，并固定内容的宽度。</summary>
    private void Prepare(Window window)
    {
        var bounds = GetBounds(window);
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (IsOpen)
        {
            _placement = CanResize(window)
                ? SidePanelPlacement.Calculate(bounds, FormsScreen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea, (int)Math.Round(SideWidth * scale))
                : default;
            _grow = _placement.Grow / scale;
            _closedBounds = bounds;
            _closedWidth = ActualWidth;
            _contentWidth = Math.Max(0, _closedWidth + _grow - SideWidth);
            return;
        }

        // 只减掉打开时加上的宽度；打开后用户调整过大小时保留现在的窗口，由内容占用侧栏的位置
        if (!CanResize(window) || Math.Abs(window.ActualWidth - _opened.Width) > SizeTolerance)
        {
            _grow = 0;
        }

        // 移动过窗口时不再移回原来的位置
        _placement = new SidePanelPlacement((int)Math.Round(_grow * scale), _grow > 0 && bounds.Left == _opened.Left ? _placement.Shift : 0);
        _closedBounds = new Rectangle(bounds.Left + _placement.Shift, bounds.Top, bounds.Width - _placement.Grow, bounds.Height);
        _closedWidth = ActualWidth - _grow;
        _contentWidth = Math.Max(0, ActualWidth - (IsSideHidden ? 0 : SideWidth));
    }

    /// <summary>画出动画的一帧：先快后慢。</summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        if (_animation is not { } animation || Window.GetWindow(this) is not { WindowState: WindowState.Normal } || IsSideHidden)
        {
            Finish();
            return;
        }

        var time = (_clock ??= Stopwatch.StartNew()).Elapsed / animation.Duration;
        if (!(time < 1))
        {
            Finish();
            return;
        }

        _progress = animation.From + (animation.To - animation.From) * (1 - Math.Pow(1 - time, 3));
        ApplyProgress();
    }

    /// <summary>直接到达终点，恢复正常的布局。</summary>
    private void Finish()
    {
        CompositionTarget.Rendering -= OnRendering;
        if (_animation is { } animation)
        {
            _progress = animation.To;
            ApplyProgress();
        }

        _animation = null;
        _contentWidth = null;
        InvalidateMeasure();
        if (Window.GetWindow(this) is { } window)
        {
            UpdateLayout();
            _opened = (GetBounds(window).Left, window.ActualWidth);
        }
    }

    /// <summary>按当前进度移动侧栏和窗口的边缘；两者在同一次布局中生效。</summary>
    private void ApplyProgress()
    {
        InvalidateArrange();
        if (_placement.Grow == 0 || Window.GetWindow(this) is not { WindowState: WindowState.Normal } window)
        {
            return;
        }

        User32.SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero,
            _closedBounds.Left - (int)Math.Round(_placement.Shift * _progress), _closedBounds.Top,
            _closedBounds.Width + (int)Math.Round(_placement.Grow * _progress), _closedBounds.Height,
            User32.SetWindowPosFlags.SWP_NOZORDER | User32.SetWindowPosFlags.SWP_NOACTIVATE | User32.SetWindowPosFlags.SWP_NOOWNERZORDER);
    }

    /// <summary>窗口的位置和大小，单位为屏幕像素。</summary>
    private static Rectangle GetBounds(Window window)
        => User32.GetWindowRect(new WindowInteropHelper(window).Handle, out var rect) ? Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom) : default;

    /// <summary>能否改变窗口的大小；最大化和贴边分屏的窗口由系统决定大小。</summary>
    private static bool CanResize(Window window)
    {
        if (window is not { WindowState: WindowState.Normal, IsVisible: true })
        {
            return false;
        }

        try
        {
            return !IsWindowArranged(new WindowInteropHelper(window).Handle);
        }
        catch (EntryPointNotFoundException)
        {
            // 较早的 Windows 10 没有这个接口，视为没有贴边
            return true;
        }
    }

    /// <summary>窗口是否贴边分屏。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowArranged(nint hWnd);
}
