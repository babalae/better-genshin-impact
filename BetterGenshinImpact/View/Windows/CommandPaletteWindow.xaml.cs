using System;
using System.ComponentModel;
using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Windows.CommandPalette;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows;

/// <summary>“快速查找”窗口，只负责主题、位置和关闭时机。</summary>
public partial class CommandPaletteWindow : FluentWindow
{
    /// <summary>与主窗口顶部的距离，正好露出标题栏。</summary>
    private const double TopOffset = 56;

    /// <summary>主窗口较窄时，两侧至少留出的距离。</summary>
    private const double SideMargin = 24;

    /// <summary>是否正在关闭，避免关闭过程中失去焦点时重复关闭。</summary>
    private bool _isClosing;

    /// <summary>窗口状态。</summary>
    public CommandPaletteViewModel ViewModel { get; }

    /// <summary>通过构造函数注入 ViewModel。</summary>
    public CommandPaletteWindow(CommandPaletteViewModel viewModel)
    {
        DataContext = ViewModel = viewModel;
        InitializeComponent();
        ViewModel.CloseRequested += OnCloseRequested;
    }

    /// <summary>显示之前应用主题背景并确定位置，避免先出现在别处。</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowHelper.TryApplySystemBackdrop(this);
        PlaceAtOwnerTop();
    }

    /// <summary>放在主窗口上方居中；高度随内容变化时顶边不动。</summary>
    private void PlaceAtOwnerTop()
    {
        if (Owner is null || PresentationSource.FromVisual(Owner)?.CompositionTarget is not { } target) return;
        var origin = target.TransformFromDevice.Transform(Owner.PointToScreen(default));
        Width = Math.Min(Width, Owner.ActualWidth - SideMargin * 2);
        Left = origin.X + (Owner.ActualWidth - Width) / 2;
        Top = origin.Y + TopOffset;
    }

    /// <summary>点击窗口以外的地方或切换到其他程序时关闭。</summary>
    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_isClosing) Close();
    }

    /// <summary>记录正在关闭。</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        _isClosing = true;
        base.OnClosing(e);
    }

    /// <summary>ViewModel 一直保留，关闭后要解除订阅。</summary>
    protected override void OnClosed(EventArgs e)
    {
        ViewModel.CloseRequested -= OnCloseRequested;
        base.OnClosed(e);
    }

    /// <summary>响应 ViewModel 的关闭请求。</summary>
    private void OnCloseRequested(object? sender, EventArgs e)
    {
        if (!_isClosing) Close();
    }
}
