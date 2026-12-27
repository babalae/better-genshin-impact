using BetterGenshinImpact.Helpers.DpiAwareness;
using BetterGenshinImpact.View.Controls;
using BetterGenshinImpact.ViewModel;
using Microsoft.Extensions.Logging;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.View.Behavior;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View;

public partial class MainWindow : FluentWindow, INavigationWindow
{
    private readonly ILogger<MainWindow> _logger = App.GetLogger<MainWindow>();
    private TrayIcon? _trayIcon;
    private ScrollViewer? _currentScrollViewer;
    private double _targetOffset;
    private double _inputVelocity;
    private double _lastInputTime;
    private bool _isContinuousInput;
    private bool _isInertiaActive;
    private bool _isRenderingSubscribed;
    private DateTime _lastFrameTime = DateTime.Now;
    private readonly double _continuousLerpFactor = 0.35;
    private readonly double _discreteLerpFactor = 0.85;
    private readonly double _scrollSensitivity = 0.27;
    private readonly double _inertiaDecay = 0.94;
    private readonly double _minVelocity = 0.3;
    private const double TargetFps = 60.0;

    public MainWindowViewModel ViewModel { get; }

    public MainWindow(MainWindowViewModel viewModel, INavigationService navigationService, ISnackbarService snackbarService)
    {
        _logger.LogDebug("主窗体实例化");
        DataContext = ViewModel = viewModel;

        InitializeComponent();
        this.InitializeDpiAwareness();

        snackbarService.SetSnackbarPresenter(SnackbarPresenter);
        navigationService.SetNavigationControl(RootNavigation);

        Application.Current.MainWindow = this;

        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(OnGlobalPreviewMouseWheel), true);

        Loaded += (s, e) => Activate();
    }

    private void OnGlobalPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var scrollViewer = FindScrollViewerUnderMouse(e);
        if (scrollViewer == null)
            return;

        // 仅显式选择原生滚动的控件退出接管，保留库存表格虚拟化。
        if (NativeScrolling.GetIsEnabled(scrollViewer))
            return;

        e.Handled = true;

        if (_currentScrollViewer != scrollViewer)
        {
            _currentScrollViewer = scrollViewer;
            // 其他页面沿用原有物理滚动，更新布局后再读取像素偏移。
            if (scrollViewer.CanContentScroll)
            {
                scrollViewer.CanContentScroll = false;
                scrollViewer.UpdateLayout();
            }
            _targetOffset = scrollViewer.VerticalOffset;
        }
        else if (!_isRenderingSubscribed)
        {
            // 上次滚动已经结束：期间程序可能滚动过页面（例如跳转到设置项），从当前位置继续，避免弹回旧位置
            _targetOffset = scrollViewer.VerticalOffset;
        }

        double now = Environment.TickCount;

        double delta = e.Delta;
        double scrollAmount = delta * _scrollSensitivity;

        _targetOffset -= scrollAmount;
        _targetOffset = Math.Max(0, Math.Min(_targetOffset, scrollViewer.ScrollableHeight));

        // 鼠标滚轮 delta 固定为 ±120，触控板 delta 小且变化（通常 < 50）
        bool isMouseWheel = Math.Abs(delta) >= 100;

        if (!isMouseWheel)
        {
            // 触控板：累积速度用于后续惯性
            _isContinuousInput = true;
            _inputVelocity = -scrollAmount * 0.35;
        }
        else
        {
            // 鼠标滚轮：目标位移已在 _targetOffset 中，无需惯性
            _isContinuousInput = false;
            _inputVelocity = 0;
        }
        _isInertiaActive = false;
        _lastInputTime = now;

        // 按需订阅：有滚动活动才监听渲染帧
        if (!_isRenderingSubscribed)
        {
            _lastFrameTime = DateTime.Now;
            _isRenderingSubscribed = true;
            CompositionTarget.Rendering += OnCompositionTargetRendering;
        }
    }

    private ScrollViewer? FindScrollViewerUnderMouse(MouseWheelEventArgs e)
    {
        var current = e.OriginalSource as DependencyObject
                      ?? Mouse.DirectlyOver as DependencyObject;
        while (current != null)
        {
            if (current is ScrollViewer scrollViewer && scrollViewer.ScrollableHeight > 0)
            {
                return scrollViewer;
            }

            if (current is System.Windows.Controls.ListViewItem listViewItem
                && ItemsControl.ItemsControlFromItemContainer(listViewItem) is System.Windows.Controls.ListView listView)
            {
                var listScrollViewer = FindVisualChild<ScrollViewer>(listView);
                if (listScrollViewer is { ScrollableHeight: > 0 })
                {
                    return listScrollViewer;
                }
            }

            current = GetParent(current);
        }

        return null;
    }

    private static DependencyObject? GetParent(DependencyObject child)
    {
        if (child is ContentElement contentElement)
        {
            return ContentOperations.GetParent(contentElement)
                   ?? (contentElement as FrameworkContentElement)?.Parent;
        }

        if (child is FrameworkElement { Parent: not null } frameworkElement)
        {
            return frameworkElement.Parent;
        }

        return VisualTreeHelper.GetParent(child);
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        if (_currentScrollViewer == null)
            return;

        double current = _currentScrollViewer.VerticalOffset;
        double diff = _targetOffset - current;

        if (Math.Abs(diff) < 0.1 && Math.Abs(_inputVelocity) < _minVelocity)
        {
            // 滚动结束，取消渲染订阅
            if (_isRenderingSubscribed)
            {
                _isRenderingSubscribed = false;
                CompositionTarget.Rendering -= OnCompositionTargetRendering;
            }
            return;
        }

        double deltaTime = (DateTime.Now - _lastFrameTime).TotalSeconds;
        _lastFrameTime = DateTime.Now;
        deltaTime = Math.Min(deltaTime, 0.1);

        double dtScale = deltaTime * TargetFps;
        double effectiveLerp = _isContinuousInput ? _continuousLerpFactor : _discreteLerpFactor;
        double normalizedLerp = 1.0 - Math.Pow(1.0 - effectiveLerp, dtScale);
        double normalizedDecay = Math.Pow(_inertiaDecay, dtScale);

        double now = Environment.TickCount;
        double timeSinceLastInput = now - _lastInputTime;

        if (timeSinceLastInput > 80 && Math.Abs(diff) < 1.0)
        {
            _isInertiaActive = true;
        }

        if (_isInertiaActive)
        {
            if (Math.Abs(_inputVelocity) > _minVelocity)
            {
                _inputVelocity *= normalizedDecay;
                _targetOffset += _inputVelocity * dtScale;
                _targetOffset = Math.Max(0, Math.Min(_targetOffset, _currentScrollViewer.ScrollableHeight));
            }
            else
            {
                _isInertiaActive = false;
            }
        }

        diff = _targetOffset - current;
        if (Math.Abs(diff) > 0.1)
        {
            double newPosition = current + diff * normalizedLerp;
            _currentScrollViewer.ScrollToVerticalOffset(newPosition);
        }
    }

    private T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typedChild)
            {
                return typedChild;
            }
            var foundChild = FindVisualChild<T>(child);
            if (foundChild != null)
            {
                return foundChild;
            }
        }
        return null;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowHelper.TryApplySystemBackdrop(this);
        _trayIcon = new TrayIcon((ContextMenu)FindResource("TrayMenu"), OnNotifyIconLeftDoubleClick,
            ViewModel.InstanceIconSource, ViewModel.TrayTooltipText);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    /// <summary>
    /// 托盘图标和提示文本随实例身份（是否显示角标、已连接子实例）变化。
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(MainWindowViewModel.InstanceIconSource) or nameof(MainWindowViewModel.TrayTooltipText)))
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        _trayIcon?.Update(ViewModel.InstanceIconSource, ViewModel.TrayTooltipText);
    }

    protected override void OnClosed(EventArgs e)
    {
        _logger.LogDebug("主窗体退出");
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _trayIcon?.Dispose();
        _trayIcon = null;
        CompositionTarget.Rendering -= OnCompositionTargetRendering;
        RemoveHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(OnGlobalPreviewMouseWheel));
        base.OnClosed(e);
        _ = App.GetService<NotifyIconViewModel>()?.ExitAsync();
    }

    private void OnNotifyIconLeftDoubleClick()
    {
        App.GetService<NotifyIconViewModel>()?.ShowOrHide();
    }

    public INavigationView GetNavigation() => RootNavigation;

    public bool Navigate(Type pageType) => RootNavigation.Navigate(pageType);

    public void SetServiceProvider(IServiceProvider serviceProvider)
    {
        throw new NotImplementedException();
    }

    public void SetPageService(INavigationViewPageProvider navigationViewPageProvider) =>
        RootNavigation.SetPageProviderService(navigationViewPageProvider);

    public void ShowWindow() => Show();

    public void CloseWindow() => Close();
}
