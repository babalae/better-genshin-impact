using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>任务的单独战斗设置弹窗，确认结果由视图模型提供。</summary>
public partial class CombatSetupDialog : FluentWindow
{
    /// <summary>使用单独设置视图模型建立弹窗。</summary>
    /// <param name="viewModel">单独设置视图模型，与弹窗一一对应。</param>
    public CombatSetupDialog(CombatSetupDialogViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
        viewModel.RequestClose += (_, result) => DialogResult = result;
    }
}
