using System.Windows.Controls;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.View.Pages;

/// <summary>快速运行页：搜索素材和脚本，直接运行。</summary>
public partial class QuickRunPage : UserControl
{
    /// <summary>建立页面。</summary>
    /// <param name="viewModel">页面视图模型。</param>
    public QuickRunPage(QuickRunPageViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
