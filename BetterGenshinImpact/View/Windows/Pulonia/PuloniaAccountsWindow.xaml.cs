using System.ComponentModel;
using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>“管理账号”窗口；由 <see cref="PuloniaWindowService"/> 打开，有未保存的修改时关闭前确认。</summary>
public partial class PuloniaAccountsWindow : FluentWindow
{
    /// <summary>“管理账号”窗口的视图模型，随程序存在。</summary>
    private readonly PuloniaAccountsViewModel _viewModel;

    /// <summary>使用账号视图模型建立窗口。</summary>
    /// <param name="viewModel">账号视图模型</param>
    public PuloniaAccountsWindow(PuloniaAccountsViewModel viewModel)
    {
        DataContext = _viewModel = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
        Closing += OnClosing;
    }

    /// <summary>有未保存的修改且用户不放弃时取消关闭；主窗口已经关闭说明程序正在退出，此时不能取消，也不再询问。</summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Application.Current?.MainWindow is not null && !_viewModel.ConfirmClose())
            e.Cancel = true;
    }
}
