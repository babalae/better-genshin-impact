using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Controls.Webview;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Guide;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages;
using System.ComponentModel;
using Vanara.PInvoke;
using Wpf.Ui;

namespace BetterGenshinImpact.ViewModel;

public partial class NotifyIconViewModel : ObservableObject, IDisposable
{
    private readonly ChildSessionService _childSessionService;
    /// <summary>
    /// 退出软件。
    /// </summary>
    private readonly ApplicationExit _exit;
    /// <summary>
    /// 悬浮小窗服务，托盘菜单提供显示/隐藏、恢复与打开剪贴板链接。
    /// </summary>
    private readonly IGuideWindowService _guideWindowService;
    /// <summary>
    /// 主窗口导航，用于打开悬浮小窗设置页。
    /// </summary>
    private readonly INavigationService _navigationService;
    /// <summary>
    /// 托盘菜单是否展示悬浮小窗入口。
    /// </summary>
    public bool IsGuideWindowAvailable => _guideWindowService.IsAvailable;

    /// <summary>
    /// 悬浮小窗显示/隐藏菜单项的文字，随小窗当前状态变化。
    /// </summary>
    public string GuideToggleText => _guideWindowService.State.IsShown ? "隐藏悬浮小窗" : "显示悬浮小窗";

    public NotifyIconViewModel(
        ChildSessionService childSessionService,
        ApplicationExit exit,
        IGuideWindowService guideWindowService,
        INavigationService navigationService)
    {
        _exit = exit;
        _childSessionService = childSessionService;
        _guideWindowService = guideWindowService;
        _navigationService = navigationService;
        // 小窗显示状态变化时刷新托盘菜单文字
        _guideWindowService.State.PropertyChanged += OnGuideStateChanged;
    }

    /// <summary>
    /// 解除小窗状态的订阅。
    /// </summary>
    public void Dispose()
    {
        _guideWindowService.State.PropertyChanged -= OnGuideStateChanged;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 小窗显示状态变化时通知托盘菜单文字更新（状态只在界面线程写入）。
    /// </summary>
    private void OnGuideStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GuideWindowState.IsShown))
        {
            OnPropertyChanged(nameof(GuideToggleText));
        }
    }

    [RelayCommand]
    private void OpenChildSessionWindow()
    {
        _childSessionService.ShowWindow();
    }

    /// <summary>
    /// 显示或隐藏悬浮小窗，未打开时打开。
    /// </summary>
    [RelayCommand]
    private void ToggleGuideWindow() => _guideWindowService.ToggleVisible();

    /// <summary>
    /// 一键恢复小窗：关闭鼠标穿透、不透明度 100% 并移回可见位置。
    /// </summary>
    [RelayCommand]
    private void RestoreGuideWindow() => _guideWindowService.RestoreEmergency();

    /// <summary>
    /// 在小窗中打开剪贴板里的视频链接。
    /// </summary>
    [RelayCommand]
    private void OpenGuideFromClipboard() => _guideWindowService.OpenFromClipboard();

    /// <summary>
    /// 显示主窗口并打开悬浮小窗设置页。
    /// </summary>
    [RelayCommand]
    private void OpenGuideSettings()
    {
        ShowMainWindow();
        _navigationService.Navigate(typeof(GuideWindowSettingsPage));
    }

    /// <summary>
    /// 显示主窗口并切到前台，收进托盘或最小化时先还原。
    /// </summary>
    public void ShowMainWindow()
    {
        if (Application.Current.MainWindow is { } main)
        {
            main.Show();
            WindowBacktray.Show(main);
            main.Activate();
        }
    }

    [RelayCommand]
    public void ShowOrHide()
    {
        if (Application.Current.MainWindow.Visibility == Visibility.Visible)
        {
            Application.Current.MainWindow.Hide();
        }
        else
        {
            Application.Current.MainWindow.Activate();
            Application.Current.MainWindow.Focus();
            Application.Current.MainWindow.Show();
            WindowBacktray.Show(Application.Current.MainWindow);
        }
    }

    /// <summary>
    /// 退出软件，还有任务时先询问。
    /// </summary>
    [RelayCommand]
    public Task ExitAsync() => _exit.ExitAsync();

    [RelayCommand]
    public async Task CheckUpdateAsync()
    {
        // 检查更新
        await App.GetService<IUpdateService>()!.CheckUpdateAsync(new UpdateOption
        {
            Trigger = UpdateTrigger.Manual
        });
    }
}

file static class WindowBacktray
{
    public static void Hide(Window window)
    {
        if (window != null)
        {
            window.Visibility = Visibility.Hidden;
            window.WindowState = WindowState.Minimized;
        }
    }

    public static void Show(Window window)
    {
        if (window != null)
        {
            if (window.Visibility != Visibility.Visible)
            {
                window.Visibility = Visibility.Visible;
            }

            if (window.WindowState == WindowState.Minimized)
            {
                nint hWnd = new WindowInteropHelper(Application.Current.MainWindow).Handle;
                _ = User32.SendMessage(hWnd, User32.WindowMessage.WM_SYSCOMMAND, User32.SysCommand.SC_RESTORE, IntPtr.Zero);
            }
        }
    }
}
