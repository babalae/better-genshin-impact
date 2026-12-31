using System.Windows;
using Microsoft.Xaml.Behaviors;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>把控件的实际宽度写入视图模型，用于按宽度决定一行放几项。</summary>
public sealed class ActualWidthBehavior : Behavior<FrameworkElement>
{
    /// <summary><see cref="Width"/> 的依赖属性。</summary>
    public static readonly DependencyProperty WidthProperty = DependencyProperty.Register(nameof(Width), typeof(double),
        typeof(ActualWidthBehavior), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>控件的实际宽度，由这里写入。</summary>
    public double Width
    {
        get => (double)GetValue(WidthProperty);
        set => SetValue(WidthProperty, value);
    }

    /// <summary>开始监听宽度。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.SizeChanged += OnSizeChanged;
    }

    /// <summary>停止监听。</summary>
    protected override void OnDetaching()
    {
        AssociatedObject.SizeChanged -= OnSizeChanged;
        base.OnDetaching();
    }

    /// <summary>写入新的宽度；控件隐藏时宽度为 0，保留原来的值。</summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0) SetCurrentValue(WidthProperty, e.NewSize.Width);
    }
}
