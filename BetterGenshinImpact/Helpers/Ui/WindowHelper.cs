using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Service;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Violeta.Appearance;
using BetterGenshinImpact.Platform.Wine;

namespace BetterGenshinImpact.Helpers.Ui;

public class WindowHelper
{
    private const uint DesktopCompositionDisabledHResult = 0x80263001;

    /// <summary>
    /// 把深色或浅色应用到当前进程的所有控件和系统菜单。
    /// 主程序由主窗口调用；后台进程没有主窗口，由网页版云原神窗口调用
    /// </summary>
    /// <param name="themeType">主题类型</param>
    public static void ApplyApplicationTheme(ThemeType themeType)
    {
        if (WinePlatformAddon.IsRunningOnWine)
        {
            // Wine 平台下不应用主题
            return;
        }

        var isDark = themeType is ThemeType.DarkNone or ThemeType.DarkMica or ThemeType.DarkAcrylic;
        ApplicationThemeManager.Apply(isDark ? ApplicationTheme.Dark : ApplicationTheme.Light);
        SystemMenuThemeManager.Apply(isDark ? SystemMenuTheme.Dark : SystemMenuTheme.Light);
    }

    public static void TryApplySystemBackdrop(System.Windows.Window window)
    {
        // 静态方法没有创建方可以传参，暂时读配置根（见 task-context-removal.md 第 5 节）
        var themeType = ConfigService.Config!.CommonConfig.CurrentThemeType;

        // Wine 平台适配
        if (WinePlatformAddon.IsRunningOnWine)
        {
            try
            {
                ApplyThemeToWindow(window, themeType);
            }
            catch
            {
                Debug.WriteLine($"Failed to apply theme in Wine");
            }
        }
        else
        {
            ApplyThemeToWindow(window, themeType);
        }
    }

    /// <summary>
    /// 根据主题类型应用主题到指定窗口
    /// </summary>
    /// <param name="window">要应用主题的窗口</param>
    /// <param name="themeType">主题类型</param>
    public static void ApplyThemeToWindow(System.Windows.Window window, ThemeType themeType)
    {
        try
        {
            ApplyThemeCore(window, themeType);
        }
        catch (COMException ex) when ((uint)ex.HResult == DesktopCompositionDisabledHResult)
        {
            ApplyFallbackTheme(window, themeType);
        }
        catch
        {
            ApplyFallbackTheme(window, themeType);
        }
    }

    private static void ApplyThemeCore(System.Windows.Window window, ThemeType themeType)
    {
        switch (themeType)
        {
            case ThemeType.DarkNone:
                window.Background = new SolidColorBrush(Color.FromArgb(255, 32, 32, 32));
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.None);
                break;

            case ThemeType.LightNone:
                window.Background = new SolidColorBrush(Color.FromArgb(255, 243, 243, 243));
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.None);
                break;

            case ThemeType.DarkMica:
                window.Background = new SolidColorBrush(Colors.Transparent);
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.Mica);
                break;

            case ThemeType.LightMica:
                window.Background = new SolidColorBrush(Colors.Transparent);
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.Mica);
                break;

            case ThemeType.DarkAcrylic:
                window.Background = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0));
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.Acrylic);
                break;

            case ThemeType.LightAcrylic:
                window.Background = new SolidColorBrush(Color.FromArgb(100, 255, 255, 255));
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.Acrylic);
                break;

            default:
                window.Background = new SolidColorBrush(Colors.Transparent);
                WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.Mica);
                break;
        }
    }

    private static void ApplyFallbackTheme(System.Windows.Window window, ThemeType themeType)
    {
        window.Background = new SolidColorBrush(GetFallbackBackgroundColor(themeType));
        WindowBackdrop.ApplyBackdrop(window, WindowBackdropType.None);
    }

    private static Color GetFallbackBackgroundColor(ThemeType themeType)
    {
        return themeType switch
        {
            ThemeType.LightNone => Color.FromArgb(255, 243, 243, 243),
            ThemeType.LightMica => Color.FromArgb(255, 243, 243, 243),
            ThemeType.LightAcrylic => Color.FromArgb(255, 243, 243, 243),
            _ => Color.FromArgb(255, 32, 32, 32)
        };
    }

    /// <summary>
    /// 没有指定所有者的弹窗归谁所有：正在使用“管理账号”窗口等独立窗口（或从它打开的对话框）时归该窗口，
    /// 弹窗在它上面居中，也不会把主窗口带到最前；其他情况归主窗口。
    /// </summary>
    /// <returns>弹窗的所有者；主窗口尚未建立时可能为 null。</returns>
    public static System.Windows.Window? GetDialogOwner()
    {
        var main = System.Windows.Application.Current?.MainWindow;
        var active = System.Windows.Application.Current?.Windows.OfType<FluentWindow>().FirstOrDefault(window => window.IsActive);
        System.Windows.Window? root = active;
        while (root?.Owner is { } owner)
            root = owner;
        return root is null || root == main ? main : active;
    }

    /// <summary>
    /// 按父窗口当前可见区域居中。尚未 Loaded 时会在 Loaded 后再执行。
    /// </summary>
    public static void CenterOnVisibleOwner(System.Windows.Window window)
    {
        if (!window.IsLoaded)
        {
            window.Loaded += (_, _) => CenterOnVisibleOwner(window);
            return;
        }

        var owner = window.Owner ?? System.Windows.Application.Current?.MainWindow;
        if (owner is null || !owner.IsVisible || owner.WindowState == System.Windows.WindowState.Minimized)
        {
            return;
        }

        if (System.Windows.PresentationSource.FromVisual(owner)?.CompositionTarget is not { } ct)
        {
            return;
        }

        var origin = ct.TransformFromDevice.Transform(owner.PointToScreen(default));
        window.Left = origin.X + (owner.ActualWidth - window.ActualWidth) / 2;
        window.Top = origin.Y + (owner.ActualHeight - window.ActualHeight) / 2;
    }
}