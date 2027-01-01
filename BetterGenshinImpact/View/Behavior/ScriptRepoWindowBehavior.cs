using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using BetterGenshinImpact.Core.Config;
using Microsoft.Xaml.Behaviors;
using Vanara.PInvoke;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 管理本地脚本仓库窗口的位置、大小和显示状态。
/// </summary>
internal sealed class ScriptRepoWindowBehavior : Behavior<Window>
{
    /// <summary>
    /// 仓库窗口的位置和大小以 WPF 逻辑像素保存。
    /// </summary>
    private readonly ScriptConfig _config;

    /// <summary>
    /// 最近一次非最小化状态。用户可以直接从任务栏关闭最小化的窗口。
    /// </summary>
    private WindowState _lastVisibleState;

    /// <summary>
    /// 指定仓库窗口读写布局的配置。
    /// </summary>
    /// <param name="config">当前用户的脚本配置。</param>
    public ScriptRepoWindowBehavior(ScriptConfig config)
    {
        _config = config;
    }

    /// <summary>
    /// 根据脚本配置设置窗口的初始布局并订阅窗口事件。
    /// </summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        var window = AssociatedObject;
        var area = SystemParameters.WorkArea;

        // 最小尺寸为标题栏下方的网页保留操作空间。
        window.MinWidth = 320;
        window.MinHeight = 240;
        if (double.IsFinite(_config.WebviewWidth) && _config.WebviewWidth >= window.MinWidth
            && double.IsFinite(_config.WebviewHeight) && _config.WebviewHeight >= window.MinHeight
            && double.IsFinite(_config.WebviewLeft) && double.IsFinite(_config.WebviewTop))
        {
            // 贴边窗口的坐标可以为零，主屏左侧或上方的副屏坐标可以为负。
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Width = _config.WebviewWidth;
            window.Height = _config.WebviewHeight;
            window.Left = _config.WebviewLeft;
            window.Top = _config.WebviewTop;
        }
        else
        {
            // 默认宽高为工作区的 70%，窗口居中。
            window.Width = area.Width * 0.7;
            window.Height = area.Height * 0.7;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _lastVisibleState = GetInitialState(_config.WebviewState, area);
        window.WindowState = _lastVisibleState;

        window.SourceInitialized += OnWindowReady;
        window.StateChanged += OnWindowReady;
        window.Activated += OnWindowReady;
        window.Closing += OnWindowClosing;
    }

    /// <summary>
    /// 小屏默认最大化，大屏仅在用户上次最大化窗口时以最大化状态打开。
    /// </summary>
    /// <param name="savedState">上次关闭时保存的窗口状态。</param>
    /// <param name="workArea">主屏工作区，单位为 WPF 逻辑像素。</param>
    /// <returns>本次打开时使用的普通或最大化状态。</returns>
    internal static WindowState GetInitialState(WindowState savedState, Rect workArea)
    {
        var isSmallScreen = workArea.Width <= 1600 || workArea.Height <= 900;
        return isSmallScreen || savedState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
    }

    /// <summary>
    /// 取消订阅仓库窗口的事件。
    /// </summary>
    protected override void OnDetaching()
    {
        AssociatedObject.SourceInitialized -= OnWindowReady;
        AssociatedObject.StateChanged -= OnWindowReady;
        AssociatedObject.Activated -= OnWindowReady;
        AssociatedObject.Closing -= OnWindowClosing;
        base.OnDetaching();
    }

    /// <summary>
    /// 窗口创建、还原或激活时，确保标题栏和网页在同一工作区内可见。
    /// </summary>
    private void OnWindowReady(object? sender, EventArgs e)
    {
        var window = AssociatedObject;
        if (window.WindowState == WindowState.Minimized)
        {
            return;
        }

        _lastVisibleState = window.WindowState;
        if (window.WindowState == WindowState.Maximized)
        {
            return;
        }

        // GetWindowRect 和 WorkingArea 均使用物理像素，可直接比较不同缩放比例的屏幕。
        var handle = new WindowInteropHelper(window).Handle;
        if (!User32.GetWindowRect(handle, out var rect))
        {
            return;
        }

        var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (Screen.AllScreens.Any(screen => IsUsable(bounds, screen.WorkingArea)))
        {
            return;
        }

        // 所有工作区都无法操作窗口时，将窗口限制在主屏工作区内并居中。
        var area = SystemParameters.WorkArea;
        window.Width = Math.Min(window.Width, area.Width);
        window.Height = Math.Min(window.Height, area.Height);
        window.Left = area.Left + (area.Width - window.Width) / 2;
        window.Top = area.Top + (area.Height - window.Height) / 2;
    }

    /// <summary>
    /// 判断窗口在指定工作区内是否有足够的操作空间。
    /// </summary>
    /// <param name="bounds">窗口外框，单位为物理像素。</param>
    /// <param name="area">单个显示器的工作区，单位为物理像素。</param>
    /// <returns>标题栏和部分网页同时可见时返回 <see langword="true"/>。</returns>
    internal static bool IsUsable(Rectangle bounds, Rectangle area)
    {
        var visible = Rectangle.Intersect(bounds, area);
        var minimum = SystemInformation.MinimumWindowSize;
        return visible.Width >= minimum.Width
            && visible.Height >= minimum.Height + SystemInformation.CaptionHeight
            && visible.Top <= bounds.Top + SystemInformation.FrameBorderSize.Height;
    }

    /// <summary>
    /// 保存普通窗口的边界和最近一次非最小化状态。
    /// </summary>
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _config.WebviewState = _lastVisibleState;
        // Closing 时窗口句柄仍然有效，RestoreBounds 在最大化或最小化时也表示普通窗口的边界。
        var bounds = AssociatedObject.RestoreBounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        _config.WebviewLeft = bounds.Left;
        _config.WebviewTop = bounds.Top;
        _config.WebviewWidth = bounds.Width;
        _config.WebviewHeight = bounds.Height;
    }
}
