using System;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// RequestId 变化时把元素滚动到可见位置。
/// 用于从其他页面跳转后定位到指定设置项；元素尚未加载时等加载完成后再定位
/// </summary>
public sealed class BringIntoViewOnRequestBehavior : Behavior<FrameworkElement>
{
    /// <summary>
    /// 定位请求序号，大于 0 且发生变化时执行定位
    /// </summary>
    public static readonly DependencyProperty RequestIdProperty =
        DependencyProperty.Register(
            nameof(RequestId),
            typeof(int),
            typeof(BringIntoViewOnRequestBehavior),
            new PropertyMetadata(0, OnRequestIdChanged));

    /// <summary>
    /// 元素未加载时收到的定位请求，加载后执行
    /// </summary>
    private bool _hasPendingRequest;

    public int RequestId
    {
        get => (int)GetValue(RequestIdProperty);
        set => SetValue(RequestIdProperty, value);
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.Loaded += OnLoaded;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.Loaded -= OnLoaded;
        base.OnDetaching();
    }

    private static void OnRequestIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is BringIntoViewOnRequestBehavior behavior && (int)e.NewValue > 0)
        {
            behavior.RequestBringIntoView();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hasPendingRequest)
        {
            RequestBringIntoView();
        }
    }

    private void RequestBringIntoView()
    {
        var element = AssociatedObject;
        if (element == null || !element.IsLoaded)
        {
            _hasPendingRequest = true;
            return;
        }

        _hasPendingRequest = false;

        // 等展开动画和布局完成后再定位，只保证元素顶部区域可见
        element.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            var height = element.ActualHeight > 0 ? Math.Min(element.ActualHeight, 480) : 1;
            element.BringIntoView(new Rect(0, 0, element.ActualWidth, height));
        });
    }
}
