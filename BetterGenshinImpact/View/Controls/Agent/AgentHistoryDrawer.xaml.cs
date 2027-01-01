using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls.Agent;

/// <summary>从左侧滑出的历史对话，盖在对话区上面，DataContext 为 AgentPageViewModel。</summary>
public partial class AgentHistoryDrawer : UserControl
{
    /// <summary>建立视图。</summary>
    public AgentHistoryDrawer()
    {
        InitializeComponent();
    }
}
