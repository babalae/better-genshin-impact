using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>控件显示出来时取得键盘焦点；用于进入页面就能直接输入的搜索框。</summary>
public sealed class FocusWhenVisibleBehavior : Behavior<Control>
{
    /// <summary>取得焦点时是否全选已有文字，方便直接输入新的内容；只对输入框有效。</summary>
    public bool SelectAll { get; set; }

    /// <summary>开始监听是否可见。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.IsVisibleChanged += OnIsVisibleChanged;
    }

    /// <summary>停止监听。</summary>
    protected override void OnDetaching()
    {
        AssociatedObject.IsVisibleChanged -= OnIsVisibleChanged;
        base.OnDetaching();
    }

    /// <summary>等布局和导航处理完再取焦点，否则会被导航控件拿走。</summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (AssociatedObject is { IsVisible: true } control)
            control.Dispatcher.BeginInvoke(new Action(() =>
            {
                control.Focus();
                if (SelectAll && control is TextBox input) input.SelectAll();
            }), DispatcherPriority.Input);
    }
}
