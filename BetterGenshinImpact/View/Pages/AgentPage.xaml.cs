using BetterGenshinImpact.ViewModel.Pages.Agent;
using System.Windows.Controls;

namespace BetterGenshinImpact.View.Pages;

/// <summary>AI 助手页：用对话运行任务、修改设置和排查问题。</summary>
public partial class AgentPage : UserControl
{
    /// <summary>建立页面。</summary>
    /// <param name="viewModel">页面视图模型。</param>
    public AgentPage(AgentPageViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
