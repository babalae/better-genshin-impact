using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace BetterGenshinImpact.View.Controls.Overlay;

/// <summary>
/// 遮罩上可在编辑模式下拖拽移动、调整大小的区域，松开鼠标时通过 <see cref="LayoutCommitted"/> 提交布局
/// </summary>
public class AdjustableOverlayItem : ContentControl
{
    public static readonly DependencyProperty LayoutKeyProperty =
        DependencyProperty.Register(
            nameof(LayoutKey),
            typeof(string),
            typeof(AdjustableOverlayItem),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsEditEnabledProperty =
        DependencyProperty.Register(
            nameof(IsEditEnabled),
            typeof(bool),
            typeof(AdjustableOverlayItem),
            new PropertyMetadata(false, OnIsEditEnabledChanged));

    /// <summary>
    /// 是否允许拖动边缘调整大小；为 false 时编辑模式下只能整体移动
    /// </summary>
    public static readonly DependencyProperty IsResizableProperty =
        DependencyProperty.Register(
            nameof(IsResizable),
            typeof(bool),
            typeof(AdjustableOverlayItem),
            new PropertyMetadata(true));

    /// <summary>
    /// 拖动移动时允许的范围（与 Canvas 坐标同单位），为空时不限制
    /// </summary>
    public static readonly DependencyProperty DragBoundsProperty =
        DependencyProperty.Register(
            nameof(DragBounds),
            typeof(Rect),
            typeof(AdjustableOverlayItem),
            new PropertyMetadata(Rect.Empty));

    public bool IsResizable
    {
        get => (bool)GetValue(IsResizableProperty);
        set => SetValue(IsResizableProperty, value);
    }

    public Rect DragBounds
    {
        get => (Rect)GetValue(DragBoundsProperty);
        set => SetValue(DragBoundsProperty, value);
    }

    public bool IsEditEnabled
    {
        get => (bool)GetValue(IsEditEnabledProperty);
        set => SetValue(IsEditEnabledProperty, value);
    }

    public string LayoutKey
    {
        get => (string)GetValue(LayoutKeyProperty);
        set => SetValue(LayoutKeyProperty, value);
    }

    public event EventHandler<OverlayLayoutCommittedEventArgs>? LayoutCommitted;

    private Thumb? _moveThumb;
    private readonly Dictionary<Thumb, ResizeDirection> _resizeThumbs = new();
    private bool _hasPendingLayoutChanges;

    static AdjustableOverlayItem()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(AdjustableOverlayItem),
            new FrameworkPropertyMetadata(typeof(AdjustableOverlayItem)));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (_moveThumb != null)
        {
            _moveThumb.DragDelta -= MoveThumbOnDragDelta;
            _moveThumb.DragCompleted -= OnAnyThumbDragCompleted;
        }

        foreach (var (thumb, _) in _resizeThumbs)
        {
            thumb.DragDelta -= ResizeThumbOnDragDelta;
            thumb.DragCompleted -= OnAnyThumbDragCompleted;
        }

        _moveThumb = GetTemplateChild("PART_MoveThumb") as Thumb;
        _resizeThumbs.Clear();

        RegisterResizeThumb("PART_ResizeThumb", ResizeDirection.Right | ResizeDirection.Bottom);
        RegisterResizeThumb("PART_ResizeThumbTop", ResizeDirection.Top);
        RegisterResizeThumb("PART_ResizeThumbBottom", ResizeDirection.Bottom);
        RegisterResizeThumb("PART_ResizeThumbLeft", ResizeDirection.Left);
        RegisterResizeThumb("PART_ResizeThumbRight", ResizeDirection.Right);
        RegisterResizeThumb("PART_ResizeThumbTopLeft", ResizeDirection.Top | ResizeDirection.Left);
        RegisterResizeThumb("PART_ResizeThumbTopRight", ResizeDirection.Top | ResizeDirection.Right);
        RegisterResizeThumb("PART_ResizeThumbBottomLeft", ResizeDirection.Bottom | ResizeDirection.Left);
        RegisterResizeThumb("PART_ResizeThumbBottomRight", ResizeDirection.Bottom | ResizeDirection.Right);

        if (_moveThumb != null)
        {
            _moveThumb.DragDelta += MoveThumbOnDragDelta;
            _moveThumb.DragCompleted += OnAnyThumbDragCompleted;
        }

        foreach (var (thumb, _) in _resizeThumbs)
        {
            thumb.DragDelta += ResizeThumbOnDragDelta;
            thumb.DragCompleted += OnAnyThumbDragCompleted;
        }

        UpdateHitTestState();
    }

    private void RegisterResizeThumb(string partName, ResizeDirection direction)
    {
        if (GetTemplateChild(partName) is not Thumb thumb)
        {
            return;
        }

        _resizeThumbs[thumb] = direction;
    }

    private static void OnIsEditEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AdjustableOverlayItem item)
        {
            if (!(bool)e.NewValue)
            {
                // 退出编辑可能先于 DragCompleted，需在关闭命中测试、释放拖拽捕获前提交布局。
                item.CommitLayout();
            }

            item.UpdateHitTestState();
        }
    }

    private void UpdateHitTestState()
    {
        IsHitTestVisible = IsEditEnabled;
    }

    private void MoveThumbOnDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!IsEditEnabled)
        {
            return;
        }

        var left = Canvas.GetLeft(this);
        var top = Canvas.GetTop(this);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;

        var nextLeft = left + e.HorizontalChange;
        var nextTop = top + e.VerticalChange;

        // 限制在允许范围内：范围比自身小时贴住范围左上角
        var bounds = DragBounds;
        if (!bounds.IsEmpty)
        {
            var width = Width;
            var height = Height;
            if (double.IsNaN(width) || width <= 0) width = ActualWidth;
            if (double.IsNaN(height) || height <= 0) height = ActualHeight;

            nextLeft = Clamp(nextLeft, bounds.Left, Math.Max(bounds.Left, bounds.Right - width));
            nextTop = Clamp(nextTop, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height));
        }

        SetCurrentValue(Canvas.LeftProperty, nextLeft);
        SetCurrentValue(Canvas.TopProperty, nextTop);
        _hasPendingLayoutChanges = true;
    }

    private void ResizeThumbOnDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!IsEditEnabled || !IsResizable)
        {
            return;
        }

        if (sender is not Thumb thumb || !_resizeThumbs.TryGetValue(thumb, out var direction))
        {
            direction = ResizeDirection.Right | ResizeDirection.Bottom;
        }

        var left = Canvas.GetLeft(this);
        var top = Canvas.GetTop(this);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;

        var width = Width;
        var height = Height;
        if (double.IsNaN(width) || width <= 0) width = ActualWidth;
        if (double.IsNaN(height) || height <= 0) height = ActualHeight;

        var right = left + width;
        var bottom = top + height;

        var nextLeft = left;
        var nextRight = right;
        var nextTop = top;
        var nextBottom = bottom;

        if (direction.HasFlag(ResizeDirection.Left))
        {
            nextLeft += e.HorizontalChange;
        }

        if (direction.HasFlag(ResizeDirection.Right))
        {
            nextRight += e.HorizontalChange;
        }

        if (direction.HasFlag(ResizeDirection.Top))
        {
            nextTop += e.VerticalChange;
        }

        if (direction.HasFlag(ResizeDirection.Bottom))
        {
            nextBottom += e.VerticalChange;
        }

        var minWidth = Math.Max(1, MinWidth);
        var minHeight = Math.Max(1, MinHeight);

        EnsureMinSize(ref nextLeft, ref nextRight, minWidth, direction, ResizeDirection.Left, ResizeDirection.Right);
        EnsureMinSize(ref nextTop, ref nextBottom, minHeight, direction, ResizeDirection.Top, ResizeDirection.Bottom);

        var nextWidth = nextRight - nextLeft;
        var nextHeight = nextBottom - nextTop;

        SetCurrentValue(Canvas.LeftProperty, nextLeft);
        SetCurrentValue(Canvas.TopProperty, nextTop);
        SetCurrentValue(WidthProperty, nextWidth);
        SetCurrentValue(HeightProperty, nextHeight);
        _hasPendingLayoutChanges = true;
    }

    private void OnAnyThumbDragCompleted(object sender, DragCompletedEventArgs e)
    {
        CommitLayout();
    }

    private void CommitLayout()
    {
        if (!_hasPendingLayoutChanges)
        {
            return;
        }

        var key = LayoutKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var left = Canvas.GetLeft(this);
        var top = Canvas.GetTop(this);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;

        var width = Width;
        var height = Height;
        if (double.IsNaN(width) || width <= 0) width = ActualWidth;
        if (double.IsNaN(height) || height <= 0) height = ActualHeight;

        if (width <= 0 || height <= 0)
        {
            return;
        }

        _hasPendingLayoutChanges = false;
        LayoutCommitted?.Invoke(this, new OverlayLayoutCommittedEventArgs(key, left, top, width, height));
    }

    private static void EnsureMinSize(
        ref double start,
        ref double end,
        double minSize,
        ResizeDirection direction,
        ResizeDirection startFlag,
        ResizeDirection endFlag)
    {
        var size = end - start;
        if (size >= minSize)
        {
            return;
        }

        var moveStart = direction.HasFlag(startFlag) && !direction.HasFlag(endFlag);
        if (moveStart)
        {
            start = end - minSize;
        }
        else
        {
            end = start + minSize;
        }
    }

    private static double Clamp(double value, double min, double max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    [Flags]
    private enum ResizeDirection
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8
    }
}
