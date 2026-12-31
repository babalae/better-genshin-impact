using System;
using System.Windows;
using System.Windows.Interop;
using BetterGenshinImpact.Service.Interface;
using Vanara.PInvoke;

namespace BetterGenshinImpact.View.Windows;

/// <summary>管理“快速查找”窗口，同一时间只有一个。</summary>
/// <param name="windowFactory">创建窗口；窗口关闭后不能再次显示，因此每次打开都新建</param>
public sealed class CommandPaletteService(Func<CommandPaletteWindow> windowFactory) : ICommandPaletteService
{
    /// <summary>当前打开的窗口，没有打开时为 null。</summary>
    private CommandPaletteWindow? _window;

    /// <inheritdoc />
    public void Open()
    {
        // 快捷键的回调不一定在界面线程
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_window is not null)
            {
                _window.Activate();
                return;
            }

            // 1. 用快捷键打开时，主窗口可能在托盘、最小化或被游戏挡住
            var main = Application.Current.MainWindow;
            if (main is null) return;
            main.Show();
            // 必须等还原完成再打开，否则位置不对，还会因主窗口随后激活而被关闭；直接改 WindowState 会丢掉最大化状态
            if (main.WindowState == WindowState.Minimized)
                User32.SendMessage(new WindowInteropHelper(main).Handle, User32.WindowMessage.WM_SYSCOMMAND, User32.SysCommand.SC_RESTORE, IntPtr.Zero);
            main.Activate();

            // 2. 打开窗口
            _window = windowFactory();
            _window.Owner = main;
            _window.Closed += (_, _) => _window = null;
            _window.Show();
            _window.Activate();
        });
    }
}
