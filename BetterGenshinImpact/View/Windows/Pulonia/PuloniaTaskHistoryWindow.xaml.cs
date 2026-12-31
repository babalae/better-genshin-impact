using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Pages;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>执行记录窗口；由 <see cref="PuloniaWindowService"/> 创建，窗口关闭时释放专属的视图模型。</summary>
public partial class PuloniaTaskHistoryWindow : FluentWindow
{
    /// <summary>窗口专属的执行记录视图模型。</summary>
    public PuloniaTaskHistoryViewModel ViewModel { get; }

    /// <summary>使用窗口专属的执行记录视图模型建立窗口。</summary>
    /// <param name="viewModel">执行记录视图模型</param>
    public PuloniaTaskHistoryWindow(PuloniaTaskHistoryViewModel viewModel)
    {
        DataContext = ViewModel = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
    }
}
